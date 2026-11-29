using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class WorldContainerAndNewGameTests
{
    private static SceneSprite MinimalSprite(int spriteId = 1) =>
        new(spriteId, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static SceneMap MinimalMap(int mapId) =>
        new(mapId, new uint[64 * 128 * 2], [new SceneFrame(0, 32, 15)]);

    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Hello")])]);

    private static BattleRoleSnapshot MakeRole(int roleId, int level, int maxHp = 100, int maxMp = 50)
    {
        var zero = new BattleExperienceSnapshot(99, 1, 5); // intentionally non-zero to verify CreateNewGame resets Value/Count and syncs Level
        var hidden = new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
        {
            ["health"] = zero,
            ["magic"] = zero,
            ["attack"] = zero,
            ["magicPower"] = zero,
            ["defense"] = zero,
            ["dexterity"] = zero,
            ["fleeRate"] = zero
        };
        return new BattleRoleSnapshot(
            roleId, level, maxHp, maxHp, maxMp, maxMp,
            zero, hidden, [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);
    }

    private static TriggerEventCollection BuildEvents(int count, Action<JsonArray> configure)
    {
        var commands = new JsonArray();
        for (int i = 0; i < count; i++)
        {
            string? next = i == count - 1 ? null : $"L{i + 1:D4}";
            var cmd = i == 0
                ? JsonNode.Parse($$$"""{"label":"L0000","op":"raw","next":"{{{next}}}","source":{"index":0,"opcode":134,"operands":[0,65535,8]}}""")!
                : JsonNode.Parse($$$"""{"label":"L{{{i:D4}}}","op":"end","mode":"keep","next":{{{(next is null ? "null" : $"\"{next}\"")}}},"source":{"index":{{{i}}},"opcode":0,"operands":[0,0,0]}}""")!;
            commands.Add(cmd);
        }
        configure(commands);
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "world",
            ["entries"] = new JsonArray(),
            ["commands"] = commands
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF",
                ["chunk"] = 4,
                ["byteOrder"] = "little",
                ["instructionCount"] = count,
                ["byteLength"] = count * 8,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("world")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["world"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray commands, int index, int opcode, string bodyJson, int totalCount)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == totalCount - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        commands[index] = node;
    }

    [Fact]
    public void CreateNewGame_initializes_all_PAL_LoadDefaultGame_defaults_and_8_track_exp_levels()
    {
        var sprite = MinimalSprite(10);
        var npcSprite = MinimalSprite(42);
        var scenes = new[]
        {
            new CampaignSceneDefinition(SceneId: 1, MapId: 101, OnEnter: 1, OnTeleport: 0, EventObjectStartIndex: 0, EventObjectEndIndex: 2),
            new CampaignSceneDefinition(SceneId: 2, MapId: 102, OnEnter: 3, OnTeleport: 4, EventObjectStartIndex: 2, EventObjectEndIndex: 4)
        };
        var allObjects = new[]
        {
            new SceneObject(1, 100, 100, 1, 0, 0, 42, 3, 0, 0, npcSprite),
            new SceneObject(2, 200, 120, 2, 0, 1, 42, 3, 1, 0, npcSprite),
            new SceneObject(3, 150, 150, 1, 0, 0, 42, 3, 2, 0, npcSprite),
            new SceneObject(4, 250, 160, 1, 0, 0, 42, 3, 3, 0, npcSprite)
        };
        var roles = Enumerable.Range(0, 6).Select(id => MakeRole(id, level: id + 1)).ToArray();
        var def = new CampaignWorldDefinition(scenes, allObjects, roles, sprite, MinimalRules: new StaticSceneRules(MinimalMap(101), allObjects[..2]));

        NewGameWorldBundle bundle = DynamicEventWorld.CreateNewGame(def);
        var world = bundle.World;

        Assert.Equal(1, world.SceneId);
        Assert.True(world.EnteringScene);
        Assert.Equal(0, world.ViewportX);
        Assert.Equal(0, world.ViewportY);
        Assert.Equal(160, world.PartyOffsetX);
        Assert.Equal(112, world.PartyOffsetY);
        Assert.Equal(160, world.Leader.X);
        Assert.Equal(112, world.Leader.Y);
        Assert.Equal(0, world.Leader.Direction);
        Assert.Equal(0, world.Leader.Layer);
        Assert.Equal(0, world.Leader.StepPhase);
        Assert.Equal([0], world.PartyRoles);
        Assert.Empty(world.Followers);
        Assert.Equal(5, world.PartyTrail.Count);
        Assert.All(world.PartyTrail, slot => Assert.Equal(new PartyTrailSlot(0, 0, 0), slot));
        Assert.Equal(1, world.ChaseRange);
        Assert.Equal(0, world.ChaseSpeedChangeCycles);
        Assert.Equal(0, world.BattleMusic);
        Assert.Equal(0, world.Battlefield);
        Assert.Equal(0, world.CollectValue);
        Assert.Equal(0, world.ScreenWave);
        Assert.False(world.NightPalette);
        Assert.Equal(0u, bundle.CashLiveState.Cash);
        Assert.All(bundle.InventoryLiveState.Slots, slot => Assert.Equal(0, slot.ItemId));

        // 8-track exp level sync: primary + 7 hidden tracks synced to role.Level, Value=0, Count=0.
        foreach (int roleId in Enumerable.Range(0, 6))
        {
            var r = bundle.RoleLiveState.Roles[roleId];
            Assert.Equal(new BattleExperienceSnapshot(0, roleId + 1, 0), r.PrimaryExperience);
            Assert.Equal(7, r.HiddenExperience.Count);
            foreach (var (_, exp) in r.HiddenExperience)
                Assert.Equal(new BattleExperienceSnapshot(0, roleId + 1, 0), exp);
        }

        // Global pool vs active scene objects window.
        Assert.Equal(4, world.AllObjects.Count);
        Assert.Equal([1, 2], world.Objects.Select(o => o.Id).ToArray());
        Assert.Equal(2, world.Scenes.Count);
        Assert.Equal(101, world.Scenes[1].MapId);
        Assert.Equal(102, world.Scenes[2].MapId);
        Assert.True(world.IsObjectInCurrentScene(1));
        Assert.True(world.IsObjectInCurrentScene(2));
        Assert.False(world.IsObjectInCurrentScene(3));
    }

    [Fact]
    public void First_frame_onEnter_executes_and_writes_back_return_entry_while_preserving_cross_scene_object_state()
    {
        // L0001: setState obj 1 -> 0 (scene 1 onEnter)
        // L0002: end advance (returns L0003 -> writes back to scene 1 onEnter)
        // L0003: end keep
        var events = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0049, """{"op":"setState","eventObjectId":1,"state":0}""", 4);
            SetCmd(cmds, 2, 0x0001, """{"op":"end","mode":"advance"}""", 4);
        });

        var sprite = MinimalSprite(10);
        var npcSprite = MinimalSprite(42);
        var scenes = new[]
        {
            new CampaignSceneDefinition(1, 101, OnEnter: 1, OnTeleport: 0, EventObjectStartIndex: 0, EventObjectEndIndex: 1),
            new CampaignSceneDefinition(2, 102, OnEnter: 0, OnTeleport: 0, EventObjectStartIndex: 1, EventObjectEndIndex: 2)
        };
        var allObjects = new[]
        {
            new SceneObject(1, 100, 100, 2, 0, 0, 42, 3, 0, 0, npcSprite),
            new SceneObject(2, 200, 120, 1, 0, 0, 42, 3, 0, 0, npcSprite)
        };
        var rules1 = new StaticSceneRules(MinimalMap(101), allObjects[..1]);
        var rules2 = new StaticSceneRules(MinimalMap(102), allObjects[1..]);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            scenes, allObjects, Enumerable.Range(0, 6).Select(i => MakeRole(i, 1)).ToArray(), sprite, rules1));

        var session = new DynamicEventSession(bundle.World, rules1, events, MinimalLanguage(),
            cashLiveState: bundle.CashLiveState, inventoryLiveState: bundle.InventoryLiveState);

        Assert.True(session.World.EnteringScene);
        Assert.True(session.Update(100));
        Assert.False(session.World.EnteringScene);
        Assert.Equal(0, session.World.AllObjects.Single(o => o.Id == 1).State);
        Assert.Equal(3, session.World.Scenes[1].OnEnter);

        // Switch to scene 2, mutate object 2, then return to scene 1: object 1's state (0) persists.
        session.World.RequestSceneChange(2);
        Assert.NotNull(session.World.PendingSceneChange);
        Assert.True(session.CommitSceneChange(rules2));
        Assert.Equal(2, session.World.SceneId);
        Assert.Equal([2], session.World.Objects.Select(o => o.Id).ToArray());

        session.World.RequestSceneChange(1);
        Assert.True(session.CommitSceneChange(rules1));
        Assert.Equal(1, session.World.SceneId);
        Assert.Equal(0, session.World.Objects.Single(o => o.Id == 1).State);
    }

    [Fact]
    public void Chained_onEnter_scene_change_short_circuits_current_tick_and_runs_target_onEnter_after_commit()
    {
        // L0001: changeScene 2 (scene 1 onEnter)
        // L0002: end keep
        // L0003: setState obj 2 -> 0 (scene 2 onEnter)
        // L0004: end keep
        // L0005: setState obj 1 -> 0 (scene 1 auto script - MUST NOT run when onEnter short-circuits!)
        // L0006: end keep
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0059, """{"op":"changeScene","sceneId":2}""", 7);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 3, 0x0049, """{"op":"setState","eventObjectId":2,"state":0}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x0049, """{"op":"setState","eventObjectId":1,"state":0}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });

        var sprite = MinimalSprite(10);
        var npcSprite = MinimalSprite(42);
        var scenes = new[]
        {
            new CampaignSceneDefinition(1, 101, OnEnter: 1, OnTeleport: 0, EventObjectStartIndex: 0, EventObjectEndIndex: 1),
            new CampaignSceneDefinition(2, 102, OnEnter: 3, OnTeleport: 0, EventObjectStartIndex: 1, EventObjectEndIndex: 2)
        };
        var allObjects = new[]
        {
            new SceneObject(1, 100, 100, 2, 0, 0, 42, 3, 0, 0, npcSprite) { AutoEntry = 5 },
            new SceneObject(2, 200, 120, 2, 0, 0, 42, 3, 0, 0, npcSprite)
        };
        var rules1 = new StaticSceneRules(MinimalMap(101), allObjects[..1]);
        var rules2 = new StaticSceneRules(MinimalMap(102), allObjects[1..]);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            scenes, allObjects, Enumerable.Range(0, 6).Select(i => MakeRole(i, 1)).ToArray(), sprite, rules1));

        var session = new DynamicEventSession(bundle.World, rules1, events, MinimalLanguage(),
            cashLiveState: bundle.CashLiveState, inventoryLiveState: bundle.InventoryLiveState);

        // Tick 1: runs scene 1 onEnter -> changeScene 2 -> short-circuits! Obj 1 auto script MUST NOT run.
        Assert.True(session.Update(100));
        Assert.NotNull(session.World.PendingSceneChange);
        Assert.Equal(2, session.World.PendingSceneChange!.TargetSceneId);
        Assert.Equal(2, session.World.AllObjects.Single(o => o.Id == 1).State); // untouched!

        // While PendingSceneChange is uncommitted, Update stays parked.
        Assert.False(session.Update(200));

        // Host commits scene 2.
        Assert.True(session.CommitSceneChange(rules2));
        Assert.Null(session.World.PendingSceneChange);
        Assert.True(session.World.EnteringScene);

        // Next tick runs scene 2 onEnter -> sets obj 2 state to 0.
        Assert.True(session.Update(300));
        Assert.False(session.World.EnteringScene);
        Assert.Equal(0, session.World.AllObjects.Single(o => o.Id == 2).State);
    }
}
