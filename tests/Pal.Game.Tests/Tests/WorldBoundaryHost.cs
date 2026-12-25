using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Microsoft.Extensions.Logging;
using Pal.Core.Exploration;
using Pal.Game.Tests.Synthetic;

namespace Pal.Game.Tests;

/// <summary>Single-consumer, main-thread driver for a live world scene.</summary>
internal sealed class WorldBoundaryHost : IDisposable
{
    private readonly ISceneRunner runner;
    internal ISceneRunner Runner => runner;
    private readonly SceneTree tree;
    private readonly HashSet<Key> held = [];
    private UpdateWait? pending;
    private bool evaluating;
    private bool disposed;

    public Main Main { get; } = new();
    public int UpdateCount { get; private set; }

    public WorldBoundaryHost(SyntheticCampaignFixture fixture, ExplorationMovementMode mode, ulong? battleSeed = null)
        : this(GameSceneConfiguration.Create(fixture.RootUri, titleMenu: false, settingsPath: fixture.SettingsPath,
            battleSeed: battleSeed, movementMode: mode), expectedMode: mode) { }

    public WorldBoundaryHost(GameSceneConfiguration config, ILoggerFactory? loggerFactory = null,
        ExplorationMovementMode? expectedMode = null)
    {
        try
        {
            Main.Configure(config, loggerFactory);
            Main.UpdateCompleted += OnUpdated;
            runner = ISceneRunner.Load(Main, autoFree: true);
            AssertHealthy();
            if (expectedMode is { } mode && Main.Dynamic?.MovementMode != mode)
                throw new InvalidOperationException($"Expected movement mode {mode}, got {Main.Dynamic?.MovementMode}.");
            tree = Main.GetTree();
            tree.ProcessFrame += OnProcessFrame;
        }
        catch
        {
            Main.UpdateCompleted -= OnUpdated;
            runner?.Dispose();
            if (GodotObject.IsInstanceValid(Main)) Main.Free();
            throw;
        }
    }

    // Main raises this inside its production try/catch. Never run test code here.
    private void OnUpdated() => UpdateCount++;

    // Previous Main and display callbacks have returned; the next Main._Process has not run.
    // This signal also keeps checking failure and the deadline when Main stops publishing.
    private void OnProcessFrame() => pending?.Check(Time.GetTicksMsec());

    public void AssertHealthy()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Main.Failure is { } message) throw new InvalidOperationException(message);
        if (!GodotObject.IsInstanceValid(Main) || !Main.IsInsideTree() || Main.IsQueuedForDeletion() || !Main.IsProcessing())
            throw new InvalidOperationException("World scene stopped processing.");
    }

    public void Press(Key key) => SendRaw(key, pressed: true);
    public void Release(Key key) => SendRaw(key, pressed: false);

    public void Tap(Key key)
    {
        Press(key);
        Release(key);
    }

    // WaitFor may span several updates. Release on the first movement, not on the next poll.
    public async Task<(bool Stepping, int X, int Y)> FirstRightStep(bool tap, Action? onFirst = null)
    {
        var session = Main.Dynamic!;
        var world = session.World;
        var start = (world.Leader.X, world.Leader.Y);
        (bool Stepping, int X, int Y)? first = null;
        void Observe()
        {
            if (first.HasValue || (!tap && !session.IsStepping && (world.Leader.X, world.Leader.Y) == start)) return;
            first = (session.IsStepping, world.Leader.X, world.Leader.Y);
            if (!tap) Release(Key.Right);
            onFirst?.Invoke();
        }
        Main.UpdateCompleted += Observe;
        try
        {
            if (tap) Tap(Key.Right);
            else Press(Key.Right);
            await WaitFor(() => first.HasValue, "first Right input update or movement");
            return first!.Value;
        }
        finally
        {
            Main.UpdateCompleted -= Observe;
            if (held.Contains(Key.Right)) Release(Key.Right);
        }
    }

    public void SendRaw(Key key, bool pressed, bool echo = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (evaluating) throw new InvalidOperationException("Wait predicates cannot drive input.");
        if (pressed && !echo) held.Add(key);
        SceneRunnerInput.Send(runner, key, pressed, echo);
        if (!pressed && !echo) held.Remove(key);
    }

    // Current state is eligible. Negative cases name the success boundary that must not precede Main.Failure.
    public UpdateWait WaitFor(Func<bool> predicate, string reason, int timeoutMs = 10000, bool expectFailure = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        return new(this, _ => predicate(), reason, timeoutMs, expectFailure);
    }

    public UpdateWait AwaitUpdates(int count, int timeoutMs = 10000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        bool Reached(int updates)
        {
            if (updates > count)
                throw new InvalidOperationException($"Missed production update {count}; observed {updates}.");
            return updates == count;
        }
        return new(this, Reached, $"{count} production updates", timeoutMs);
    }

    public void Dispose()
    {
        if (disposed) return;
        if (evaluating) throw new InvalidOperationException("Wait predicates cannot dispose their host.");
        disposed = true;
        tree.ProcessFrame -= OnProcessFrame;
        Main.UpdateCompleted -= OnUpdated;
        try
        {
            foreach (Key key in held) SceneRunnerInput.Send(runner, key, pressed: false);
            held.Clear();
        }
        finally
        {
            try { pending?.Complete(new ObjectDisposedException(nameof(WorldBoundaryHost))); }
            finally { runner.Dispose(); }
        }
    }

    // Resume the direct awaiter at the frame boundary, not via a Task scheduler that may skip updates.
    internal sealed class UpdateWait(WorldBoundaryHost host, Func<int, bool> condition, string reason,
        int timeoutMs, bool expectFailure = false) : INotifyCompletion
    {
        private int initialUpdate;
        private ulong deadline;
        private int lastUpdate = -1;
        private Action? continuation;
        private ExceptionDispatchInfo? error;
        public bool IsCompleted { get; private set; }

        public UpdateWait GetAwaiter()
        {
            ObjectDisposedException.ThrowIf(host.disposed, host);
            if (host.pending is not null || IsCompleted)
                throw new InvalidOperationException("Only one world update wait may be active and awaited once.");
            initialUpdate = host.UpdateCount;
            ulong now = Time.GetTicksMsec();
            deadline = now + (ulong)timeoutMs;
            host.pending = this;
            Check(now);
            return this;
        }

        public void OnCompleted(Action resume)
        {
            if (host.pending != this || continuation is not null)
                throw new InvalidOperationException("World update wait requires a single continuation.");
            continuation = resume;
        }

        public void GetResult()
        {
            if (!IsCompleted) throw new InvalidOperationException("World update wait has not completed.");
            error?.Throw();
        }

        internal void Check(ulong now)
        {
            try
            {
                if (now > deadline)
                    throw new TimeoutException($"Timed out waiting for: {reason}");
                if (!expectFailure || host.Main.Failure is null)
                {
                    host.AssertHealthy();
                    if (lastUpdate == host.UpdateCount) return;
                    lastUpdate = host.UpdateCount;
                    host.evaluating = true;
                    try { if (!condition(lastUpdate - initialUpdate)) return; }
                    finally { host.evaluating = false; }
                    if (expectFailure) throw new InvalidOperationException($"Expected Main.Failure before: {reason}");
                }
            }
            catch (Exception exception)
            {
                Complete(exception);
                return;
            }
            Complete(null);
        }

        internal void Complete(Exception? exception)
        {
            host.pending = null;
            if (exception is not null) error = ExceptionDispatchInfo.Capture(exception);
            IsCompleted = true;
            var resume = continuation;
            continuation = null;
            resume?.Invoke();
        }
    }
}
