using System.Text;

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
    private readonly bool _caseInsensitive;

    public LogPathRedactor(
        string? worktreeRoot = null,
        string? externalAssetsRoot = null,
        string? homeRoot = null,
        bool caseInsensitive = false,
        IReadOnlyList<string>? additionalExternalAssetRoots = null)
    {
        _caseInsensitive = caseInsensitive;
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
        var effectiveWorktreeRoot = string.IsNullOrWhiteSpace(worktreeRoot)
            ? TryDiscoverWorktreeRoot(Environment.CurrentDirectory)
                ?? TryDiscoverWorktreeRoot(AppContext.BaseDirectory)
            : worktreeRoot;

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
            worktreeRoot: effectiveWorktreeRoot,
            externalAssetsRoot: externalAssetsRoot,
            homeRoot: home,
            caseInsensitive: OperatingSystem.IsWindows(),
            additionalExternalAssetRoots: extraExternalRoots);
    }

    public static string? TryDiscoverWorktreeRoot(string? startDirectory)
    {
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return null;
        }

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(startDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        string? current = fullPath;
        while (!string.IsNullOrEmpty(current))
        {
            var gitPath = Path.Combine(current, ".git");
            if (Path.Exists(gitPath))
            {
                return current;
            }

            var parent = Path.GetDirectoryName(current);
            if (string.Equals(parent, current, StringComparison.Ordinal))
            {
                break;
            }

            current = parent;
        }

        return null;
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

    public string RedactText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        if (_rules.Length == 0)
        {
            return text;
        }

        StringBuilder? builder = null;
        int copiedUpTo = 0;
        int index = 0;

        while (index < text.Length)
        {
            if (HasValidStartBoundary(text, index) && TryMatchRule(text, index, out var rootLength, out var prefix))
            {
                builder ??= new StringBuilder(text.Length);
                if (index > copiedUpTo)
                {
                    builder.Append(text, copiedUpTo, index - copiedUpTo);
                }

                builder.Append(prefix);
                index += rootLength;

                if (index < text.Length && (text[index] == '/' || text[index] == '\\'))
                {
                    while (index < text.Length && !IsPathTerminator(text[index]))
                    {
                        builder.Append(text[index] == '\\' ? '/' : text[index]);
                        index++;
                    }
                }

                copiedUpTo = index;
                continue;
            }

            index++;
        }

        if (builder is null)
        {
            return text;
        }

        if (copiedUpTo < text.Length)
        {
            builder.Append(text, copiedUpTo, text.Length - copiedUpTo);
        }

        return builder.ToString();
    }

    private bool TryMatchRule(string text, int startIndex, out int rootLength, out string prefix)
    {
        foreach (var (root, candidatePrefix) in _rules)
        {
            if (startIndex + root.Length > text.Length)
            {
                continue;
            }

            if (!MatchesRootAt(text, startIndex, root))
            {
                continue;
            }

            int endIndex = startIndex + root.Length;
            if (!HasValidEndBoundary(text, endIndex))
            {
                continue;
            }

            rootLength = root.Length;
            prefix = candidatePrefix;
            return true;
        }

        rootLength = 0;
        prefix = string.Empty;
        return false;
    }

    private bool MatchesRootAt(string text, int startIndex, string normalizedRoot)
    {
        for (int i = 0; i < normalizedRoot.Length; i++)
        {
            char rootChar = normalizedRoot[i];
            char textChar = text[startIndex + i];

            if (rootChar == '/')
            {
                if (textChar != '/' && textChar != '\\')
                {
                    return false;
                }

                continue;
            }

            if (textChar == rootChar)
            {
                continue;
            }

            if (!_caseInsensitive || char.ToUpperInvariant(textChar) != char.ToUpperInvariant(rootChar))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasValidStartBoundary(string text, int index)
    {
        if (index == 0)
        {
            return true;
        }

        char prev = text[index - 1];
        return !(char.IsLetterOrDigit(prev) || prev is '_' or '-' or '/' or '\\');
    }

    private static bool HasValidEndBoundary(string text, int endIndex)
    {
        if (endIndex >= text.Length)
        {
            return true;
        }

        char next = text[endIndex];
        if (next is '/' or '\\')
        {
            return true;
        }

        if (char.IsLetterOrDigit(next) || next is '_' or '-')
        {
            return false;
        }

        if (next == '.'
            && endIndex + 1 < text.Length
            && (char.IsLetterOrDigit(text[endIndex + 1]) || text[endIndex + 1] is '_' or '-'))
        {
            return false;
        }

        return true;
    }

    private static bool IsPathTerminator(char c) =>
        char.IsWhiteSpace(c) || c is '\'' or '"' or ')' or ']' or '}' or ',' or ';' or '>' or '<';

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
