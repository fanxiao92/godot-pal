using System.Diagnostics;

namespace Pal.Prepare.Tests;

internal static class PrepareProcessRunner
{
    internal sealed record Result(int ExitCode, string Text);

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
