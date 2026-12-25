using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldBoundaryHostTests
{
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

    [TestCase(Timeout = 20000)]
    public async Task Main_failure_finishes_an_ordinary_wait_without_another_update_or_predicate_call()
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(1).WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":7,"roleId1":0,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[7,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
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
