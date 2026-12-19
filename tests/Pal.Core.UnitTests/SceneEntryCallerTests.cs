using Pal.Core.Events;
using Pal.Core.Exploration;
using Xunit;
using static Pal.Core.Tests.TriggerScriptControlFlowTests;

namespace Pal.Core.Tests;

public sealed class SceneEntryCallerTests
{
    [Theory]
    [InlineData(0x0002, 4)]
    [InlineData(0x0003, 1)]
    public void Counted_entry_distinguishes_an_inherited_owner_from_a_fresh_or_explicit_zero(
        int opcode, int takenEntry)
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = Command(1, opcode, opcode == 2
            ? """{"op":"end","mode":"redirect","to":"L0004","limit":2}"""
            : """{"op":"goto","to":"L0004","limit":2}""", 4);
        fixture.Commands[2] = Command(2, 1, """{"op":"end","mode":"advance"}""", 4);
        fixture.Commands[3] = Command(3, 0, """{"op":"end","mode":"keep"}""", 4);
        var events = fixture.Load();
        var rules = new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
            [new SceneObject(60, 320, 320, 0, 0, 0, 7, 1, 0, 0)]);
        var leader = new StaticLeader(320, 320, 0, 0, 0, 3,
            new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30))));
        var world = DynamicEventWorld.ForHost(rules, leader, 1, 1, 0);
        var owner = Assert.Single(world.Objects);
        TriggerScriptSession NewRequest() => new(events, TriggerScriptSessionTests.Language(), world);

        void Run(TriggerScriptSession request, int caller, int resolved, int next, int count)
        {
            request.StartAtAddress(1, caller);
            Assert.Equal(TriggerScriptPhase.Completed, request.Phase);
            Assert.Equal(resolved, request.Caller);
            Assert.Equal(next, request.ReturnEntry);
            Assert.Equal(count, owner.TriggerIdleCount);
        }

        // Zero has no event-object owner. This is the project's safe per-start behavior,
        // not a prediction about dereferencing a null event pointer in script.c.
        var unbound = NewRequest();
        Run(unbound, 0xffff, 0, takenEntry, 0);
        Run(unbound, 0xffff, 0, takenEntry, 0);
        Run(NewRequest(), 60, 60, takenEntry, 1);
        Run(NewRequest(), 0xffff, 60, 3, 0); // limit reached across executors: advance past L0002

        Run(NewRequest(), 60, 60, takenEntry, 1);
        Run(unbound, 0, 0, takenEntry, 1);
        Run(unbound, 0, 0, takenEntry, 1);
        Run(NewRequest(), 0xffff, 0, takenEntry, 1);
        Run(NewRequest(), 60, 60, 3, 0);
    }
}
