using System.Diagnostics;
using System.Text;

namespace Pal.Cli.Testing;

internal static class ProcessFixtureRunner
{
    public static int Run(string? mode, string? childPidFile)
    {
        Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

        switch (mode)
        {
            case "InheritedParent":
            {
                Console.Out.WriteLine("parent stdout");
                Console.Out.Flush();
                Console.Error.WriteLine("parent stderr");
                Console.Error.Flush();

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
                Console.Out.WriteLine("child stdout");
                Console.Out.Flush();
                Console.Error.WriteLine("child stderr");
                Console.Error.Flush();
                Thread.Sleep(TimeSpan.FromSeconds(6));
                return 0;
            }

            case "Live":
            {
                Console.Out.WriteLine("live stdout");
                Console.Out.Flush();
                Console.Error.WriteLine("live stderr");
                Console.Error.Flush();
                Thread.Sleep(TimeSpan.FromSeconds(6));
                return 0;
            }

            case "Output":
            {
                Console.Out.WriteLine("正常 stdout 中文");
                Console.Error.WriteLine("正常 stderr 中文");
                var outBlock = new string('O', 65536);
                var errBlock = new string('E', 65536);
                for (var block = 0; block < 4; block++)
                {
                    Console.Out.Write(outBlock);
                    Console.Error.Write(errBlock);
                }

                Console.Out.Flush();
                Console.Error.Flush();
                return 7;
            }

            default:
                Console.Error.WriteLine($"Unknown process-fixture mode: '{mode}'. Expected: InheritedParent, InheritedChild, Live, Output.");
                return 2;
        }
    }
}
