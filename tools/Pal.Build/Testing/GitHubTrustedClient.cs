using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Pal.Build.Testing;

internal sealed record GitHubPullRequest(
    long Number,
    string State,
    string BaseRef,
    string BaseSha,
    string HeadSha,
    string? MergeCommitSha,
    string[] Labels,
    DateTimeOffset CreatedAt,
    bool Merged = false,
    string? MergedByLogin = null);

internal sealed record GitHubWorkflowRun(
    long Id,
    int Attempt,
    long RunNumber,
    string Path,
    string Event,
    string HeadBranch,
    string HeadSha,
    string Status,
    string? Conclusion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    long[] PullRequestNumbers);

internal sealed record GitHubWorkflowJob(
    long Id,
    string Name,
    string Status,
    string? Conclusion,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt);

internal sealed record GitHubArtifact(
    long Id,
    string Name,
    bool Expired,
    long SizeInBytes);

internal sealed record GitHubTimelineEvent(
    string Event,
    DateTimeOffset? CreatedAt,
    string? LabelName,
    string? CommitId,
    string? AfterSha);

internal sealed record GitHubReview(
    long Id,
    string State,
    string? CommitId,
    string? AuthorLogin);

internal sealed record GitHubIssue(
    int Number,
    string State,
    string[] Labels);

internal sealed record GitHubCompareResult(
    string Status,
    int AheadBy,
    int BehindBy,
    string? MergeBaseSha = null)
{
    internal bool IsAncestor => Status is "identical" or "ahead";
}

internal sealed record GitHubPullRequestFile(
    string Filename,
    string Status,
    string? PreviousFilename);

internal sealed record GitHubFileContent(
    string Path,
    string CommitSha,
    byte[] Bytes,
    string Sha256);

internal sealed record GitHubPaginatedResult<T>(IReadOnlyList<T> Items, bool Complete);

internal interface IGitHubTrustedApi : IDisposable
{
    Task<string> GetRefCommitAsync(string repository, string gitRef, CancellationToken token);
    Task<GitHubPullRequest> GetPullRequestAsync(string repository, long pullRequestNumber, CancellationToken token);
    Task<GitHubWorkflowRun> GetWorkflowRunAttemptAsync(string repository, long runId, int attempt, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubWorkflowRun>> ListWorkflowRunsForHeadAsync(string repository, string workflowFile, string eventName, string headSha, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubWorkflowJob>> ListWorkflowRunJobsAsync(string repository, long runId, int attempt, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubArtifact>> ListWorkflowRunArtifactsAsync(string repository, long runId, CancellationToken token);
    Task DownloadAndExtractArtifactAsync(string repository, long artifactId, string destinationDirectory, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubTimelineEvent>> ListIssueTimelineAsync(string repository, long issueNumber, CancellationToken token);
    Task<GitHubReview?> GetPullRequestReviewAsync(string repository, long pullRequestNumber, long reviewId, CancellationToken token);
    Task<string?> GetCollaboratorPermissionAsync(string repository, string username, CancellationToken token);
    Task<GitHubIssue?> GetIssueAsync(string repository, int issueNumber, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubIssue>> ListOpenIssuesByLabelAsync(string repository, string label, CancellationToken token);
    Task<GitHubCompareResult?> CompareCommitsAsync(string repository, string baseSha, string headSha, CancellationToken token);
    Task<GitHubPaginatedResult<GitHubPullRequestFile>> ListPullRequestFilesAsync(string repository, long pullRequestNumber, CancellationToken token);
    Task<GitHubFileContent?> GetFileAtCommitAsync(string repository, string path, string commitSha, CancellationToken token);
}

// Strictly read-only GitHub REST client for default-branch trusted verification.
// Never sends mutating requests, never follows cross-origin auth redirects, and never logs tokens or raw bodies.
internal sealed class GitHubTrustedClient : IGitHubTrustedApi
{
    private const int MaxPages = 20;
    private const long MaxArtifactZipBytes = 64L * 1024 * 1024;
    private const int MaxArtifactEntries = 64;
    private static readonly JsonDocumentOptions StrictJson = new() { AllowDuplicateProperties = false };
    private static readonly Regex RepoPattern = new(@"\A[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+\z", RegexOptions.Compiled);
    private static readonly Regex NextLinkPattern = new(@"<([^>]+)>;\s*rel=""next""", RegexOptions.Compiled);
    private static readonly Regex SafeTrxName = new(@"\A[A-Za-z0-9][A-Za-z0-9_.-]*\.trx\z", RegexOptions.Compiled);

    private readonly Uri _baseUri;
    private readonly string _token;
    private readonly HttpClient _apiClient;
    private readonly HttpClient _downloadClient;

    internal GitHubTrustedClient(string apiUrl, string token, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new CiGateFailure("Missing read-only GitHub token.", CiGateError.ActionsContext);
        if (!Uri.TryCreate(apiUrl.TrimEnd('/') + "/", UriKind.Absolute, out var uri) ||
            !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.Host == "127.0.0.1")))
            throw new CiGateFailure("Unsupported GitHub API endpoint.", CiGateError.ActionsContext);

        _baseUri = uri;
        _token = token;
        _apiClient = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(30) };
        _downloadClient = handler == null
            ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = true }) { Timeout = TimeSpan.FromSeconds(60) }
            : new HttpClient(handler, disposeHandler: false) { Timeout = TimeSpan.FromSeconds(60) };
    }

    public void Dispose()
    {
        _apiClient.Dispose();
        _downloadClient.Dispose();
    }

    internal static string ValidateRepository(string repository)
    {
        if (string.IsNullOrWhiteSpace(repository) || !RepoPattern.IsMatch(repository) || repository.Contains("..", StringComparison.Ordinal))
            throw new CiGateFailure("Invalid GitHub repository identifier.", CiGateError.ActionsContext);
        return repository;
    }

    public async Task<string> GetRefCommitAsync(string repository, string gitRef, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        using var doc = await GetJsonAsync($"repos/{repo}/git/ref/{gitRef}", token).ConfigureAwait(false);
        var sha = doc.RootElement.GetProperty("object").GetProperty("sha").GetString();
        if (sha == null || !ShadowIdentity.Digest(sha, 40))
            throw new CiGateFailure("Invalid Git ref commit from GitHub API.", CiGateError.InvalidEvidence);
        return sha.ToLowerInvariant();
    }

    public async Task<GitHubPullRequest> GetPullRequestAsync(string repository, long pullRequestNumber, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (pullRequestNumber <= 0) throw new CiGateFailure("Invalid pull request number.", CiGateError.PullRequestEvent);
        using var doc = await GetJsonAsync($"repos/{repo}/pulls/{pullRequestNumber}", token).ConfigureAwait(false);
        var root = doc.RootElement;
        var labels = root.GetProperty("labels").EnumerateArray()
            .Select(l => l.GetProperty("name").GetString() ?? "")
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var merged = root.TryGetProperty("merged", out var mergedEl) && mergedEl.ValueKind == JsonValueKind.True;
        var mergedByLogin = root.TryGetProperty("merged_by", out var mergedByEl) && mergedByEl.ValueKind == JsonValueKind.Object &&
            mergedByEl.TryGetProperty("login", out var loginEl) && loginEl.ValueKind == JsonValueKind.String
            ? loginEl.GetString()
            : null;
        return new GitHubPullRequest(
            root.GetProperty("number").GetInt64(),
            root.GetProperty("state").GetString() ?? "",
            root.GetProperty("base").GetProperty("ref").GetString() ?? "",
            RequireCommit(root.GetProperty("base").GetProperty("sha").GetString()),
            RequireCommit(root.GetProperty("head").GetProperty("sha").GetString()),
            root.TryGetProperty("merge_commit_sha", out var merge) && merge.ValueKind == JsonValueKind.String ? merge.GetString() : null,
            labels,
            root.GetProperty("created_at").GetDateTimeOffset(),
            merged,
            mergedByLogin);
    }

    public async Task<GitHubWorkflowRun> GetWorkflowRunAttemptAsync(string repository, long runId, int attempt, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (runId <= 0 || attempt <= 0) throw new CiGateFailure("Invalid workflow run or attempt.", CiGateError.InvalidEvidence);
        using var doc = await GetJsonAsync($"repos/{repo}/actions/runs/{runId}/attempts/{attempt}", token).ConfigureAwait(false);
        return ParseWorkflowRun(doc.RootElement);
    }

    public async Task<GitHubPaginatedResult<GitHubWorkflowRun>> ListWorkflowRunsForHeadAsync(
        string repository, string workflowFile, string eventName, string headSha, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        var sha = RequireCommit(headSha);
        var file = Uri.EscapeDataString(workflowFile);
        var ev = Uri.EscapeDataString(eventName);
        var (items, complete) = await GetPaginatedArrayPropertyAsync(
            $"repos/{repo}/actions/workflows/{file}/runs?event={ev}&head_sha={sha}&per_page=100",
            "workflow_runs",
            ParseWorkflowRun,
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task<GitHubPaginatedResult<GitHubWorkflowJob>> ListWorkflowRunJobsAsync(
        string repository, long runId, int attempt, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (runId <= 0 || attempt <= 0) throw new CiGateFailure("Invalid workflow run or attempt.", CiGateError.InvalidEvidence);
        var (items, complete) = await GetPaginatedArrayPropertyAsync(
            $"repos/{repo}/actions/runs/{runId}/attempts/{attempt}/jobs?per_page=100",
            "jobs",
            ParseWorkflowJob,
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task<GitHubPaginatedResult<GitHubArtifact>> ListWorkflowRunArtifactsAsync(
        string repository, long runId, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (runId <= 0) throw new CiGateFailure("Invalid workflow run.", CiGateError.InvalidEvidence);
        var (items, complete) = await GetPaginatedArrayPropertyAsync(
            $"repos/{repo}/actions/runs/{runId}/artifacts?per_page=100",
            "artifacts",
            ParseArtifact,
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task DownloadAndExtractArtifactAsync(
        string repository, long artifactId, string destinationDirectory, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (artifactId <= 0) throw new CiGateFailure("Invalid artifact identifier.", CiGateError.InvalidEvidence);

        using var request = CreateRequest(new Uri(_baseUri, $"repos/{repo}/actions/artifacts/{artifactId}/zip"));
        using var initial = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        HttpResponseMessage response;
        if (initial.StatusCode is HttpStatusCode.Found or HttpStatusCode.MovedPermanently or HttpStatusCode.TemporaryRedirect or HttpStatusCode.SeeOther)
        {
            var location = initial.Headers.Location
                ?? throw new CiGateFailure("Missing artifact download redirect.", CiGateError.InvalidEvidence);
            var target = location.IsAbsoluteUri ? location : new Uri(_baseUri, location);
            if (!(target.Scheme == Uri.UriSchemeHttps || (target.Scheme == Uri.UriSchemeHttp && target.Host == "127.0.0.1")))
                throw new CiGateFailure("Rejected insecure artifact redirect.", CiGateError.InvalidEvidence);
            using var redirectReq = new HttpRequestMessage(HttpMethod.Get, target);
            redirectReq.Headers.UserAgent.ParseAdd("Pal.Build/1.0");
            // Never forward GITHUB_TOKEN to a different origin.
            if (Uri.Compare(target, _baseUri, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) == 0)
                redirectReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
            response = await _downloadClient.SendAsync(redirectReq, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        }
        else
        {
            response = initial;
        }

        try
        {
            if (response.StatusCode != HttpStatusCode.OK)
                throw new CiGateFailure("Failed to download CI artifact.", CiGateError.InvalidEvidence);

            await using var memory = new MemoryStream();
            await using (var network = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            {
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await network.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxArtifactZipBytes)
                        throw new CiGateFailure("CI artifact exceeds size limit.", CiGateError.InvalidEvidence);
                    memory.Write(buffer, 0, read);
                }
            }

            memory.Position = 0;
            Directory.CreateDirectory(destinationDirectory);
            var rootFull = Path.GetFullPath(destinationDirectory);
            using var archive = new ZipArchive(memory, ZipArchiveMode.Read, leaveOpen: false);
            if (archive.Entries.Count == 0 || archive.Entries.Count > MaxArtifactEntries)
                throw new CiGateFailure("Unexpected CI artifact entry count.", CiGateError.InvalidEvidence);

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in archive.Entries)
            {
                var normalized = entry.FullName.Replace('\\', '/');
                if (normalized.EndsWith("/", StringComparison.Ordinal)) continue;
                var allowed = normalized == "run-summary.json" ||
                    (normalized.StartsWith("trx/", StringComparison.Ordinal) &&
                     SafeTrxName.IsMatch(normalized[4..]));
                if (!allowed || !seen.Add(normalized))
                    throw new CiGateFailure("Unexpected or duplicate file in CI artifact.", CiGateError.InvalidEvidence);

                var targetPath = Path.GetFullPath(Path.Combine(rootFull, normalized));
                var relative = Path.GetRelativePath(rootFull, targetPath);
                if (Path.IsPathRooted(relative) || relative == ".." || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new CiGateFailure("Artifact entry escapes destination.", CiGateError.InvalidEvidence);

                Directory.CreateDirectory(Path.GetDirectoryName(targetPath)!);
                await using var entryStream = entry.Open();
                await using var fileStream = new FileStream(targetPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                await entryStream.CopyToAsync(fileStream, token).ConfigureAwait(false);
            }
        }
        finally
        {
            if (!ReferenceEquals(response, initial)) response.Dispose();
        }
    }

    public async Task<GitHubPaginatedResult<GitHubTimelineEvent>> ListIssueTimelineAsync(
        string repository, long issueNumber, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (issueNumber <= 0) throw new CiGateFailure("Invalid issue number.", CiGateError.PullRequestEvent);
        var (items, complete) = await GetPaginatedRootArrayAsync(
            $"repos/{repo}/issues/{issueNumber}/timeline?per_page=100",
            ParseTimelineEvent,
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task<GitHubReview?> GetPullRequestReviewAsync(
        string repository, long pullRequestNumber, long reviewId, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (pullRequestNumber <= 0 || reviewId <= 0) return null;
        using var doc = await TryGetJsonAsync($"repos/{repo}/pulls/{pullRequestNumber}/reviews/{reviewId}", token).ConfigureAwait(false);
        if (doc == null) return null;
        var root = doc.RootElement;
        return new GitHubReview(
            root.GetProperty("id").GetInt64(),
            root.GetProperty("state").GetString() ?? "",
            root.TryGetProperty("commit_id", out var commit) && commit.ValueKind == JsonValueKind.String ? commit.GetString() : null,
            root.TryGetProperty("user", out var user) && user.ValueKind == JsonValueKind.Object &&
                user.TryGetProperty("login", out var login) && login.ValueKind == JsonValueKind.String ? login.GetString() : null);
    }

    public async Task<string?> GetCollaboratorPermissionAsync(string repository, string username, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (string.IsNullOrWhiteSpace(username)) return null;
        using var doc = await TryGetJsonAsync($"repos/{repo}/collaborators/{Uri.EscapeDataString(username)}/permission", token).ConfigureAwait(false);
        if (doc == null) return null;
        return doc.RootElement.TryGetProperty("permission", out var perm) && perm.ValueKind == JsonValueKind.String
            ? perm.GetString() : null;
    }

    public async Task<GitHubIssue?> GetIssueAsync(string repository, int issueNumber, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (issueNumber <= 0) return null;
        using var doc = await TryGetJsonAsync($"repos/{repo}/issues/{issueNumber}", token).ConfigureAwait(false);
        return doc == null ? null : ParseIssue(doc.RootElement);
    }

    public async Task<GitHubPaginatedResult<GitHubIssue>> ListOpenIssuesByLabelAsync(
        string repository, string label, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        var encoded = Uri.EscapeDataString(label);
        var (items, complete) = await GetPaginatedRootArrayAsync(
            $"repos/{repo}/issues?state=open&labels={encoded}&per_page=100",
            ParseIssue,
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task<GitHubCompareResult?> CompareCommitsAsync(
        string repository, string baseSha, string headSha, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        var b = RequireCommit(baseSha);
        var h = RequireCommit(headSha);
        using var doc = await TryGetJsonAsync($"repos/{repo}/compare/{b}...{h}", token).ConfigureAwait(false);
        if (doc == null) return null;
        var root = doc.RootElement;
        string? mergeBase = null;
        if (root.TryGetProperty("merge_base_commit", out var mb) && mb.ValueKind == JsonValueKind.Object &&
            mb.TryGetProperty("sha", out var mbSha) && mbSha.ValueKind == JsonValueKind.String &&
            ShadowIdentity.Digest(mbSha.GetString(), 40))
            mergeBase = mbSha.GetString()!.ToLowerInvariant();
        return new GitHubCompareResult(
            root.GetProperty("status").GetString() ?? "",
            root.GetProperty("ahead_by").GetInt32(),
            root.GetProperty("behind_by").GetInt32(),
            mergeBase);
    }

    public async Task<GitHubPaginatedResult<GitHubPullRequestFile>> ListPullRequestFilesAsync(
        string repository, long pullRequestNumber, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        if (pullRequestNumber <= 0) throw new CiGateFailure("Invalid pull request number.", CiGateError.PullRequestEvent);
        var (items, complete) = await GetPaginatedRootArrayAsync(
            $"repos/{repo}/pulls/{pullRequestNumber}/files?per_page=100",
            el => new GitHubPullRequestFile(
                el.GetProperty("filename").GetString() ?? "",
                el.TryGetProperty("status", out var s) && s.ValueKind == JsonValueKind.String ? s.GetString() ?? "" : "",
                el.TryGetProperty("previous_filename", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null),
            token).ConfigureAwait(false);
        return new(items, complete);
    }

    public async Task<GitHubFileContent?> GetFileAtCommitAsync(
        string repository, string path, string commitSha, CancellationToken token)
    {
        var repo = ValidateRepository(repository);
        var sha = RequireCommit(commitSha);
        var normalized = path.TrimStart('/');
        if (string.IsNullOrWhiteSpace(normalized) || normalized.Contains("..", StringComparison.Ordinal))
            throw new CiGateFailure("Invalid repository content path.", CiGateError.InvalidEvidence);
        var escapedPath = string.Join('/', normalized.Split('/').Select(Uri.EscapeDataString));
        using var doc = await TryGetJsonAsync($"repos/{repo}/contents/{escapedPath}?ref={sha}", token).ConfigureAwait(false);
        if (doc == null) return null;
        var root = doc.RootElement;
        if (root.TryGetProperty("type", out var type) && type.GetString() != "file")
            throw new CiGateFailure("Expected file content at protected commit.", CiGateError.InvalidEvidence);
        if (root.TryGetProperty("encoding", out var encoding) && encoding.GetString() != "base64")
            throw new CiGateFailure("Unsupported GitHub content encoding.", CiGateError.InvalidEvidence);
        var rawBase64 = (root.GetProperty("content").GetString() ?? "").Replace("\n", "", StringComparison.Ordinal).Replace("\r", "", StringComparison.Ordinal);
        var bytes = Convert.FromBase64String(rawBase64);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        return new GitHubFileContent(normalized, sha, bytes, digest);
    }

    private HttpRequestMessage CreateRequest(Uri uri)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        request.Headers.UserAgent.ParseAdd("Pal.Build/1.0");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        return request;
    }

    private async Task<JsonDocument> GetJsonAsync(string relativePath, CancellationToken token)
    {
        using var request = CreateRequest(new Uri(_baseUri, relativePath));
        using var response = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new CiGateFailure($"GitHub API request failed (HTTP {(int)response.StatusCode}).", CiGateError.InvalidEvidence);
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        return JsonDocument.Parse(bytes, StrictJson);
    }

    private async Task<JsonDocument?> TryGetJsonAsync(string relativePath, CancellationToken token)
    {
        using var request = CreateRequest(new Uri(_baseUri, relativePath));
        using var response = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (response.StatusCode != HttpStatusCode.OK)
            throw new CiGateFailure($"GitHub API request failed (HTTP {(int)response.StatusCode}).", CiGateError.InvalidEvidence);
        var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        return JsonDocument.Parse(bytes, StrictJson);
    }

    private async Task<(IReadOnlyList<T> Items, bool Complete)> GetPaginatedArrayPropertyAsync<T>(
        string initialRelativePath, string propertyName, Func<JsonElement, T> parser, CancellationToken token)
    {
        var results = new List<T>();
        Uri? next = new Uri(_baseUri, initialRelativePath);
        for (var page = 0; page < MaxPages && next != null; page++)
        {
            if (Uri.Compare(next, _baseUri, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
                throw new CiGateFailure("GitHub pagination escaped API origin.", CiGateError.InvalidEvidence);
            using var request = CreateRequest(next);
            using var response = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new CiGateFailure($"GitHub API pagination failed (HTTP {(int)response.StatusCode}).", CiGateError.InvalidEvidence);
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes, StrictJson);
            foreach (var item in doc.RootElement.GetProperty(propertyName).EnumerateArray())
                results.Add(parser(item));
            next = ParseNextLink(response.Headers);
        }
        return (results, next == null);
    }

    private async Task<(IReadOnlyList<T> Items, bool Complete)> GetPaginatedRootArrayAsync<T>(
        string initialRelativePath, Func<JsonElement, T> parser, CancellationToken token)
    {
        var results = new List<T>();
        Uri? next = new Uri(_baseUri, initialRelativePath);
        for (var page = 0; page < MaxPages && next != null; page++)
        {
            if (Uri.Compare(next, _baseUri, UriComponents.SchemeAndServer, UriFormat.Unescaped, StringComparison.OrdinalIgnoreCase) != 0)
                throw new CiGateFailure("GitHub pagination escaped API origin.", CiGateError.InvalidEvidence);
            using var request = CreateRequest(next);
            using var response = await _apiClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK)
                throw new CiGateFailure($"GitHub API pagination failed (HTTP {(int)response.StatusCode}).", CiGateError.InvalidEvidence);
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(bytes, StrictJson);
            foreach (var item in doc.RootElement.EnumerateArray())
                results.Add(parser(item));
            next = ParseNextLink(response.Headers);
        }
        return (results, next == null);
    }

    private Uri? ParseNextLink(HttpResponseHeaders headers)
    {
        if (!headers.TryGetValues("Link", out var values)) return null;
        foreach (var header in values)
        {
            var match = NextLinkPattern.Match(header);
            if (match.Success && Uri.TryCreate(match.Groups[1].Value, UriKind.Absolute, out var uri))
                return uri;
        }
        return null;
    }

    private static string RequireCommit(string? sha)
    {
        if (sha == null || !ShadowIdentity.Digest(sha, 40))
            throw new CiGateFailure("Invalid Git commit SHA from GitHub API.", CiGateError.InvalidEvidence);
        return sha.ToLowerInvariant();
    }

    private static GitHubWorkflowRun ParseWorkflowRun(JsonElement el)
    {
        var prs = el.TryGetProperty("pull_requests", out var prArray) && prArray.ValueKind == JsonValueKind.Array
            ? prArray.EnumerateArray()
                .Where(p => p.TryGetProperty("number", out _))
                .Select(p => p.GetProperty("number").GetInt64())
                .Distinct()
                .ToArray()
            : [];
        return new GitHubWorkflowRun(
            el.GetProperty("id").GetInt64(),
            el.TryGetProperty("run_attempt", out var att) && att.ValueKind == JsonValueKind.Number ? att.GetInt32() : 1,
            el.TryGetProperty("run_number", out var num) && num.ValueKind == JsonValueKind.Number ? num.GetInt64() : 0,
            el.TryGetProperty("path", out var path) && path.ValueKind == JsonValueKind.String ? path.GetString() ?? "" : "",
            el.GetProperty("event").GetString() ?? "",
            el.TryGetProperty("head_branch", out var branch) && branch.ValueKind == JsonValueKind.String ? branch.GetString() ?? "" : "",
            RequireCommit(el.GetProperty("head_sha").GetString()),
            el.GetProperty("status").GetString() ?? "",
            el.TryGetProperty("conclusion", out var concl) && concl.ValueKind == JsonValueKind.String ? concl.GetString() : null,
            el.GetProperty("created_at").GetDateTimeOffset(),
            el.GetProperty("updated_at").GetDateTimeOffset(),
            prs);
    }

    private static GitHubWorkflowJob ParseWorkflowJob(JsonElement el) => new(
        el.GetProperty("id").GetInt64(),
        el.GetProperty("name").GetString() ?? "",
        el.GetProperty("status").GetString() ?? "",
        el.TryGetProperty("conclusion", out var concl) && concl.ValueKind == JsonValueKind.String ? concl.GetString() : null,
        el.TryGetProperty("started_at", out var started) && started.ValueKind == JsonValueKind.String ? started.GetDateTimeOffset() : null,
        el.TryGetProperty("completed_at", out var completed) && completed.ValueKind == JsonValueKind.String ? completed.GetDateTimeOffset() : null);

    private static GitHubArtifact ParseArtifact(JsonElement el) => new(
        el.GetProperty("id").GetInt64(),
        el.GetProperty("name").GetString() ?? "",
        el.TryGetProperty("expired", out var exp) && exp.ValueKind == JsonValueKind.True,
        el.TryGetProperty("size_in_bytes", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0);

    private static GitHubTimelineEvent ParseTimelineEvent(JsonElement el)
    {
        var ev = el.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
        DateTimeOffset? created = el.TryGetProperty("created_at", out var c) && c.ValueKind == JsonValueKind.String
            ? c.GetDateTimeOffset() : null;
        if (created == null && el.TryGetProperty("committer", out var committer) && committer.ValueKind == JsonValueKind.Object &&
            committer.TryGetProperty("date", out var date) && date.ValueKind == JsonValueKind.String)
            created = date.GetDateTimeOffset();
        var label = el.TryGetProperty("label", out var l) && l.ValueKind == JsonValueKind.Object &&
            l.TryGetProperty("name", out var ln) && ln.ValueKind == JsonValueKind.String ? ln.GetString() : null;
        var commitId = el.TryGetProperty("sha", out var sha) && sha.ValueKind == JsonValueKind.String ? sha.GetString()
            : el.TryGetProperty("commit_id", out var cid) && cid.ValueKind == JsonValueKind.String ? cid.GetString() : null;
        var after = el.TryGetProperty("after", out var a) && a.ValueKind == JsonValueKind.String ? a.GetString() : null;
        return new GitHubTimelineEvent(ev, created, label, commitId?.ToLowerInvariant(), after?.ToLowerInvariant());
    }

    private static GitHubIssue ParseIssue(JsonElement el) => new(
        el.GetProperty("number").GetInt32(),
        el.GetProperty("state").GetString() ?? "",
        el.TryGetProperty("labels", out var labels) && labels.ValueKind == JsonValueKind.Array
            ? labels.EnumerateArray().Select(l => l.GetProperty("name").GetString() ?? "").Where(n => n.Length > 0).ToArray()
            : []);
}
