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

internal sealed class WorldBoundaryHost : WorldUpdateHost
{
    public WorldBoundaryHost(SyntheticCampaignFixture fixture, ExplorationMovementMode mode, ulong? battleSeed = null)
        : this(GameSceneConfiguration.Create(fixture.RootUri, titleMenu: false, settingsPath: fixture.SettingsPath,
            battleSeed: battleSeed, movementMode: mode), expectedMode: mode) { }

    public WorldBoundaryHost(GameSceneConfiguration config, ILoggerFactory? loggerFactory = null,
        ExplorationMovementMode? expectedMode = null)
        : base(config, loggerFactory)
    {
        if (expectedMode is { } mode && Main.Dynamic?.MovementMode != mode)
        {
            Dispose();
            throw new InvalidOperationException($"Expected movement mode {mode}, got {Main.Dynamic?.MovementMode}.");
        }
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
            if (IsKeyHeld(Key.Right)) Release(Key.Right);
        }
    }

    // Current state is eligible. Negative cases name the success boundary that must not precede Main.Failure.
    public UpdateWait WaitFor(Func<bool> predicate, string reason, int timeoutMs = 10000, bool expectFailure = false)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        return new(this, _ => predicate(), reason, timeoutMs, expectFailure);
    }

    // Multiple direct handoffs in one scenario share the same absolute deadline, even without updates.
    public UpdateWait WaitUntil(Func<bool> predicate, string reason, ulong deadlineMs)
    {
        void CheckDeadline()
        {
            if (Time.GetTicksMsec() > deadlineMs) throw new TimeoutException($"Timed out waiting for: {reason}");
        }
        return new(this, _ => predicate(), reason, checkSession: CheckDeadline);
    }

    public UpdateWait AwaitUpdates(int count, int timeoutMs = 10000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        return ExactUpdates(count, timeoutMs: timeoutMs);
    }
}

/// <summary>Observe _Ready, including failure, without requiring the scene to have started.</summary>
internal sealed class StartupSceneHost : WorldUpdateHost
{
    public int DefaultTimeoutMs { get; } = 8000;

    public StartupSceneHost(Main main, bool useContainer = false) : base(main, useContainer: useContainer) { }
    public StartupSceneHost(GameSceneConfiguration config, int defaultTimeoutMs = 8000) : base(new Main(), config) =>
        DefaultTimeoutMs = defaultTimeoutMs;

    public IReadOnlyList<string> Failures => ReportedFailures;

    // Already settled state is eligible; an input response must cross a production update.
    public UpdateWait WaitFor(Func<bool> predicate, int? timeoutMs = null,
        [CallerArgumentExpression(nameof(predicate))] string reason = "")
    {
        int timeout = timeoutMs ?? DefaultTimeoutMs;
        ArgumentOutOfRangeException.ThrowIfNegative(timeout);
        return new(this, _ => predicate(), reason, timeout);
    }

    public UpdateWait Wait(Func<bool> predicate, int? timeoutMs = null,
        [CallerArgumentExpression(nameof(predicate))] string reason = "")
    {
        int timeout = timeoutMs ?? DefaultTimeoutMs;
        ArgumentOutOfRangeException.ThrowIfNegative(timeout);
        return new(this, updates => updates > 0 && predicate(), reason, timeout);
    }

    public UpdateWait NextUpdate() => ExactUpdates(1, timeoutMs: DefaultTimeoutMs);

    // The session owns the deadline and failure diagnostics, even on frames without a publication.
    public UpdateWait NextUpdate(Action checkSession) => ExactUpdates(1, checkSession: checkSession);
}

/// <summary>Single-consumer, main-thread driver for a live world scene.</summary>
internal abstract class WorldUpdateHost : IDisposable
{
    private readonly ISceneRunner runner;
    private readonly SceneTree tree;
    private readonly HashSet<Key> held = [];
    private UpdateWait? pending;
    private ulong lastUpdateMs;
    private bool evaluating;
    private bool disposed;

    public Main Main { get; }
    public int UpdateCount { get; private set; }
    public int EndingSignals { get; private set; }
    internal ISceneRunner Runner => runner;
    protected List<string> ReportedFailures { get; } = [];

    private enum Startup { RequireHealthy, InContainer, Observe }

    protected WorldUpdateHost(GameSceneConfiguration config, ILoggerFactory? loggerFactory = null, bool useContainer = false)
        : this(new Main(), config, loggerFactory, useContainer ? Startup.InContainer : Startup.RequireHealthy) { }

    protected WorldUpdateHost(Main main, GameSceneConfiguration? config = null, bool useContainer = false)
        : this(main, config, null, useContainer ? Startup.InContainer : Startup.Observe) { }

    private WorldUpdateHost(Main main, GameSceneConfiguration? config, ILoggerFactory? loggerFactory, Startup startup)
    {
        Main = main;
        Node root = Main;
        try
        {
            if (config is not null) Main.Configure(config, loggerFactory);
            if (startup != Startup.RequireHealthy)
            {
                Main.Failed += OnFailed;
                Main.EndingCompleted += OnEndingCompleted;
            }
            if (startup == Startup.InContainer)
            {
                root = new Node();
                root.AddChild(Main);
            }
            Main.UpdateCompleted += OnUpdated;
            runner = ISceneRunner.Load(root, autoFree: true);
            if (startup == Startup.RequireHealthy) AssertHealthy();
            tree = Main.GetTree();
            tree.ProcessFrame += OnProcessFrame;
        }
        catch
        {
            Main.UpdateCompleted -= OnUpdated;
            Main.Failed -= OnFailed;
            Main.EndingCompleted -= OnEndingCompleted;
            try { runner?.Dispose(); }
            finally
            {
                if (GodotObject.IsInstanceValid(root)) root.Free();
                if (GodotObject.IsInstanceValid(Main)) Main.Free();
            }
            throw;
        }
    }

    private void OnEndingCompleted() => EndingSignals++;
    private void OnFailed(string message) => ReportedFailures.Add(message);

    // Main raises this inside its production try/catch. Never run test code here.
    private void OnUpdated()
    {
        lastUpdateMs = InvariantTicks;
        UpdateCount++;
    }

    // Previous Main and display callbacks have returned; the next Main._Process has not run.
    // This signal also keeps checking failure and the deadline when Main stops publishing.
    private void OnProcessFrame() => pending?.Check(Time.GetTicksMsec());

    public void AssertHealthy()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (ReportedFailures.Count != 0) throw new InvalidOperationException($"Unexpected Main failure: {ReportedFailures[0]}");
        if (Main.Failure is { } message) throw new InvalidOperationException(message);
        if (!GodotObject.IsInstanceValid(Main) || !Main.IsInsideTree() || Main.IsQueuedForDeletion() || !Main.IsProcessing())
            throw new InvalidOperationException("World scene stopped processing.");
    }

    public void Press(Key key) => SendRaw(key, pressed: true);
    public void Release(Key key) => SendRaw(key, pressed: false);
    protected bool IsKeyHeld(Key key) => held.Contains(key);

    public void Tap(Key key)
    {
        Press(key);
        Release(key);
    }

    public void SendRaw(Key key, bool pressed, bool echo = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (evaluating) throw new InvalidOperationException("Wait predicates cannot drive input.");
        if (pressed && !echo) held.Add(key);
        SceneRunnerInput.Send(runner, key, pressed, echo);
        if (!pressed && !echo) held.Remove(key);
    }

    // Only the invariant clock can be scripted. The wait timeout always uses real elapsed time.
    internal ulong? InvariantClockOverrideMs { private get; set; }
    private ulong InvariantTicks => InvariantClockOverrideMs ?? Time.GetTicksMsec();

    // Check the initial state and every completed update, never a timer-only sample.
    public UpdateWait AssertFor(int durationMs, Action assertInvariant, int timeoutMs = 10000)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(durationMs);
        ArgumentOutOfRangeException.ThrowIfNegative(timeoutMs);
        ulong started = 0;
        int expected = 0;
        bool Observed(int updates)
        {
            if (updates != expected)
                throw new InvalidOperationException($"Missed production update {expected}; observed {updates}.");
            expected++;
            if (updates == 0) started = InvariantTicks;
            assertInvariant();
            // The gap before ProcessFrame does not count as time covered by this update.
            return updates > 0 && lastUpdateMs - started >= (ulong)durationMs;
        }
        return new(this, Observed, $"invariant across {durationMs} ms of production updates", timeoutMs);
    }

    // Main.Fail stops processing before another UpdateCompleted can be published.
    public UpdateWait WaitForFailure(int maxFrames) =>
        new(this, _ => false, "Main.Failure", expectFailure: true, maxFrames: maxFrames);

    protected UpdateWait ExactUpdates(int count, int? timeoutMs = null, int? maxFrames = null,
        Action? checkSession = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(count);
        bool Reached(int updates)
        {
            if (updates > count)
                throw new InvalidOperationException($"Missed production update {count}; observed {updates}.");
            return updates == count;
        }
        return new(this, Reached, $"{count} production updates", timeoutMs, maxFrames: maxFrames,
            checkSession: checkSession);
    }

    public virtual void Dispose()
    {
        if (disposed) return;
        if (evaluating) throw new InvalidOperationException("Wait predicates cannot dispose their host.");
        disposed = true;
        tree.ProcessFrame -= OnProcessFrame;
        Main.UpdateCompleted -= OnUpdated;
        Main.Failed -= OnFailed;
        Main.EndingCompleted -= OnEndingCompleted;
        try
        {
            foreach (Key key in held) SceneRunnerInput.Send(runner, key, pressed: false);
            held.Clear();
        }
        finally
        {
            try { pending?.Complete(new ObjectDisposedException(GetType().Name)); }
            finally { runner.Dispose(); }
        }
    }

    // Resume the direct awaiter at the frame boundary, not via a Task scheduler that may skip updates.
    internal sealed class UpdateWait(WorldUpdateHost host, Func<int, bool> condition, string reason,
        int? timeoutMs = null, bool expectFailure = false, int? maxFrames = null,
        Action? checkSession = null) : INotifyCompletion
    {
        private int initialUpdate;
        private ulong deadline;
        private int frames;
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
            deadline = timeoutMs is int ms ? now + (ulong)ms : ulong.MaxValue;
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
                    checkSession?.Invoke();
                    host.AssertHealthy();
                    if (!Matches())
                    {
                        // Check at await is frame zero. The last allowed frame can still match.
                        if (maxFrames is int limit && frames++ >= limit)
                            throw new TimeoutException($"Condition was not reached within {limit} frames (scene={host.Main.Dynamic?.World.SceneId}, updates={host.UpdateCount}).");
                        return;
                    }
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

        private bool Matches()
        {
            if (lastUpdate == host.UpdateCount) return false;
            lastUpdate = host.UpdateCount;
            host.evaluating = true;
            try { return condition(lastUpdate - initialUpdate); }
            finally { host.evaluating = false; }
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
