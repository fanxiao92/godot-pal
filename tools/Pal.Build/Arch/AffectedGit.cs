using System.Text.Json;
using Pal.Build.Core;

namespace Pal.Build.Arch;

// Carry provenance even through the original GetChangedFilesFromGitAsync -> ResolveSelection(files) API.
internal sealed class ComparedPaths(string[] paths, GitComparison git) : System.Collections.ObjectModel.ReadOnlyCollection<string>(paths)
{
    internal GitComparison Git { get; } = git;
}

internal sealed class AffectedGit(string root, CancellationToken token)
{
    private static readonly Dictionary<string, string?> EnvironmentOverrides = new()
    {
        ["GIT_NO_LAZY_FETCH"] = "1",
        ["GIT_NO_REPLACE_OBJECTS"] = "1",
    };

    private readonly SortedSet<string> files = new(StringComparer.Ordinal);
    private readonly SortedSet<string> failures = new(StringComparer.Ordinal);
    private readonly SortedSet<string> removed = new(StringComparer.Ordinal);

    public async Task<GitChangedFilesResult> CompareAsync(string? baseRef)
    {
        var tested = await ResolveAsync("HEAD").ConfigureAwait(false)
            ?? throw new InvalidOperationException("Cannot identify tested commit.");
        if (await RunAsync(["rev-parse", "--show-prefix"]).ConfigureAwait(false) is not ("\n" or "\r\n"))
            throw new InvalidOperationException("Expected repository root for Git comparison.");
        var shallow = (await RunAsync(["rev-parse", "--is-shallow-repository"]).ConfigureAwait(false))!.TrimEnd('\r', '\n');
        if (shallow is not ("true" or "false")) throw new InvalidDataException("Malformed Git history status.");

        var isPr = Environment.GetEnvironmentVariable("GITHUB_EVENT_NAME") is "pull_request" or "pull_request_target" ||
            !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("GITHUB_HEAD_REF"));
        string? baseTip;
        string? prHead = null;
        string? mergeBase = null;
        bool baseAvailable;
        var headAvailable = true;
        if (isPr)
        {
            // --base is a local hint, never an override of the event's immutable endpoints.
            (baseTip, prHead) = ReadPullRequest();
            baseAvailable = baseTip != null && await ResolveAsync(baseTip).ConfigureAwait(false) == baseTip;
            headAvailable = prHead != null && await ResolveAsync(prHead).ConfigureAwait(false) == prHead;
            if (!baseAvailable || !headAvailable) failures.Add("Missing pull request base or head commit.");
        }
        else
        {
            baseTip = string.IsNullOrWhiteSpace(baseRef)
                ? await DefaultBaseAsync().ConfigureAwait(false)
                : await ExplicitBaseAsync(baseRef).ConfigureAwait(false);
            baseAvailable = baseTip != null;
            if (!baseAvailable) failures.Add("No trustworthy Git comparison base.");
        }

        // Incomplete history forbids selection, but a provable edge can still witness a deletion.
        if (shallow == "true") failures.Add("Shallow Git history.");
        if (baseAvailable && baseTip != null && (!isPr || prHead != null))
        {
            var head = prHead ?? tested;
            var testedMerge = tested != head;
            if (testedMerge && !(await ParentsAsync(tested).ConfigureAwait(false)).SequenceEqual(new[] { baseTip, head }))
            {
                // Do not use even a valid PR diff as deletion evidence for an unrelated checkout.
                failures.Add("Tested commit is neither PR head nor the expected merge.");
            }
            else
            {
                if (headAvailable)
                {
                    mergeBase = await MergeBaseAsync(baseTip, head, shallow == "true").ConfigureAwait(false);
                    if (mergeBase != null) await DiffAsync(mergeBase, head).ConfigureAwait(false);
                }
                // The verified first parent is a separate comparison, never a substitute PR merge-base.
                if (testedMerge) await DiffAsync(baseTip, tested).ConfigureAwait(false);
            }
        }

        // Do not let an unstaged reversal cancel a staged or committed edit.
        var staged = await DiffAsync("--cached", tested).ConfigureAwait(false);
        var working = await DiffAsync().ConfigureAwait(false);
        var untracked = await RunAsync(["ls-files", "--others", "--exclude-standard", "-z"]).ConfigureAwait(false);
        foreach (var file in Fields(untracked!)) AddPath(file);
        if (isPr && (staged || working || untracked!.Length != 0)) failures.Add("Pull request checkout is not clean.");
        if (await ResolveAsync("HEAD").ConfigureAwait(false) != tested)
            throw new InvalidOperationException("Tested commit changed during Git comparison.");

        var git = new GitComparison(isPr ? "pull_request" : "local", baseTip, mergeBase, prHead, tested, [.. failures])
        {
            RemovedPaths = removed.ToList().AsReadOnly(),
        };
        return new GitChangedFilesResult(mergeBase ?? string.Empty, new ComparedPaths([.. files], git)) { Git = git };
    }

    private async Task<string?> MergeBaseAsync(string baseTip, string head, bool shallow)
    {
        var common = await RunAsync(["merge-base", "--all", baseTip, head], allowMissing: true).ConfigureAwait(false);
        if (common != null)
        {
            var bases = common.TrimEnd('\r', '\n').Split('\n').Select(Commit).ToArray();
            if (bases.Length == 1) return bases[0];
            failures.Add("Ambiguous Git merge base.");
        }
        else if (shallow && (await ParentsAsync(head).ConfigureAwait(false)).Contains(baseTip))
            return baseTip; // A shallow boundary hides even a direct parent from merge-base.
        else failures.Add("No common Git ancestor.");
        return null;
    }

    private async Task<string[]> ParentsAsync(string commit)
    {
        // rev-list omits parents at a shallow boundary. Only use the immutable object's parent headers.
        var raw = await RunAsync(["cat-file", "commit", commit]).ConfigureAwait(false);
        using var reader = new StringReader(raw!);
        if (reader.ReadLine() is not { } tree || !tree.StartsWith("tree ", StringComparison.Ordinal))
            throw new InvalidDataException("Malformed Git commit header.");
        _ = Commit(tree[5..]);
        var parents = new List<string>();
        while (reader.ReadLine() is { } line && line.StartsWith("parent ", StringComparison.Ordinal))
            parents.Add(Commit(line[7..]));
        return [.. parents];
    }

    private static (string? Base, string? Head) ReadPullRequest()
    {
        var path = Environment.GetEnvironmentVariable("GITHUB_EVENT_PATH");
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return (null, null);
        using var stream = File.OpenRead(path);
        using var doc = JsonDocument.Parse(stream, new JsonDocumentOptions { AllowDuplicateProperties = false });
        if (!doc.RootElement.TryGetProperty("pull_request", out var pr)) return (null, null);
        string? Sha(string key) => pr.TryGetProperty(key, out var part) && part.TryGetProperty("sha", out var sha)
            ? Commit(sha.GetString() ?? "") : null;
        return (Sha("base"), Sha("head"));
    }

    private static string Commit(string raw)
    {
        var value = raw.TrimEnd('\r', '\n');
        if (value.Length is not (40 or 64) || !value.All(char.IsAsciiHexDigit) || value.All(c => c == '0'))
            throw new InvalidDataException("Invalid Git commit identity.");
        return value.ToLowerInvariant();
    }

    private async Task<string?> DefaultBaseAsync()
    {
        // Do not let revision DWIM substitute a tag (even a tag called refs/heads/main).
        var refs = await RunAsync(["for-each-ref", "--format=%(refname) %(objectname)",
            "refs/remotes/origin/main", "refs/heads/main"]).ConfigureAwait(false);
        var tips = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in refs!.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var fields = line.Split(' ');
            if (fields.Length != 2) throw new InvalidDataException("Malformed Git reference.");
            if (fields[0] is "refs/remotes/origin/main" or "refs/heads/main") tips.Add(fields[0], Commit(fields[1]));
        }
        return tips.GetValueOrDefault("refs/remotes/origin/main") ?? tips.GetValueOrDefault("refs/heads/main");
    }

    private async Task<string?> ExplicitBaseAsync(string reference)
    {
        // Quiet probing distinguishes a missing base from an execution error. It also suppresses ambiguity
        // warnings, so check successful resolutions with warnings forced on, without exposing stderr.
        var resolved = await ResolveAsync(reference).ConfigureAwait(false);
        if (resolved == null) return null;
        var check = await ProcessRunner.RunCaptureRawAsync("git", ["-c", "core.warnAmbiguousRefs=true", "rev-parse",
            "--verify", "--end-of-options", reference + "^{commit}"], root, token, EnvironmentOverrides).ConfigureAwait(false);
        if (check.ExitCode != 0)
            throw new CheckProcessException("git", check.ExitCode, $"Git rev-parse failed (exit {check.ExitCode}).");
        if (Commit(check.StdOut) != resolved) throw new InvalidDataException("Git comparison base changed.");
        if (check.StdErr.Length == 0) return resolved;
        failures.Add("Ambiguous Git comparison base.");
        return null;
    }

    private async Task<string?> ResolveAsync(string reference)
    {
        var output = await RunAsync(["rev-parse", "--verify", "--quiet", "--end-of-options", reference + "^{commit}"],
            allowMissing: true).ConfigureAwait(false);
        return output == null ? null : Commit(output);
    }

    private async Task<bool> DiffAsync(params string[] revisions)
    {
        var raw = await RunAsync(["diff", "--no-ext-diff", "--no-textconv", "--ignore-submodules=none", "--name-status",
            "-z", "-M", "-C", "--find-copies-harder", "-l0", .. revisions, "--"]).ConfigureAwait(false);
        var tokens = Fields(raw!);
        for (var i = 0; i < tokens.Length;)
        {
            var status = tokens[i++];
            var pair = status.Length == 4 && status[0] is 'R' or 'C' && status[1..].All(char.IsAsciiDigit) &&
                string.CompareOrdinal(status[1..], "100") <= 0;
            if ((!pair && status is not ("A" or "D" or "M" or "T" or "U")) || i + (pair ? 2 : 1) > tokens.Length)
                throw new InvalidDataException("Malformed Git diff record.");
            if (status == "U") failures.Add("Unmerged index entries.");
            var first = tokens[i++];
            AddPath(first);
            if (status[0] is 'D' or 'R') removed.Add(first);
            if (pair) AddPath(tokens[i++]);
        }
        return tokens.Length != 0;
    }

    private static string[] Fields(string output)
    {
        if (output.Length == 0) return [];
        if (output[^1] != '\0') throw new InvalidDataException("Truncated Git path list.");
        return output[..^1].Split('\0');
    }

    private void AddPath(string path)
    {
        if (path.Split('/').Any(segment => segment is "" or "." or "..") || Path.IsPathRooted(path))
            throw new InvalidDataException("Invalid repository-relative Git path.");
        files.Add(path);
    }

    private async Task<string?> RunAsync(string[] args, bool allowMissing = false)
    {
        var result = await ProcessRunner.RunCaptureRawAsync("git", args, root, token, EnvironmentOverrides).ConfigureAwait(false);
        if (result.ExitCode == 0)
        {
            if (args[0] == "for-each-ref" && result.StdErr.Length != 0)
                throw new InvalidDataException("Cannot reliably enumerate Git references.");
            return result.StdOut;
        }
        if (allowMissing && result.ExitCode == 1 && result.StdOut.Length == 0 && result.StdErr.Length == 0) return null;
        throw new CheckProcessException("git", result.ExitCode, $"Git {args[0]} failed (exit {result.ExitCode}).");
    }
}
