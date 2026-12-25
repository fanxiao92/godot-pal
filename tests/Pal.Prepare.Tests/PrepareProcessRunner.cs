using System.Diagnostics;
using Pal.Tests.Fixtures;

namespace Pal.Prepare.Tests;

internal static class PrepareProcessRunner
{
    internal sealed record Result(int ExitCode, string Text);

    internal static string PalCliDllPath
    {
        get
        {
            string path = Path.Combine(AppContext.BaseDirectory, "pal-cli", "Pal.Build.dll");
            if (!File.Exists(path))
                throw new FileNotFoundException($"Compiled Pal.Build.dll not found at '{path}'.", path);
            return path;
        }
    }

    internal static Task<Result> RunPalCli(params string[] args) =>
        RunPalCliWithEnv(environment: null, args);

    internal static Task<Result> RunPalCliWithEnv(
        IReadOnlyDictionary<string, string>? environment,
        params string[] args)
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } host && File.Exists(host)
            ? host
            : (OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        // Pal.Build's default summary path is shared by all calls to the same command within a second.
        if (!args.Any(arg => arg == "--out" || arg.StartsWith("--out=", StringComparison.Ordinal)))
        {
            string? artifacts = Environment.GetEnvironmentVariable("PAL_ARTIFACTS_DIR");
            string summaryDir = Path.Combine(string.IsNullOrWhiteSpace(artifacts) ? ".artifacts" : artifacts,
                "prepare-cli", Guid.NewGuid().ToString("N"));
            args = ["--out", summaryDir, .. args];
        }
        return RunWithEnv(dotnet, environment, [PalCliDllPath, .. args]);
    }

    private static readonly object PruneLock = new();

    internal static void PruneEmptyPrepareParents(string gameProjectRoot)
    {
        lock (PruneLock)
        {
            string assetsDir = Path.Combine(gameProjectRoot, "Assets");
            string prepareTestsDir = Path.Combine(assetsDir, "PrepareTests");
            TryDeleteEmptyDirectory(prepareTestsDir);
            TryDeleteEmptyDirectory(assetsDir);
        }
    }

    private static void TryDeleteEmptyDirectory(string dir)
    {
        if (!Directory.Exists(dir))
            return;
        try
        {
            if (!Directory.EnumerateFileSystemEntries(dir).Any())
                Directory.Delete(dir, recursive: false);
        }
        catch (IOException)
        {
            // Another concurrent test still owns a sibling directory inside PrepareTests.
        }
    }

    internal static Task<Result> Run(string file, params string[] args) =>
        RunWithEnv(file, environment: null, args);

    internal static async Task<Result> RunWithEnv(
        string file,
        IReadOnlyDictionary<string, string>? environment,
        params string[] args)
    {
        var info = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
        };
        if (environment is not null)
        {
            foreach ((string key, string value) in environment)
                info.Environment[key] = value;
        }
        foreach (string arg in args) info.ArgumentList.Add(arg);
        var result = await ProcessOutputCapture.RunAsync(info, TimeSpan.FromSeconds(120), killTreeOnTimeout: true);
        return new(result.ExitCode, result.Stdout + "\n" + result.Stderr);
    }
}
