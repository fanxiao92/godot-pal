using System.Diagnostics;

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
        using var p = Process.Start(info)!;
        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(120));
        try
        {
            await p.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            p.Kill(true);
            await p.WaitForExitAsync();
            throw new TimeoutException($"{file} timed out (process tree killed)");
        }
        return new(p.ExitCode, await stdout + "\n" + await stderr);
    }
}
