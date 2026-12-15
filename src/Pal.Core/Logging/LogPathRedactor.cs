namespace Pal.Core.Logging;

/// <summary>
/// Deterministic path redactor/relativizer that prevents private host directories
/// from leaking into structured logs or CI artifacts (ADR-0018).
/// </summary>
public sealed class LogPathRedactor
{
    public const string WorktreePrefix = "<worktree>";
    public const string ExternalAssetsPrefix = "<external-assets>";
    public const string HomePrefix = "<home>";

    private readonly (string NormalizedRoot, string Prefix)[] _rules;
    private readonly StringComparison _comparison;

    public LogPathRedactor(
        string? worktreeRoot = null,
        string? externalAssetsRoot = null,
        string? homeRoot = null,
        bool caseInsensitive = false,
        IReadOnlyList<string>? additionalExternalAssetRoots = null)
    {
        _comparison = caseInsensitive ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var rules = new List<(string NormalizedRoot, string Prefix)>();
        AddRule(rules, externalAssetsRoot, ExternalAssetsPrefix);
        if (additionalExternalAssetRoots is not null)
        {
            foreach (var extra in additionalExternalAssetRoots)
            {
                AddRule(rules, extra, ExternalAssetsPrefix);
            }
        }

        AddRule(rules, worktreeRoot, WorktreePrefix);
        AddRule(rules, homeRoot, HomePrefix);

        // Sort longest root first so nested roots (e.g. external-assets inside worktree inside home)
        // always match the most specific canonical prefix.
        rules.Sort((a, b) => b.NormalizedRoot.Length.CompareTo(a.NormalizedRoot.Length));
        _rules = rules.ToArray();
    }

    public static LogPathRedactor CreateFromEnvironment(
        string? worktreeRoot = null,
        string? externalAssetsRoot = null)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (string.IsNullOrWhiteSpace(home))
        {
            home = Environment.GetEnvironmentVariable("HOME");
        }

        var extraExternalRoots = new List<string>();
        var packDir = Environment.GetEnvironmentVariable("PAL_ASSETS_PACK_DIR");
        if (!string.IsNullOrWhiteSpace(packDir))
        {
            extraExternalRoots.Add(packDir);
        }

        var rawDataDir = Environment.GetEnvironmentVariable("PAL_RAW_DATA_DIR");
        if (!string.IsNullOrWhiteSpace(rawDataDir))
        {
            extraExternalRoots.Add(rawDataDir);
        }

        return new LogPathRedactor(
            worktreeRoot: worktreeRoot,
            externalAssetsRoot: externalAssetsRoot,
            homeRoot: home,
            caseInsensitive: OperatingSystem.IsWindows(),
            additionalExternalAssetRoots: extraExternalRoots);
    }

    public string Redact(string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return string.Empty;
        }

        if (path.StartsWith("res://", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("user://", StringComparison.OrdinalIgnoreCase))
        {
            return path;
        }

        var normalized = NormalizePath(path);
        foreach (var (root, prefix) in _rules)
        {
            if (normalized.Length < root.Length)
            {
                continue;
            }

            if (!normalized.StartsWith(root, _comparison))
            {
                continue;
            }

            if (normalized.Length == root.Length)
            {
                return prefix;
            }

            if (normalized[root.Length] == '/')
            {
                return string.Concat(prefix, normalized.AsSpan(root.Length));
            }
        }

        return normalized;
    }

    private static void AddRule(List<(string NormalizedRoot, string Prefix)> rules, string? root, string prefix)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return;
        }

        var normalized = NormalizePath(root).TrimEnd('/');
        if (normalized.Length == 0)
        {
            return;
        }

        rules.Add((normalized, prefix));
    }

    private static string NormalizePath(string path) => path.Replace('\\', '/');
}
