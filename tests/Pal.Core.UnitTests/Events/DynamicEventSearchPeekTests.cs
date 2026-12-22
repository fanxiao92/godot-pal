using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Xunit;

namespace Pal.Core.UnitTests.Events;

public sealed class DynamicEventSearchPeekTests
{
    private static readonly SceneSprite NpcSprite =
        new(42, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static readonly SceneSprite PropSprite =
        new(43, [new SceneFrame(0, 16, 18)]);

    private static readonly SceneSprite LeaderSprite =
        new(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30)));

    private static DialogueLanguagePackage EmptyLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Hello")])]);

    private static TriggerEventCollection ParseEvents(string commandsJson, int instructionCount)
    {
        string indexJson = $$"""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["scene"]}
            """;
        string fileJson = $$"""
            {"formatVersion":1,"profile":"faithful","fileId":"scene","entries":[],"commands":{{commandsJson}}}
            """;
        return TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["scene"] = fileJson });
    }

    private static DynamicEventSession CreateSession(SceneObject[] objects, TriggerEventCollection events, StaticLeader? leader = null)
    {
        var rules = new StaticSceneRules(
            new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
            objects);
        var activeLeader = leader ?? new StaticLeader(320, 320, 0, 0, 0, 3, LeaderSprite);
        return new DynamicEventSession(rules, activeLeader, events, EmptyLanguage(), sceneId: 1, onEnter: 0, onTeleport: 0);
    }

    [Fact]
    public void Returns_null_when_no_searchable_object_is_in_range()
    {
        var events = ParseEvents("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[61,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}
            ]
            """, 3);

        // Object far away from leader (320, 320)
        var session = CreateSession(
            [new SceneObject(5, 640, 640, 2, 0, 0, 42, 3, 0, 0, NpcSprite) { TriggerMode = 1, TriggerEntry = 1 }],
            events);

        Assert.Null(session.PeekSearchTarget());
    }

    [Fact]
    public void Classifies_npc_chest_and_mechanism_for_trigger_modes_1_to_3_and_ignores_step_on_mode_4_plus()
    {
        // 1..2: showDialog (Talk)
        // 3..4: addItem (Open)
        // 5..6: setState (Investigate)
        var events = ParseEvents("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0002","source":{"index":1,"opcode":65535,"operands":[61,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"addItem","itemId":10,"count":1,"next":"L0004","source":{"index":3,"opcode":31,"operands":[10,1,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"setState","eventObjectId":7,"state":1,"next":"L0006","source":{"index":5,"opcode":73,"operands":[7,1,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """, 7);

        // Sample 1 for leader (320, 320, dir=0 South) is (304, 328).
        var npcSession = CreateSession(
            [new SceneObject(5, 304, 328, 2, 0, 0, 42, 3, 0, 0, NpcSprite) { TriggerMode = 1, TriggerEntry = 1 }],
            events);
        var npcHit = npcSession.PeekSearchTarget();
        Assert.NotNull(npcHit);
        Assert.Equal(5, npcHit.ObjectId);
        Assert.Equal(304, npcHit.WorldX);
        Assert.Equal(328, npcHit.WorldY);
        Assert.Equal(1, npcHit.TriggerMode);
        Assert.Equal(ExplorationInteractKind.Talk, npcHit.InteractKind);

        var chestSession = CreateSession(
            [new SceneObject(6, 304, 328, 2, 0, 0, 43, 1, 0, 0, PropSprite) { TriggerMode = 2, TriggerEntry = 3 }],
            events);
        var chestHit = chestSession.PeekSearchTarget();
        Assert.NotNull(chestHit);
        Assert.Equal(6, chestHit.ObjectId);
        Assert.Equal(ExplorationInteractKind.Open, chestHit.InteractKind);
        Assert.Equal(18, chestHit.SpriteHeight);

        var mechanismSession = CreateSession(
            [new SceneObject(7, 304, 328, 2, 0, 0, 43, 1, 0, 0, PropSprite) { TriggerMode = 3, TriggerEntry = 5 }],
            events);
        var mechHit = mechanismSession.PeekSearchTarget();
        Assert.NotNull(mechHit);
        Assert.Equal(7, mechHit.ObjectId);
        Assert.Equal(ExplorationInteractKind.Investigate, mechHit.InteractKind);

        // Step-on auto-trigger (TriggerMode >= 4) must NEVER appear as a searchable button target.
        var stepOnSession = CreateSession(
            [new SceneObject(8, 304, 328, 2, 0, 0, 43, 1, 0, 0, PropSprite) { TriggerMode = 4, TriggerEntry = 1 }],
            events);
        Assert.Null(stepOnSession.PeekSearchTarget());

        // TriggerEntry == 0 has no script to run -> returns null.
        var noScriptSession = CreateSession(
            [new SceneObject(9, 304, 328, 2, 0, 0, 43, 1, 0, 0, PropSprite) { TriggerMode = 1, TriggerEntry = 0 }],
            events);
        Assert.Null(noScriptSession.PeekSearchTarget());
    }
}
