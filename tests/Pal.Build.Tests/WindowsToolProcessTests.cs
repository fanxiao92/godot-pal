using System.IO.Pipes;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class WindowsToolProcessTests(WindowsToolFixture tool) : IClassFixture<WindowsToolFixture>
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task GetIsolatedUserEnvWithTemplatesAsync_DrainsBothStreamsAndPropagatesCancellation(bool cancel)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var fixture = new FakeRepoFixture(createMinimalRepo: false);
        var templates = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "template directory")).FullName;
        using var ready = tool.StartSession(out var lease);
        using var stop = new CancellationTokenSource();
        var original = Environment.GetEnvironmentVariable("ComSpec");
        try
        {
            Environment.SetEnvironmentVariable("ComSpec", tool.Executable);
            var link = PalUserIsolation.GetIsolatedUserEnvWithTemplatesAsync(fixture.RepoDir, null, templates, stop.Token);
            await ready.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(5));
            if (cancel)
            {
                stop.Cancel();
                var error = await Assert.ThrowsAnyAsync<OperationCanceledException>(() => link.WaitAsync(TimeSpan.FromSeconds(4)));
                Assert.Equal(stop.Token, error.CancellationToken);
                Assert.Empty(File.ReadAllBytes(lease));
            }
            else
            {
                await ready.WriteAsync("R"u8.ToArray());
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => link.WaitAsync(TimeSpan.FromSeconds(4)));
                Assert.Contains("exit 7", error.Message);
                Assert.Contains("stdout: " + templates, error.Message);
                Assert.Contains("stderr: " + new string('E', 262144), error.Message);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("ComSpec", original);
            stop.Cancel();
        }
    }
}

// A native apphost avoids a cmd wrapper for junctions and is executable at the fake SDK's exact adb.exe path.
public sealed class WindowsToolFixture : IAsyncLifetime
{
    private string Root { get; } = Path.Combine(Path.GetTempPath(), $"pal-tool-{Guid.NewGuid():N}");
    private string Bin => Path.Combine(Root, "bin");
    public string Executable => Path.Combine(Bin, "tool.exe");

    internal void InstallAdbProbe(string platformTools)
    {
        File.Copy(Executable, Path.Combine(platformTools, "adb.exe"));
        foreach (var file in new[] { "tool.dll", "tool.deps.json", "tool.runtimeconfig.json" })
        {
            File.Copy(Path.Combine(Bin, file), Path.Combine(platformTools, file));
        }
    }

    internal NamedPipeServerStream StartSession(out string lease)
    {
        var name = $"tool-{Guid.NewGuid():N}";
        lease = Path.Combine(Root, name);
        File.WriteAllLines(Path.Combine(Bin, "session"), [name, lease]);
        return new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
    }

    public async Task InitializeAsync()
    {
        if (!OperatingSystem.IsWindows()) return;
        var project = Path.Combine(Root, "tool.csproj");
        FakeRepoFixture.WriteFile(project, """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <OutputType>Exe</OutputType>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <UseAppHost>true</UseAppHost>
              </PropertyGroup>
            </Project>
            """);
        FakeRepoFixture.WriteFile(Path.Combine(Root, "Program.cs"), """
            using System.IO.Pipes;
            if (Path.GetFileName(Environment.ProcessPath) == "adb.exe")
            {
                File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "adb.calls"), "invoked\n");
                return 0;
            }
            var config = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "session"));
            using var lease = new FileStream(config[1], FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                if (args is ["/d", "/c", "mklink", "/J", _, var target])
                {
                    // Do not signal readiness until stderr exceeds the pipe buffer while stdout is open.
                    Console.Error.Write("stderr: " + new string('E', 262144));
                    Console.Error.Flush();
                    Console.Write("stdout: " + target);
                    Console.Out.Flush();
                }
                else return 2;
                using var pipe = new NamedPipeClientStream(".", config[0], PipeDirection.InOut, PipeOptions.Asynchronous);
                using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await pipe.ConnectAsync(2000, stop.Token);
                var signal = new byte[1];
                return await pipe.ReadAsync(signal, stop.Token) == 1 && signal[0] == 'R' ? 7 : 3;
            }
            catch (Exception error) when (error is IOException or OperationCanceledException or TimeoutException) { return 3; }
            finally { lease.WriteByte(1); }
            """);
        var result = await PalCliProcessRunner.RunProcessAsync(PalCliProcessRunner.GetRealDotnetPath(),
            ["build", project, "-o", Bin, "--nologo", "-v", "quiet", "--disable-build-servers"], Root);
        Assert.True(result.ExitCode == 0, result.StdOut + result.StdErr);
    }

    public Task DisposeAsync()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
        return Task.CompletedTask;
    }
}
