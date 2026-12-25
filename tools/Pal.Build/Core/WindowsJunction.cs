namespace Pal.Build.Core;

internal static class WindowsJunction
{
    private static readonly TimeSpan ExecutionAndDrainTimeout = TimeSpan.FromSeconds(30);

    public static Task<CapturedProcessResult> RunMkLinkAsync(
        string linkPath, string targetPath, CancellationToken cancellationToken)
        => ProcessRunner.RunCaptureAsync(
            Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
            ["/d", "/c", "mklink", "/J", linkPath, targetPath],
            Environment.CurrentDirectory,
            cancellationToken,
            timeout: ExecutionAndDrainTimeout,
            createNoWindow: true);
}
