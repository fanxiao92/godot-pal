using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Pal.Build.Tests.Fixtures;

/// <summary>
/// Spawns a real child OS process that holds an exclusive FileStream (FileShare.None)
/// on a lock file and optionally writes a matching .owner.json sidecar until disposed.
/// </summary>
public sealed class CrossProcessLockHolder : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly Process _process;
    private readonly string _lockPath;
    private readonly bool _wroteSidecar;
    private bool _disposed;

    private CrossProcessLockHolder(Process process, string lockPath, string? token, bool wroteSidecar)
    {
        _process = process;
        _lockPath = lockPath;
        Token = token;
        _wroteSidecar = wroteSidecar;
    }

    public int Pid => _process.Id;

    public string LockPath => _lockPath;

    public string? Token { get; }

    public static CrossProcessLockHolder Start(
        string lockPath,
        string? ownerLabel = null,
        int? slot = null,
        string? worktree = null,
        string? worktreeKey = null,
        bool writeSidecar = true)
    {
        var dir = Path.GetDirectoryName(lockPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var token = writeSidecar ? Guid.NewGuid().ToString("N") : null;
        var sidecarJson = writeSidecar
            ? BuildSidecarTemplate(ownerLabel ?? "external-holder", slot, worktree, worktreeKey, token!)
            : string.Empty;

        var script = BuildPwshHolderScript(lockPath, writeSidecar, sidecarJson);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));

        var psi = new ProcessStartInfo
        {
            FileName = ResolvePowerShellExecutable(),
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        psi.ArgumentList.Add("-NoProfile");
        psi.ArgumentList.Add("-NonInteractive");
        psi.ArgumentList.Add("-EncodedCommand");
        psi.ArgumentList.Add(encoded);

        var process = new Process { StartInfo = psi };
        if (!process.Start())
        {
            throw new InvalidOperationException("Failed to start CrossProcessLockHolder child process.");
        }

        var readyTask = process.StandardOutput.ReadLineAsync();
        if (!readyTask.Wait(TimeSpan.FromSeconds(15)) || !string.Equals(readyTask.Result?.Trim(), "READY", StringComparison.Ordinal))
        {
            var err = process.StandardError.ReadToEnd();
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
            {
                // Best effort cleanup.
            }

            throw new InvalidOperationException($"CrossProcessLockHolder failed to acquire '{lockPath}'. StdOut='{readyTask.Result}', StdErr='{err}'");
        }

        return new CrossProcessLockHolder(process, lockPath, token, writeSidecar);
    }

    private static string BuildSidecarTemplate(string owner, int? slot, string? worktree, string? worktreeKey, string token)
    {
        var dict = new Dictionary<string, object?>
        {
            ["pid"] = 0, // replaced with $PID inside child process
            ["owner"] = owner,
        };
        if (slot.HasValue)
        {
            dict["slot"] = slot.Value;
        }
        if (!string.IsNullOrWhiteSpace(worktree))
        {
            dict["worktree"] = worktree;
        }
        if (!string.IsNullOrWhiteSpace(worktreeKey))
        {
            dict["worktreeKey"] = worktreeKey;
        }

        dict["acquiredAtUtc"] = DateTime.UtcNow.ToString("O");
        dict["token"] = token;
        return JsonSerializer.Serialize(dict);
    }

    private static string BuildPwshHolderScript(string lockPath, bool writeSidecar, string sidecarJson)
    {
        var escapedLock = lockPath.Replace("'", "''");
        var escapedJson = sidecarJson.Replace("'", "''");
        var sb = new StringBuilder();
        sb.AppendLine("$ErrorActionPreference = 'Stop'");
        sb.AppendLine($"$lockPath = '{escapedLock}'");
        sb.AppendLine("$stream = [IO.FileStream]::new($lockPath, [IO.FileMode]::OpenOrCreate, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)");
        sb.AppendLine("try {");
        if (writeSidecar)
        {
            sb.AppendLine($"  $json = '{escapedJson}'.Replace('\"pid\":0', '\"pid\":' + $PID)");
            sb.AppendLine("  [IO.File]::WriteAllText($lockPath + '.owner.json', $json + \"`n\", [Text.UTF8Encoding]::new($false))");
        }
        sb.AppendLine("  [Console]::Out.WriteLine('READY')");
        sb.AppendLine("  [Console]::Out.Flush()");
        sb.AppendLine("  [void][Console]::In.ReadLine()");
        sb.AppendLine("} finally {");
        if (writeSidecar)
        {
            sb.AppendLine("  try { if (Test-Path -LiteralPath ($lockPath + '.owner.json')) { Remove-Item -LiteralPath ($lockPath + '.owner.json') -Force -ErrorAction SilentlyContinue } } catch {}");
        }
        sb.AppendLine("  try { $stream.Dispose() } catch {}");
        sb.AppendLine("}");
        return sb.ToString();
    }

    private static string ResolvePowerShellExecutable()
    {
        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        var candidates = OperatingSystem.IsWindows()
            ? new[] { "pwsh.exe", "powershell.exe" }
            : new[] { "pwsh" };

        foreach (var rawDir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var dir = rawDir.Trim().Trim('"');
            foreach (var name in candidates)
            {
                var full = Path.Combine(dir, name);
                if (File.Exists(full))
                {
                    return full;
                }
            }
        }

        return OperatingSystem.IsWindows() ? "pwsh.exe" : "pwsh";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            if (!_process.HasExited)
            {
                _process.StandardInput.WriteLine("EXIT");
                _process.StandardInput.Flush();
                _process.StandardInput.Close();
                if (!_process.WaitForExit(5000))
                {
                    _process.Kill(entireProcessTree: true);
                    _process.WaitForExit(2000);
                }
            }
        }
        catch
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
            {
                // Best effort.
            }
        }
        finally
        {
            _process.Dispose();
            if (_wroteSidecar)
            {
                var sidecar = _lockPath + ".owner.json";
                try
                {
                    if (File.Exists(sidecar))
                    {
                        File.Delete(sidecar);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Best effort.
                }
            }
        }
    }
}
