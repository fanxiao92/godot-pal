using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// Out-of-process NDJSON policy bridge implementing IPlaytestPolicy (ADR-0013 / M12-4 #378).
/// Communicates with a local external AI agent process via stdin/stdout JSON lines (1 Observation -> 1 Action),
/// keeping the test binary completely free of cloud LLM SDKs and API credentials.
/// </summary>
public sealed class ExternalPolicyBridge : IPlaytestPolicy, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly string executable;
    private readonly IReadOnlyList<string> arguments;
    private readonly int stepTimeoutMs;
    private Process? process;
    private bool disposed;

    public ExternalPolicyBridge(
        string name,
        string executable,
        IReadOnlyList<string>? arguments = null,
        int stepTimeoutMs = 15000)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(executable);
        Name = name;
        this.executable = executable;
        this.arguments = arguments ?? Array.Empty<string>();
        this.stepTimeoutMs = Math.Max(500, stepTimeoutMs);
    }

    public string Name { get; }

    private Process EnsureProcessStarted()
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(ExternalPolicyBridge));
        if (process is not null && !process.HasExited)
            return process;

        var psi = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
            CreateNoWindow = true
        };
        foreach (string arg in arguments)
            psi.ArgumentList.Add(arg);

        var started = Process.Start(psi)
            ?? throw new InvalidOperationException($"Failed to start external policy process '{executable}'.");
        process = started;
        return started;
    }

    public async Task<PlaytestAction?> DecideNextAsync(PlaytestObservation observation, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(observation);
        var proc = EnsureProcessStarted();

        string obsLine = JsonSerializer.Serialize(observation, JsonOptions);
        await proc.StandardInput.WriteLineAsync(obsLine.AsMemory(), ct);
        await proc.StandardInput.FlushAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(stepTimeoutMs);

        string? responseLine;
        try
        {
            responseLine = await proc.StandardOutput.ReadLineAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new TimeoutException($"ExternalPolicyBridge '{Name}' timed out after {stepTimeoutMs}ms waiting for an action JSON line.");
        }

        if (responseLine is null)
            return null;

        string trimmed = responseLine.Trim();
        if (trimmed.Length == 0)
            return null;

        PlaytestAction? action;
        try
        {
            action = JsonSerializer.Deserialize<PlaytestAction>(trimmed, JsonOptions);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"ExternalPolicyBridge '{Name}' returned malformed action JSON: {ex.Message}", ex);
        }

        if (action is null || string.Equals(action.Kind, "stop", StringComparison.OrdinalIgnoreCase))
            return null;

        return action;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    try { process.StandardInput.Close(); } catch (Exception ex) when (ex is IOException or InvalidOperationException or ObjectDisposedException) { }
                    if (!process.WaitForExit(1000))
                        process.Kill(entireProcessTree: true);
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception or ObjectDisposedException) { }
            finally
            {
                process.Dispose();
                process = null;
            }
        }
    }
}
