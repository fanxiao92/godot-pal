using System.Diagnostics;
using System.Text;

namespace Pal.Build.Testing;

internal static class ProcessFixtureRunner
{
    public static int Run(string? mode, string? childPidFile, TextWriter? stdout = null, TextWriter? stderr = null)
    {
        var outWriter = stdout ?? TextWriter.Null;
        var errWriter = stderr ?? TextWriter.Null;

        switch (mode)
        {
            case "InheritedParent":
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
                if (!string.IsNullOrEmpty(childPidFile))
                {
                    start.ArgumentList.Add("--child-pid-file");
                    start.ArgumentList.Add(childPidFile);
                }

                using var child = Process.Start(start)
                    ?? throw new InvalidOperationException("Failed to start InheritedChild process fixture.");
                if (!string.IsNullOrEmpty(childPidFile))
                {
                    File.WriteAllText(childPidFile, child.Id.ToString(), new UTF8Encoding(false));
                }

                return 0;
            }

            case "InheritedChild":
            {
                outWriter.WriteLine("child stdout");
                outWriter.Flush();
                errWriter.WriteLine("child stderr");
                errWriter.Flush();
                Thread.Sleep(TimeSpan.FromSeconds(6));
                return 0;
            }

            case "Live":
            {
                outWriter.WriteLine("live stdout");
                outWriter.Flush();
                errWriter.WriteLine("live stderr");
                errWriter.Flush();
                Thread.Sleep(TimeSpan.FromSeconds(6));
                return 0;
            }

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
                errWriter.WriteLine($"Unknown process-fixture mode: '{mode}'. Expected: InheritedParent, InheritedChild, Live, Output.");
                return 2;
        }
    }
}
