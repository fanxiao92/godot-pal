using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Godot;

namespace Pal.Game.Tests;

// One submission owns all its layers, including the interval before Load/Submit returns.
internal sealed class CanvasDraw : IDisposable
{
    private const int MaxWaitMs = 5000;
    private readonly long started = Stopwatch.GetTimestamp();
    private readonly TimeSpan timeout;
    private readonly SceneTree tree = (SceneTree)Engine.GetMainLoop();
    private readonly Layer[] layers;
    private readonly TaskCompletionSource handoff = new();
    private bool watchingFrames;
    private bool disposed;

    internal static CanvasDraw Observe(params CanvasItem[] items) => new(MaxWaitMs, items);

    internal CanvasDraw(int timeoutMs, params CanvasItem[] items)
    {
        if (timeoutMs is <= 0 or > MaxWaitMs) throw new ArgumentOutOfRangeException(nameof(timeoutMs));
        timeout = TimeSpan.FromMilliseconds(timeoutMs);
        layers = items.Select(item => new Layer(item)).ToArray();
        try
        {
            foreach (var layer in layers) layer.Attach();
            tree.ProcessFrame += OnProcessFrame;
            watchingFrames = true;
        }
        catch { Dispose(); throw; }
    }

    // Inspect this connection, not the number of unrelated listeners on the shared tree.
    internal bool IsFrameConnected => tree.IsConnected(SceneTree.SignalName.ProcessFrame, Callable.From(OnProcessFrame));

    // Draw precedes scripted _Draw. Neither Draw nor TreeExiting may resume the test.
    private void OnProcessFrame()
    {
        if (layers.Any(layer => layer.Stopped))
            handoff.TrySetException(new InvalidOperationException("Canvas item exited before draw handoff."));
        else if (layers.All(layer => layer.Drawn))
            handoff.TrySetResult();
    }

    internal async Task WaitAsync()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        try
        {
            var remaining = timeout - Stopwatch.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) throw new TimeoutException("Canvas draw deadline expired before wait.");
            // Keep the engine context for cleanup. The timer never calls a Godot API.
            await handoff.Task.WaitAsync(remaining);
            if (Stopwatch.GetElapsedTime(started) >= timeout) throw new TimeoutException("Late canvas draw handoff.");
        }
        finally { Dispose(); }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (watchingFrames && GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= OnProcessFrame;
        foreach (var layer in layers) layer.Detach();
        handoff.TrySetCanceled();
    }

    private sealed class Layer(CanvasItem item)
    {
        private bool watchingDraw, watchingExit, exited;
        public bool Drawn { get; private set; }
        public bool Stopped => exited || !GodotObject.IsInstanceValid(item) || !item.IsInsideTree() || item.IsQueuedForDeletion();
        private void OnDraw() => Drawn = true;
        private void OnExit() => exited = true;

        public void Attach()
        {
            item.Draw += OnDraw;
            watchingDraw = true;
            item.TreeExiting += OnExit;
            watchingExit = true;
        }

        public void Detach()
        {
            if (!GodotObject.IsInstanceValid(item)) return;
            if (watchingDraw) item.Draw -= OnDraw;
            if (watchingExit) item.TreeExiting -= OnExit;
        }
    }
}
