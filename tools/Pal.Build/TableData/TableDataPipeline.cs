using System.Text;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.TableData;

public static class TableDataPipeline
{
    public const string LubanDllRel = "tools/Luban/Luban.dll";
    public const string LubanConfRel = "tabledata/luban.conf";
    public const string AssetsRootRel = "tabledata/assets";
    public const string OutputCodeDirRel = "src/Pal.Gameplay.TableData/Generated";
    public const string OutputDataDirRel = "tabledata/output/json";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public static async Task GenerateAsync(
        string repoRoot,
        TextWriter? output = null,
        Action<string, int>? processExited = null,
        LogPathRedactor? pathRedactor = null,
        CancellationToken cancellationToken = default)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repoRoot);
        var redactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment(root);
        EnsureInputsExist(root);

        var stagingRoot = CreateTempStagingDir("gen");
        try
        {
            var (codeFiles, dataFiles) = await RunLubanNormalizedAsync(
                root,
                stagingRoot,
                phaseName: "luban-gen",
                processExited,
                redactor,
                cancellationToken).ConfigureAwait(false);

            var targetCodeDir = CombineRepoPath(root, OutputCodeDirRel);
            var targetDataDir = CombineRepoPath(root, OutputDataDirRel);
            SyncDirectoryAtomically(codeFiles, targetCodeDir);
            SyncDirectoryAtomically(dataFiles, targetDataDir);

            writer.WriteLine(
                $"PASS tabledata-gen: generated {codeFiles.Count} code files and {dataFiles.Count} data files (UTF-8 no-BOM, LF).");
        }
        finally
        {
            DeleteTempDirectory(stagingRoot);
        }
    }

    public static async Task CheckAsync(
        string repoRoot,
        TextWriter? output = null,
        Action<string, int>? processExited = null,
        LogPathRedactor? pathRedactor = null,
        CancellationToken cancellationToken = default)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repoRoot);
        var redactor = pathRedactor ?? LogPathRedactor.CreateFromEnvironment(root);
        EnsureInputsExist(root);

        var run1Root = CreateTempStagingDir("check-run1");
        var run2Root = CreateTempStagingDir("check-run2");
        try
        {
            var run1 = await RunLubanNormalizedAsync(
                root,
                run1Root,
                phaseName: "luban-check-run1",
                processExited,
                redactor,
                cancellationToken).ConfigureAwait(false);

            var run2 = await RunLubanNormalizedAsync(
                root,
                run2Root,
                phaseName: "luban-check-run2",
                processExited,
                redactor,
                cancellationToken).ConfigureAwait(false);

            AssertSnapshotEqual(
                run1.CodeFiles,
                run2.CodeFiles,
                OutputCodeDirRel,
                isDeterminismCheck: true);
            AssertSnapshotEqual(
                run1.DataFiles,
                run2.DataFiles,
                OutputDataDirRel,
                isDeterminismCheck: true);

            var committedCode = ReadTree(CombineRepoPath(root, OutputCodeDirRel), normalize: false);
            var committedData = ReadTree(CombineRepoPath(root, OutputDataDirRel), normalize: false);

            AssertSnapshotEqual(
                run1.CodeFiles,
                committedCode,
                OutputCodeDirRel,
                isDeterminismCheck: false);
            AssertSnapshotEqual(
                run1.DataFiles,
                committedData,
                OutputDataDirRel,
                isDeterminismCheck: false);

            writer.WriteLine(
                $"PASS check-tabledata: double-run determinism and zero-drift verified ({run1.CodeFiles.Count} code files, {run1.DataFiles.Count} data files).");
        }
        finally
        {
            DeleteTempDirectory(run1Root);
            DeleteTempDirectory(run2Root);
        }
    }

    private static void EnsureInputsExist(string root)
    {
        var lubanDll = CombineRepoPath(root, LubanDllRel);
        if (!File.Exists(lubanDll))
        {
            throw new InvalidOperationException($"Vendored Luban assembly missing: {LubanDllRel}.");
        }

        var lubanConf = CombineRepoPath(root, LubanConfRel);
        if (!File.Exists(lubanConf))
        {
            throw new InvalidOperationException($"Luban configuration missing: {LubanConfRel}.");
        }

        var assetsRoot = CombineRepoPath(root, AssetsRootRel);
        if (!Directory.Exists(assetsRoot))
        {
            throw new InvalidOperationException($"TableData copyright-free asset root missing: {AssetsRootRel}.");
        }
    }

    private static async Task<(Dictionary<string, byte[]> CodeFiles, Dictionary<string, byte[]> DataFiles)> RunLubanNormalizedAsync(
        string root,
        string stagingRoot,
        string phaseName,
        Action<string, int>? processExited,
        LogPathRedactor redactor,
        CancellationToken cancellationToken)
    {
        var lubanDll = CombineRepoPath(root, LubanDllRel);
        var lubanConf = CombineRepoPath(root, LubanConfRel);
        var assetsRoot = CombineRepoPath(root, AssetsRootRel);
        var stagingCodeDir = Path.Combine(stagingRoot, "code");
        var stagingDataDir = Path.Combine(stagingRoot, "json");
        Directory.CreateDirectory(stagingCodeDir);
        Directory.CreateDirectory(stagingDataDir);

        string[] args =
        [
            lubanDll,
            "-t", "default",
            "-c", "cs-dotnet-json",
            "-d", "json",
            "--strict",
            "--locale", "en",
            "--conf", lubanConf,
            "-x", $"outputCodeDir={stagingCodeDir}",
            "-x", $"outputDataDir={stagingDataDir}",
            "-x", $"pathValidator.rootDir={assetsRoot}",
        ];

        var res = await ProcessRunner.RunCaptureAsync("dotnet", args, root, cancellationToken).ConfigureAwait(false);
        processExited?.Invoke(phaseName, res.ExitCode);

        if (res.ExitCode != 0)
        {
            var summary = FormatLubanFailure(root, stagingRoot, redactor, res.StdOut, res.StdErr);
            throw new InvalidOperationException(
                $"Luban {phaseName} failed (exit {res.ExitCode}): {summary}");
        }

        var codeFiles = ReadTree(stagingCodeDir, normalize: true);
        var dataFiles = ReadTree(stagingDataDir, normalize: true);
        if (codeFiles.Count == 0 || dataFiles.Count == 0)
        {
            throw new InvalidOperationException(
                $"Luban {phaseName} produced empty output (code={codeFiles.Count}, data={dataFiles.Count}).");
        }

        return (codeFiles, dataFiles);
    }

    private static Dictionary<string, byte[]> ReadTree(string directory, bool normalize)
    {
        var result = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        if (!Directory.Exists(directory))
        {
            return result;
        }

        foreach (var file in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .OrderBy(p => p, StringComparer.Ordinal))
        {
            var rel = Path.GetRelativePath(directory, file).Replace('\\', '/');
            var rawBytes = File.ReadAllBytes(file);
            result.Add(rel, normalize ? NormalizeTextToUtf8NoBomLf(rawBytes) : rawBytes);
        }

        return result;
    }

    private static byte[] NormalizeTextToUtf8NoBomLf(byte[] rawBytes)
    {
        var span = rawBytes.AsSpan();
        if (span.Length >= 3 && span[0] == 0xEF && span[1] == 0xBB && span[2] == 0xBF)
        {
            span = span[3..];
        }

        var text = Encoding.UTF8.GetString(span);
        var lf = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                     .Replace("\r", "\n", StringComparison.Ordinal);
        return Utf8NoBom.GetBytes(lf);
    }

    private static void SyncDirectoryAtomically(Dictionary<string, byte[]> expectedFiles, string targetDir)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var existing in Directory.EnumerateFiles(targetDir, "*", SearchOption.AllDirectories).ToArray())
        {
            var rel = Path.GetRelativePath(targetDir, existing).Replace('\\', '/');
            if (!expectedFiles.ContainsKey(rel))
            {
                File.Delete(existing);
            }
        }

        foreach (var (rel, bytes) in expectedFiles.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            var destPath = Path.Combine(targetDir, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
            File.WriteAllBytes(destPath, bytes);
        }

        PruneEmptyDirectories(targetDir);
    }

    private static void PruneEmptyDirectories(string rootDir)
    {
        foreach (var dir in Directory.EnumerateDirectories(rootDir, "*", SearchOption.AllDirectories)
                     .OrderByDescending(d => d.Length))
        {
            if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any())
            {
                Directory.Delete(dir, recursive: false);
            }
        }
    }

    private static void AssertSnapshotEqual(
        Dictionary<string, byte[]> expected,
        Dictionary<string, byte[]> actual,
        string domainRelPath,
        bool isDeterminismCheck)
    {
        var kind = isDeterminismCheck ? "TableData nondeterminism detected" : "TableData drift detected";
        var guidance = isDeterminismCheck
            ? "Double-run Luban output must be byte-for-byte identical."
            : "Regenerate with: make tabledata-gen";

        var expectedKeys = expected.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();
        var actualKeys = actual.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray();

        var missing = expectedKeys.Except(actualKeys, StringComparer.Ordinal).ToArray();
        var extra = actualKeys.Except(expectedKeys, StringComparer.Ordinal).ToArray();

        if (missing.Length > 0 || extra.Length > 0)
        {
            var details = new List<string>();
            if (missing.Length > 0)
            {
                details.Add($"missing=[{string.Join(", ", missing.Take(5))}]");
            }

            if (extra.Length > 0)
            {
                details.Add($"extra=[{string.Join(", ", extra.Take(5))}]");
            }

            throw new InvalidOperationException($"{kind} in {domainRelPath} ({string.Join("; ", details)}). {guidance}");
        }

        foreach (var key in expectedKeys)
        {
            if (!expected[key].AsSpan().SequenceEqual(actual[key]))
            {
                var actualBytes = actual[key];
                var hasBom = actualBytes.Length >= 3 && actualBytes[0] == 0xEF && actualBytes[1] == 0xBB && actualBytes[2] == 0xBF;
                var hasCr = actualBytes.AsSpan().IndexOf((byte)'\r') >= 0;
                var note = hasBom || hasCr
                    ? $" (encoding/eol mismatch: bom={hasBom}, crlf={hasCr})"
                    : string.Empty;
                throw new InvalidOperationException(
                    $"{kind} in {domainRelPath}/{key}{note}. {guidance}");
            }
        }
    }

    private static string FormatLubanFailure(
        string repoRoot,
        string stagingRoot,
        LogPathRedactor redactor,
        string stdOut,
        string stdErr)
    {
        var combined = string.Join(
            '\n',
            new[] { stdErr, stdOut }.Where(s => !string.IsNullOrWhiteSpace(s)));

        var lines = combined
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var interesting = lines
            .Where(l => l.Contains("|ERROR|", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("|FATAL|", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("Exception", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("validation failure", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("does not exist", StringComparison.OrdinalIgnoreCase)
                     || l.Contains("not found", StringComparison.OrdinalIgnoreCase))
            .Take(8)
            .Select(l => SanitizeDiagnosticLine(repoRoot, stagingRoot, redactor, l))
            .ToArray();

        if (interesting.Length == 0)
        {
            interesting = lines
                .TakeLast(5)
                .Select(l => SanitizeDiagnosticLine(repoRoot, stagingRoot, redactor, l))
                .ToArray();
        }

        return interesting.Length == 0 ? "no diagnostic output from Luban." : string.Join(" | ", interesting);
    }

    private static string SanitizeDiagnosticLine(
        string repoRoot,
        string stagingRoot,
        LogPathRedactor redactor,
        string text)
    {
        var sanitized = ReplacePathRoot(text, stagingRoot, "<staging>");
        sanitized = ReplacePathRoot(sanitized, repoRoot, "<repo>");
        sanitized = ReplacePathRoot(sanitized, Path.GetTempPath(), "<temp>");
        return redactor.RedactText(sanitized);
    }

    private static string ReplacePathRoot(string text, string rootPath, string token)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return text;
        }

        var normalizedRoot = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(normalizedRoot))
        {
            return text;
        }

        var forwardRoot = normalizedRoot.Replace('\\', '/');
        var backRoot = normalizedRoot.Replace('/', '\\');
        return text
            .Replace(backRoot, token, StringComparison.OrdinalIgnoreCase)
            .Replace(forwardRoot, token, StringComparison.OrdinalIgnoreCase);
    }

    private static string CombineRepoPath(string repoRoot, string relativePosixPath) =>
        Path.GetFullPath(Path.Combine(repoRoot, relativePosixPath.Replace('/', Path.DirectorySeparatorChar)));

    private static string CreateTempStagingDir(string label)
    {
        var path = Path.Combine(Path.GetTempPath(), $"pal-tabledata-{label}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void DeleteTempDirectory(string path)
    {
        if (Directory.Exists(path))
        {
            Directory.Delete(path, recursive: true);
        }
    }
}
