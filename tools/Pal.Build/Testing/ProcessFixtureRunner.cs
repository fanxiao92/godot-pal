using System.Diagnostics;
using System.IO.Pipes;
using System.Text;

namespace Pal.Build.Testing;

internal static class ProcessFixtureRunner
{
    public static async Task<int> RunAsync(string? mode, string? childPidFile, TextReader stdin, TextWriter? stdout, TextWriter? stderr,
        CancellationToken cancellationToken)
    {
        var outWriter = stdout ?? TextWriter.Null;
        var errWriter = stderr ?? TextWriter.Null;

        switch (mode)
        {
            case "InheritedParent":
            case "LiveParent":
            {
                outWriter.WriteLine("parent stdout");
                outWriter.Flush();
                errWriter.WriteLine("parent stderr");
                errWriter.Flush();

                var host = Environment.ProcessPath ?? "dotnet";
                var entryAssembly = typeof(ProcessFixtureRunner).Assembly.Location;
                var start = new ProcessStartInfo(host)
                {
                    UseShellExecute = false,
                };
                if (host.EndsWith("dotnet", StringComparison.OrdinalIgnoreCase) ||
                    host.EndsWith("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                {
                    start.ArgumentList.Add(entryAssembly);
                }

                start.ArgumentList.Add("process-fixture");
                start.ArgumentList.Add("--mode");
                start.ArgumentList.Add("InheritedChild");
                if (mode == "LiveParent")
                {
                    start.Environment["PAL_PROCESS_FIXTURE_PIPE"] = Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_WRITER_PIPE");
                    start.Environment["PAL_PROCESS_FIXTURE_LEASE"] = Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_WRITER_LEASE");
                }
                if (!string.IsNullOrEmpty(childPidFile))
                {
                    start.ArgumentList.Add("--child-pid-file");
                    start.ArgumentList.Add(childPidFile);
                }

                using var child = Process.Start(start)
                    ?? throw new InvalidOperationException("Failed to start InheritedChild process fixture.");
                if (mode == "LiveParent")
                    return await HoldAsync(mode, outWriter, errWriter, cancellationToken);

                if (!string.IsNullOrEmpty(childPidFile))
                {
                    File.WriteAllText(childPidFile, child.Id.ToString(), new UTF8Encoding(false));
                }

                return 0;
            }

            case "InheritedChild":
            case "Silent":
            case "Live":
            case "PolicyBlank":
            case "PolicyStop":
            case "PolicyNull":
            case "PolicyAction":
                return await HoldAsync(mode, outWriter, errWriter, cancellationToken, stdin);

            case "Output":
            {
                outWriter.WriteLine("正常 stdout 中文");
                errWriter.WriteLine("正常 stderr 中文");
                var outBlock = new string('O', 65536);
                var errBlock = new string('E', 65536);
                for (var block = 0; block < 4; block++)
                {
                    outWriter.Write(outBlock);
                    errWriter.Write(errBlock);
                }

                outWriter.Flush();
                errWriter.Flush();
                return 7;
            }

            default:
                errWriter.WriteLine($"Unknown process-fixture mode: '{mode}'. Expected: InheritedParent, InheritedChild, Live, Silent, Output.");
                return 2;
        }
    }

    private static async Task<int> HoldAsync(string mode, TextWriter stdout, TextWriter stderr, CancellationToken token, TextReader? stdin = null)
    {
        var name = Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_PIPE");
        using var pipe = string.IsNullOrEmpty(name) ? null : new NamedPipeClientStream(".", name,
            PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(token);
        stop.CancelAfter(TimeSpan.FromSeconds(20)); // Independent backstop, never a successful release.
        var signal = new byte[1];
        try
        {
            if (pipe is not null)
            {
                await pipe.ConnectAsync(2000, stop.Token);
                await pipe.ReadExactlyAsync(signal, stop.Token);
                bool expectEof = signal[0] == 'E' && mode is "PolicyStop" or "PolicyNull" or "PolicyBlank";
                if (!expectEof && signal[0] != 'G' && signal[0] != 'A') return 3;
            }

            var leasePath = Environment.GetEnvironmentVariable("PAL_PROCESS_FIXTURE_LEASE");
            using var lease = string.IsNullOrEmpty(leasePath) ? null :
                new FileStream(leasePath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            try
            {
                if (mode == "Silent")
                {
                    // Fill stderr before withholding READY. The marker proves the parent drained it concurrently.
                    stderr.Write(new string('E', 262144));
                    stderr.Flush();
                    lease?.WriteByte(0);
                    lease?.Flush();
                }
                else if (mode.StartsWith("Policy", StringComparison.Ordinal))
                {
                    // Stay alive after a terminal reply with another action buffered on the same pipe.
                    stdout.WriteLine(mode switch
                    {
                        "PolicyBlank" => "  ",
                        "PolicyStop" => "{\"kind\":\"stop\"}",
                        "PolicyNull" => "null",
                        _ => "{\"kind\":\"wait\"}"
                    });
                    stdout.WriteLine("{\"kind\":\"key_tap\"}");
                    stdout.Flush();
                }
                else
                {
                    var prefix = mode == "InheritedChild" ? "child" : "live";
                    stdout.WriteLine($"{prefix} stdout");
                    stdout.Flush();
                    stderr.WriteLine($"{prefix} stderr");
                    stderr.Flush();
                }

                if (pipe is null) return 0; // Standalone invocation without a controller.
                if (signal[0] == 'E')
                {
                    // Console input may block synchronously. Keep the independent backstop on the controller.
                    var eof = Task.Run(() => stdin!.ReadLine() is not null && stdin.ReadLine() is null);
                    if (!await eof.WaitAsync(stop.Token)) return 3;
                    await pipe.WriteAsync("E"u8.ToArray(), stop.Token);
                    return 0;
                }
                // An acknowledged GO proves both lease acquisition and completed writes before interruption.
                if (signal[0] == 'A') await pipe.WriteAsync("A"u8.ToArray(), stop.Token);
                await pipe.ReadExactlyAsync(signal, stop.Token);
                if (signal[0] != 'R') return 3;
                await pipe.WriteAsync("D"u8.ToArray(), stop.Token);
                return 0;
            }
            finally
            {
                // Only forced interruption skips this marker. EOF and the backstop cannot mimic a kill.
                lease?.WriteByte(1);
            }
        }
        catch (Exception error) when (error is IOException or TimeoutException or OperationCanceledException)
        {
            return 3;
        }
    }
}
