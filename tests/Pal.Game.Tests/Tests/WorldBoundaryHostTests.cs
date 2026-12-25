using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Tests.E2E;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldBoundaryHostTests
{
    [TestCase(Timeout = 20000)]
    public async Task StartupSceneHost_distinguishes_current_state_first_update_and_no_update()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new StartupSceneHost(fixture.CreateConfiguration());
        await host.WaitFor(() => host.Main.ActiveScene is not null);
        AssertThat(host.UpdateCount).IsEqual(0);
        var samples = new List<int>();
        await host.Wait(() =>
        {
            samples.Add(host.UpdateCount);
            return true;
        });
        AssertThat(samples.ToArray()).ContainsExactly(1);
        await host.WaitFor(() => host.UpdateCount == 1);
        await host.NextUpdate();
        AssertThat(host.UpdateCount).IsEqual(2);

        host.Main.ProcessMode = Node.ProcessModeEnum.Disabled;
        bool timedOut = false;
        try { await host.Wait(() => throw new Exception("No update to sample"), timeoutMs: 0); }
        catch (TimeoutException) { timedOut = true; }
        AssertThat(timedOut).IsTrue();
        AssertThat(host.UpdateCount).IsEqual(2);
        AssertThat(host.Failures.Count).IsEqual(0);
    }

    private static void AssertSessionSubscriptions(StartupSceneHost host, bool attached)
    {
        foreach (string name in new[] { nameof(Main.Failed), nameof(Main.UpdateCompleted), nameof(Main.EndingCompleted) })
        {
            var field = typeof(Main).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!;
            var handlers = (Delegate?)field.GetValue(host.Main);
            int count = 0;
            if (handlers is not null)
                foreach (var handler in handlers.GetInvocationList())
                    if (ReferenceEquals(handler.Target, host)) count++;
            AssertThat(count).IsEqual(attached ? 1 : 0);
        }
    }

    [TestCase(Timeout = 20000)]
    public async Task StartupSceneHost_hands_back_only_the_final_checkpoint_update_and_releases_input()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var main = new Main();
        main.Configure(fixture.CreateConfiguration());
        using var host = new StartupSceneHost(main, useContainer: true);
        AssertSessionSubscriptions(host, attached: true);
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 8000, battleCapacity: 0);
        void Check() => budget.Check(Time.GetTicksMsec());
        async Task NextUpdate() => await host.NextUpdate(Check);
        host.Press(Key.Right);
        await YamlE2ERunner.AwaitWorldFrameAsync(main, NextUpdate);
        AssertThat(host.UpdateCount).IsEqual(1);
        AssertThat(Input.IsKeyPressed(Key.Right)).IsTrue();
        host.Release(Key.Right);
        var checkpoint = new InvalidOperationException("session checkpoint");
        void CheckCheckpoint()
        {
            Check();
            if (host.UpdateCount != 2) return;
            main.SetProcess(false);
            throw checkpoint;
        }
        Exception? delivered = null;
        try { await host.NextUpdate(CheckCheckpoint); }
        catch (InvalidOperationException error) { delivered = error; }
        AssertThat(ReferenceEquals(delivered, checkpoint) && main.Failure is null).IsTrue();
        AssertThat(host.UpdateCount).IsEqual(2);
        AssertThat(Input.IsKeyPressed(Key.Right)).IsFalse();
        string? stopped = null;
        try { await host.NextUpdate(Check); }
        catch (InvalidOperationException error) { stopped = error.Message; }
        AssertThat(stopped).IsEqual("World scene stopped processing.");
        budget.ObserveBattle(Guid.NewGuid(), Time.GetTicksMsec());
        string? failure = null;
        try { await host.NextUpdate(Check); }
        catch (InvalidOperationException error) { failure = error.Message; }
        AssertThat(failure).IsEqual("battle_capacity_exhausted");
        host.Dispose();
        AssertSessionSubscriptions(host, attached: false);
    }

    [TestCase(Timeout = 20000)]
    public async Task StartupSceneHost_checks_session_failure_without_another_publication_and_unsubscribes()
    {
        using var fixture = InvalidPartyFixture();
        var main = new Main();
        main.Configure(fixture.CreateConfiguration());
        using var host = new StartupSceneHost(main, useContainer: true);
        AssertSessionSubscriptions(host, attached: true);
        var budget = new PlaytestRunBudget(Time.GetTicksMsec(), 8000, battleCapacity: 0);
        void Check()
        {
            if (main.Failure is not null) throw new InvalidOperationException($"session: {main.Failure}");
            budget.Check(Time.GetTicksMsec());
        }
        await host.NextUpdate(Check);
        host.Tap(Key.Enter);
        int last = host.UpdateCount;
        string? failure = null;
        try
        {
            while (true)
            {
                await host.NextUpdate(Check);
                last = host.UpdateCount;
            }
        }
        catch (InvalidOperationException error) { failure = error.Message; }
        AssertThat(main.Failure!).Contains("setParty requires role words in 0..6");
        AssertThat(failure).IsEqual($"session: {main.Failure}");
        AssertThat(host.UpdateCount).IsEqual(last);
        AssertThat(host.Failures.Count).IsEqual(1);
        host.Dispose();
        AssertSessionSubscriptions(host, attached: false);
    }

    [TestCase(Timeout = 20000)]
    public async Task WorldHost_Wait_samples_only_after_production_returns_and_hands_off_the_first_match()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new MultiSceneWorldHostTests.WorldHost(fixture.CreateConfiguration());
        int updates = 0;
        ulong productionFrame = 0;
        void Sample()
        {
            updates++;
            productionFrame = Engine.GetProcessFrames();
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            var observed = new List<int>();
            ulong predicateFrame = 0;
            await host.Wait(() =>
            {
                observed.Add(updates);
                predicateFrame = Engine.GetProcessFrames();
                return updates >= 2;
            });
            AssertThat(predicateFrame > productionFrame).OverrideFailureMessage(
                "WorldHost.Wait must evaluate the predicate outside the production UpdateCompleted callback.").IsTrue();
            AssertThat(observed.ToArray()).ContainsExactly(1, 2);
            AssertThat(updates).IsEqual(2);
            AssertThat(Engine.GetProcessFrames()).IsEqual(predicateFrame);
        }
        finally { host.Main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 20000)]
    public async Task WorldHost_Wait_rejects_predicate_input_and_returns_errors_without_poisoning_Main()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new MultiSceneWorldHostTests.WorldHost(fixture.CreateConfiguration());
        await host.AwaitUpdates(1);
        int before = host.Updates;
        bool rejected = false;
        try
        {
            await host.Wait(() =>
            {
                host.Hold(Key.Right);
                return true;
            }, maxFrames: 1);
        }
        catch (InvalidOperationException error) when (error.Message.Contains("cannot drive input")) { rejected = true; }
        AssertThat(rejected).IsTrue();
        AssertThat(host.Updates).IsEqual(before + 1);
        AssertThat(Input.IsKeyPressed(Key.Right)).IsFalse();
        AssertThat(host.Main.Failure).IsNull();
        await host.AwaitUpdates(2, maxFrames: 2);
        AssertThat(host.Updates).IsEqual(before + 3);
    }

    [TestCase(Timeout = 20000)]
    public async Task WaitFor_hands_off_a_single_update_pulse_before_the_next_production_update()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int updates = 0;
        bool pulse = false;
        ulong productionFrame = 0;
        void Sample()
        {
            productionFrame = Engine.GetProcessFrames();
            pulse = ++updates == 1;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            var observed = new List<int>();
            ulong observedFrame = 0;
            await host.WaitFor(() =>
            {
                observedFrame = Engine.GetProcessFrames();
                observed.Add(updates);
                return pulse || updates > 1; // A missed pulse must fail immediately, not time out.
            }, "first production pulse");
            AssertThat(observed.ToArray()).ContainsExactly(0, 1);
            AssertThat(pulse).IsTrue();
            AssertThat(updates).IsEqual(1);
            AssertThat(observedFrame > productionFrame).IsTrue();
            AssertThat(Engine.GetProcessFrames()).IsEqual(observedFrame);
            await host.WaitFor(() => pulse, "current pulse");
            AssertThat(updates).IsEqual(1);
            await host.AwaitUpdates(1);
            AssertThat(updates).IsEqual(2);
            await host.AwaitUpdates(1);
            AssertThat(updates).IsEqual(3);
            await host.AwaitUpdates(4);
            AssertThat(updates).IsEqual(7);
        }
        finally { host.Main.UpdateCompleted -= Sample; }
    }

    [TestCase(Timeout = 20000)]
    public async Task WaitUntil_rejects_an_expired_deadline_even_when_the_next_condition_is_ready()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int initial = host.UpdateCount;
        await host.WaitUntil(() => host.UpdateCount > initial, "first handoff", Time.GetTicksMsec() + 10000);
        AssertThat(host.UpdateCount).IsEqual(initial + 1);
        string? caught = null;
        try { await host.WaitUntil(() => true, "second handoff", deadlineMs: 0); }
        catch (TimeoutException error) { caught = error.Message; }
        AssertThat(caught).IsEqual("Timed out waiting for: second handoff");
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task AwaitUpdates_counts_only_updates_after_the_wait_is_awaited()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        var deferred = host.AwaitUpdates(1);
        int initial = host.UpdateCount;
        await host.AwaitUpdates(1);
        AssertThat(host.UpdateCount).IsEqual(initial + 1);

        await deferred;
        AssertThat(host.UpdateCount).IsEqual(initial + 2);
        AssertThrown(() => deferred.GetAwaiter()).IsInstanceOf<InvalidOperationException>();
    }

    [TestCase(Timeout = 20000)]
    public async Task AwaitUpdates_zero_starts_its_deadline_at_await_and_requires_a_running_scene()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        var immediate = host.AwaitUpdates(0, timeoutMs: 0);
        await host.AwaitUpdates(1);
        int current = host.UpdateCount;
        await immediate;
        AssertThat(host.UpdateCount).IsEqual(current);

        host.Main.SetProcess(false);
        string? caught = null;
        try { await host.AwaitUpdates(0); }
        catch (InvalidOperationException error) { caught = error.Message; }
        AssertThat(caught).IsEqual("World scene stopped processing.");
    }

    [TestCase(Timeout = 20000)]
    public async Task AssertFor_checks_every_update_through_the_duration_and_requires_an_update_even_at_zero()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int initial = host.UpdateCount;
        await host.AssertFor(0, () => host.AssertHealthy());
        AssertThat(host.UpdateCount).IsEqual(initial + 1);

        int next = host.UpdateCount;
        ulong start = Time.GetTicksMsec();
        await host.AssertFor(250, () => AssertThat(host.UpdateCount).IsEqual(next++));
        AssertThat(Time.GetTicksMsec() - start >= 250).IsTrue();
        AssertThat(next).IsEqual(host.UpdateCount + 1);
    }

    [TestCase(Timeout = 20000)]
    public async Task AssertFor_requires_an_update_after_the_deadline_even_when_the_frame_gap_crosses_it()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        var tree = (SceneTree)Engine.GetMainLoop();
        WorldBoundaryHost? host = null;
        void AdvanceClock()
        {
            if (host is { UpdateCount: 1 }) host.InvariantClockOverrideMs = 350;
        }
        // Run before the host observes update 1: that update finished at 100, not 350.
        tree.ProcessFrame += AdvanceClock;
        try
        {
            using (host = new WorldBoundaryHost(fixture.CreateConfiguration()) { InvariantClockOverrideMs = 100 })
            {
                var observed = new List<int>();
                await host.AssertFor(250, () => observed.Add(host.UpdateCount));
                AssertThat(host.UpdateCount).OverrideFailureMessage(
                    "The frame gap crossed the deadline, but only update 2 completed at the deadline.").IsEqual(2);
                AssertThat(observed.ToArray()).ContainsExactly(0, 1, 2);
            }
        }
        finally { tree.ProcessFrame -= AdvanceClock; }
    }

    [TestCase(Timeout = 20000)]
    public async Task AssertFor_returns_a_one_update_violation_before_recovery_without_poisoning_Main()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int violation = host.UpdateCount + 2;
        var expected = new InvalidOperationException("transient violation");
        Exception? caught = null;
        try
        {
            await host.AssertFor(3200, () =>
            {
                if (host.UpdateCount == violation) throw expected;
            });
        }
        catch (InvalidOperationException error) { caught = error; }
        AssertThat(ReferenceEquals(caught, expected)).IsTrue();
        AssertThat(host.UpdateCount).IsEqual(violation);
        AssertThat(host.Main.Failure).IsNull();
        await host.AwaitUpdates(1);
        AssertThat(host.UpdateCount).IsEqual(violation + 1);
    }

    [TestCase(Timeout = 20000)]
    public async Task AssertFor_times_out_without_resampling_when_Main_cannot_publish_updates()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        await host.AwaitUpdates(1);
        int initial = host.UpdateCount;
        int samples = 0;
        // Keep _Process enabled but prevent dispatch while the scene tree still publishes ProcessFrame.
        host.Main.ProcessMode = Node.ProcessModeEnum.Disabled;
        bool timedOut = false;
        try { await host.AssertFor(0, () => samples++, timeoutMs: 0); }
        catch (TimeoutException) { timedOut = true; }
        AssertThat(timedOut).IsTrue();
        AssertThat(samples).IsEqual(1);
        AssertThat(host.UpdateCount).IsEqual(initial);
        AssertThat(host.Main.Failure).IsNull();
    }

    [TestCase(Timeout = 20000)]
    public async Task WaitFor_rejects_reentrant_input_before_a_predicate_can_press_a_key()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int initial = host.UpdateCount;
        bool rejected = false;
        try
        {
            await host.WaitFor(() =>
            {
                if (host.UpdateCount == initial) return false;
                host.Press(Key.Right);
                return true;
            }, "observer attempted to drive input");
        }
        catch (InvalidOperationException error) when (error.Message.Contains("cannot drive input")) { rejected = true; }
        AssertThat(rejected).IsTrue();
        AssertThat(Input.IsKeyPressed(Key.Right)).IsFalse();
        host.AssertHealthy();
    }

    [TestCase(Timeout = 20000)]
    public async Task Predicate_exception_returns_to_the_test_and_allows_the_next_update()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        int initial = host.UpdateCount;
        var expected = new InvalidOperationException("predicate failure");
        Exception? caught = null;
        try
        {
            await host.WaitFor(() => host.UpdateCount == initial ? false : throw expected, "throw on next update");
        }
        catch (InvalidOperationException error) { caught = error; }
        AssertThat(ReferenceEquals(caught, expected)).IsTrue();
        AssertThat(host.Main.Failure).IsNull();
        await host.AwaitUpdates(1);
        AssertThat(host.UpdateCount).IsEqual(initial + 2);
    }

    private static SyntheticCampaignFixture InvalidPartyFixture() =>
        SyntheticCampaignFixture.Create().WithEventObject1Trigger(1).WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":7,"roleId1":0,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[7,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();

    [TestCase(Timeout = 20000)]
    public async Task StartupSceneHost_records_runtime_failure_once_without_waiting_for_a_stopped_update()
    {
        using var fixture = InvalidPartyFixture();
        using var host = new StartupSceneHost(fixture.CreateConfiguration());
        await host.NextUpdate();
        int lastObserved = host.UpdateCount;
        host.Tap(Key.Enter);
        string? caught = null;
        try
        {
            await host.Wait(() =>
            {
                lastObserved = host.UpdateCount;
                return false;
            });
        }
        catch (InvalidOperationException error) { caught = error.Message; }
        AssertThat(host.Main.Failure!).Contains("setParty requires role words in 0..6");
        AssertThat(caught).IsEqual($"Unexpected Main failure: {host.Main.Failure}");
        AssertThat(host.Main.IsProcessing()).IsFalse();
        AssertThat(host.UpdateCount).IsEqual(lastObserved);
        AssertThat(host.Failures.Count).IsEqual(1);
        AssertThat(host.Failures[0]).IsEqual(host.Main.Failure!);
    }

    [TestCase(Timeout = 20000)]
    public async Task Main_failure_finishes_an_ordinary_wait_without_another_update_or_predicate_call()
    {
        using var fixture = InvalidPartyFixture();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        await host.AwaitUpdates(1);
        var world = host.Main.Dynamic!.World;
        uint initial = world.FrameNumber;
        int lastObserved = -1;
        string? caught = null;
        host.Tap(Key.Enter);
        try
        {
            await host.WaitFor(() =>
            {
                lastObserved = host.UpdateCount;
                return world.FrameNumber > initial + 1;
            }, "ordinary exploration after invalid party command");
        }
        catch (InvalidOperationException error) { caught = error.Message; }
        AssertThat(host.Main.Failure!).Contains("setParty requires role words in 0..6");
        AssertThat(caught).IsEqual(host.Main.Failure!);
        AssertThat(host.UpdateCount).IsEqual(lastObserved);
        AssertThat(host.Main.IsProcessing()).IsFalse();
        caught = null;
        try { await host.AwaitUpdates(0); }
        catch (InvalidOperationException error) { caught = error.Message; }
        AssertThat(caught).IsEqual(host.Main.Failure!);
        await host.WaitFor(() => throw new Exception("failed scene must not be sampled"), "known rejection", expectFailure: true);
    }

    [TestCase(Timeout = 20000)]
    public async Task Dispose_releases_held_keys_and_finishes_the_only_wait_before_freeing_Main()
    {
        using var fixture = SyntheticCampaignFixture.Create().Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration());
        host.Press(Key.Right);
        host.SendRaw(Key.Up, pressed: true);
        await host.AwaitUpdates(1);
        AssertThat(Input.IsKeyPressed(Key.Right)).IsTrue();
        AssertThat(Input.IsKeyPressed(Key.Up)).IsTrue();
        bool releasedBeforeFree = false;
        async Task Pending()
        {
            try { await host.AwaitUpdates(1); }
            catch (ObjectDisposedException)
            {
                releasedBeforeFree = GodotObject.IsInstanceValid(host.Main)
                    && !Input.IsKeyPressed(Key.Right) && !Input.IsKeyPressed(Key.Up);
            }
        }
        var pending = Pending();
        AssertThrown(() => host.AwaitUpdates(1).GetAwaiter()).IsInstanceOf<InvalidOperationException>();
        host.Dispose();
        AssertThat(pending.IsCompleted).IsTrue();
        await pending;
        AssertThat(releasedBeforeFree).IsTrue();
        AssertThat(GodotObject.IsInstanceValid(host.Main)).IsFalse();
        AssertThrown(() => host.Press(Key.Enter)).IsInstanceOf<ObjectDisposedException>();
    }
}
