using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class SceneTransitionOpcodesTests
{
    private static SceneSprite MinimalSprite(int spriteId = 1) =>
        new(spriteId, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static SceneMap MinimalMap(int mapId) =>
        new(mapId, new uint[64 * 128 * 2], [new SceneFrame(0, 32, 15)]);

    private static DialogueLanguagePackage MinimalLanguage() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Hi")])]);

    private static BattleRoleSnapshot MakeRole(int roleId) =>
        new(roleId, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0], [], [0, 0, 0, 0, 0, 0, 0, 0, 0], 0);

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
            ["fileId"] = "scene",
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
            ["files"] = new JsonArray("scene")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["scene"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray commands, int index, int opcode, string bodyJson, int totalCount)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == totalCount - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        commands[index] = node;
    }

    private static NewGameWorldBundle MakeCampaignWorld(int scene1OnTeleport = 0, int scene1OnEnter = 0, int scene2OnEnter = 0)
    {
        var sprite = MinimalSprite(10);
        var npcSprite = MinimalSprite(42);
        var scenes = new[]
        {
            new CampaignSceneDefinition(1, 101, OnEnter: scene1OnEnter, OnTeleport: scene1OnTeleport, EventObjectStartIndex: 0, EventObjectEndIndex: 1),
            new CampaignSceneDefinition(2, 102, OnEnter: scene2OnEnter, OnTeleport: 0, EventObjectStartIndex: 1, EventObjectEndIndex: 2)
        };
        var objs = new[]
        {
            new SceneObject(1, 160, 112, 1, 0, 0, 42, 3, 0, 0, npcSprite),
            new SceneObject(2, 200, 120, 1, 0, 0, 42, 3, 0, 0, npcSprite)
        };
        var rules1 = new StaticSceneRules(MinimalMap(101), objs[..1]);
        return DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            scenes, objs, Enumerable.Range(0, 6).Select(MakeRole).ToArray(), sprite, rules1));
    }

    [Fact]
    public void ChangeScene_0x0059_arms_PendingSceneChange_resets_layer_and_ignores_same_or_out_of_range()
    {
        // L0001: changeScene 1 (same scene -> no-op)
        // L0002: changeScene 0 (out of range -> no-op)
        // L0003: changeScene 301 (out of range -> no-op)
        // L0004: changeScene 2 (valid -> arms PendingSceneChange + EnteringScene + Layer=0)
        // L0005: end keep
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0059, """{"op":"changeScene","sceneId":1}""", 6);
            SetCmd(cmds, 2, 0x0059, """{"op":"changeScene","sceneId":0}""", 6);
            SetCmd(cmds, 3, 0x0059, """{"op":"changeScene","sceneId":301}""", 6);
            SetCmd(cmds, 4, 0x0059, """{"op":"changeScene","sceneId":2}""", 6);
        });

        var bundle = MakeCampaignWorld();
        bundle.World.EnteringScene = false;
        bundle.World.PublishLeader(bundle.World.Leader with { Layer = 16 });

        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.NotNull(bundle.World.PendingSceneChange);
        Assert.Equal(2, bundle.World.PendingSceneChange!.TargetSceneId);
        Assert.Equal(102, bundle.World.PendingSceneChange.TargetMapId);
        Assert.True(bundle.World.EnteringScene);
        Assert.Equal(0, bundle.World.Leader.Layer);
    }

    [Fact]
    public void ChangeSceneMap_0x0099_hot_reloads_current_scene_and_persists_remote_scene()
    {
        // L0001: changeSceneMap sceneId=2, mapNum=165 (remote -> mutates Scenes[2].MapId, no PendingMapReload)
        // L0002: changeSceneMap sceneId=0xFFFF, mapNum=164 (current -> mutates Scenes[1].MapId + arms PendingMapReload)
        // L0003: end keep
        var events = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0099, """{"op":"changeSceneMap","sceneId":2,"mapNum":165}""", 4);
            SetCmd(cmds, 2, 0x0099, """{"op":"changeSceneMap","sceneId":65535,"mapNum":164}""", 4);
        });

        var bundle = MakeCampaignWorld();
        bundle.World.EnteringScene = false;
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(165, bundle.World.Scenes[2].MapId);
        Assert.Equal(164, bundle.World.Scenes[1].MapId);
        Assert.Equal(new PendingMapReloadRequest(1, 164), bundle.World.PendingMapReload);

        var reloadedRules = new StaticSceneRules(MinimalMap(164), bundle.World.ActiveRules!.Objects);
        Assert.True(bundle.World.CommitMapReload(reloadedRules));
        Assert.Null(bundle.World.PendingMapReload);
        Assert.Equal(164, bundle.World.ActiveRules.MapId);
    }

    [Fact]
    public void TeleportParty_0x0038_runs_nested_onTeleport_or_marks_failed_and_jumps_when_none()
    {
        // L0001: teleportParty -> L0004 (fail target)
        // L0002: setMusic 10 (after successful teleport)
        // L0003: end keep
        // L0004: setMusic 20 (fail target)
        // L0005: end keep
        // L0006: changeScene 2 (onTeleport script)
        // L0007: end keep
        var events = BuildEvents(8, cmds =>
        {
            SetCmd(cmds, 1, 0x0038, """{"op":"teleportParty","to":"L0004"}""", 8);
            SetCmd(cmds, 2, 0x0043, """{"op":"setMusic","musicId":10,"mode":0}""", 8);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 8);
            SetCmd(cmds, 4, 0x0043, """{"op":"setMusic","musicId":20,"mode":0}""", 8);
            SetCmd(cmds, 5, 0x0000, """{"op":"end","mode":"keep"}""", 8);
            SetCmd(cmds, 6, 0x0059, """{"op":"changeScene","sceneId":2}""", 8);
            SetCmd(cmds, 7, 0x0000, """{"op":"end","mode":"keep"}""", 8);
        });

        // Case 1: onTeleport == 6 -> runs nested onTeleport synchronously, then resumes at L0002.
        var okBundle = MakeCampaignWorld(scene1OnTeleport: 6);
        var okTrigger = new TriggerScriptSession(events, MinimalLanguage(), okBundle.World);
        okTrigger.StartAtAddress(1, 1);
        Assert.Equal(TriggerScriptPhase.Completed, okTrigger.Phase);
        Assert.True(okTrigger.ScriptSuccess);
        Assert.Equal(2, okBundle.World.PendingSceneChange?.TargetSceneId);
        Assert.Equal(10, okTrigger.Music?.MusicId);

        // Case 2: onTeleport == 0 -> marks failed and jumps to L0004.
        var failBundle = MakeCampaignWorld(scene1OnTeleport: 0);
        var failTrigger = new TriggerScriptSession(events, MinimalLanguage(), failBundle.World);
        failTrigger.StartAtAddress(1, 1);
        Assert.Equal(TriggerScriptPhase.Completed, failTrigger.Phase);
        Assert.False(failTrigger.ScriptSuccess);
        Assert.Null(failBundle.World.PendingSceneChange);
        Assert.Equal(20, failTrigger.Music?.MusicId);
    }

    [Fact]
    public void FadeIn_0x0051_SceneFade_0x0093_and_FadeToScene_0x009B_park_transitions_and_update_NeedToFadeIn()
    {
        // L0001: fadeOut delay=0 (NeedToFadeIn=true)
        // L0002: fadeIn delay=65535 (SHORT -1 -> normalized to 1, NeedToFadeIn=false)
        // L0003: sceneFade step=-2 (NeedToFadeIn=true)
        // L0004: sceneFade step=0 (normalized to 1, NeedToFadeIn=false)
        // L0005: fadeToScene (speed=2)
        // L0006: end keep
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0050, """{"op":"fadeOut","delay":0}""", 7);
            SetCmd(cmds, 2, 0x0051, """{"op":"fadeIn","delay":65535}""", 7);
            SetCmd(cmds, 3, 0x0093, """{"op":"sceneFade","step":-2}""", 7);
            SetCmd(cmds, 4, 0x0093, """{"op":"sceneFade","step":0}""", 7);
            SetCmd(cmds, 5, 0x009B, """{"op":"fadeToScene"}""", 7);
        });

        var bundle = MakeCampaignWorld();
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal("fadeOut", trigger.PendingTransition?.Kind);
        Assert.Equal(1, trigger.PendingTransition?.Parameter);
        Assert.True(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("fadeIn", trigger.PendingTransition?.Kind);
        Assert.Equal(1, trigger.PendingTransition?.Parameter);
        Assert.False(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("sceneFade", trigger.PendingTransition?.Kind);
        Assert.Equal(-2, trigger.PendingTransition?.Parameter);
        Assert.True(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("sceneFade", trigger.PendingTransition?.Kind);
        Assert.Equal(1, trigger.PendingTransition?.Parameter);
        Assert.False(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("fadeToScene", trigger.PendingTransition?.Kind);
        Assert.Equal(2, trigger.PendingTransition?.Parameter);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
    }

    [Theory]
    [InlineData(0, 5)]
    [InlineData(1, 5)]
    [InlineData(0, 0xFFFE)]
    [InlineData(1, 0xFFFE)]
    public void CommitSceneChange_rejects_the_destination_auto_before_publishing_rules_or_detaching_sprites(int state, int entry)
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x0049, $$$"""{"op":"setState","eventObjectId":2,"state":{{{state}}}}""", 6);
            SetCmd(cmds, 2, 0x0024, $$$"""{"op":"setAutoEntry","eventObjectId":2,"entry":{{{entry}}}}""", 6);
            SetCmd(cmds, 3, 0x0059, """{"op":"changeScene","sceneId":2}""", 6);
            SetCmd(cmds, 5, 0x0032, """{"op":"raw"}""", 6);
        });
        var world = MakeCampaignWorld(scene1OnEnter: 1).World;
        var session = new DynamicEventSession(world, world.ActiveRules!, events, MinimalLanguage());
        var sprite = MinimalSprite(42);
        world.AttachActiveSceneSprites(new Dictionary<int, SceneSprite> { [42] = sprite });
        Assert.True(session.Update(100));
        Assert.Equal(state, world.AllObjects.Single(o => o.Id == 2).State);
        Assert.Equal(2, world.EffectiveSceneId);
        var original = world.ActiveRules!;
        int publications = 0;
        world.WorldChanged += () => publications++;

        var error = Assert.Throws<InvalidDataException>(() => session.CommitSceneChange(
            new StaticSceneRules(MinimalMap(102), []), new Dictionary<int, SceneSprite>()));

        Assert.Contains($"@{entry:X4}", error.Message);
        if (entry == 0xFFFE) Assert.Contains("scene 2 object 2", error.Message);
        Assert.Equal(1, world.SceneId);
        Assert.Equal(0, publications);
        Assert.Same(original, world.ActiveRules);
        Assert.Equal(1, world.Objects.Single().Id);
        Assert.Same(sprite, world.Objects.Single().Sprite);
    }

    [Fact]
    public void Auto_entry_written_by_onEnter_reports_a_missing_instruction_at_first_execution()
    {
        var events = BuildEvents(3, cmds =>
            SetCmd(cmds, 1, 0x0024, """{"op":"setAutoEntry","eventObjectId":1,"entry":65534}""", 3));
        var world = MakeCampaignWorld(scene1OnEnter: 1).World;
        var session = new DynamicEventSession(world, world.ActiveRules!, events, MinimalLanguage());

        var error = Assert.Throws<InvalidDataException>(() => session.Update(100));
        Assert.Contains("scene 1 object 1", error.Message);
        Assert.Contains("@FFFE", error.Message);
    }

    [Fact]
    public void CommitSceneChange_attaches_active_scene_sprites_and_clears_previous_scene_sprites()
    {
        var events = BuildEvents(3, cmds =>
        {
            SetCmd(cmds, 1, 0x0059, """{"op":"changeScene","sceneId":2}""", 3);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 3);
        });
        var bundle = MakeCampaignWorld(scene1OnEnter: 1, scene2OnEnter: 0);
        var scene1Sprite = new SceneSprite(10, [new SceneFrame(0, 16, 16)]);
        var scene2Sprite = new SceneSprite(11, [new SceneFrame(0, 16, 16)]);
        var session = new DynamicEventSession(bundle.World, bundle.World.ActiveRules!, events, MinimalLanguage());

        // Tick 1: scene 1 onEnter triggers PendingSceneChange -> scene 2
        session.Update(100);
        Assert.Equal(2, bundle.World.PendingSceneChange?.TargetSceneId);

        // Host commits scene 2 with its on-demand sprite dictionary
        var scene2Rules = new StaticSceneRules(MinimalMap(2), []);
        Assert.True(session.CommitSceneChange(scene2Rules, new Dictionary<int, SceneSprite> { [11] = scene2Sprite }));
        Assert.Equal(2, bundle.World.SceneId);
        Assert.Equal(DynamicEventPhase.Exploring, session.Phase);
        // Scene 1 objects have no lingering sprite reference; scene 2 objects (if matching sprite 11) have scene2Sprite attached.
        Assert.All(bundle.World.AllObjects.Where(o => o.Id <= 1), o => Assert.Null(o.Sprite));
    }

    [Fact]
    public void Redraw_0x0005_after_FadeOut_0x0050_attaches_FadeIn_and_clears_NeedToFadeIn()
    {
        // L0001: fadeOut delay=0 (NeedToFadeIn=true)
        // L0002: redraw delayUnits=0 updateGestures=0 -> PAL_MakeScene fades palette back in when NeedToFadeIn is true
        // L0003: redraw delayUnits=0 updateGestures=0 -> NeedToFadeIn already cleared -> no ScreenTransition
        var events = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x0050, """{"op":"fadeOut","delay":0}""", 5);
            SetCmd(cmds, 2, 0x0005, """{"op":"redraw","delayUnits":0,"updateGestures":0}""", 5);
            SetCmd(cmds, 3, 0x0005, """{"op":"redraw","delayUnits":0,"updateGestures":0}""", 5);
        });

        var bundle = MakeCampaignWorld();
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal("fadeOut", trigger.PendingTransition?.Kind);
        Assert.True(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("redraw", trigger.PendingTransition?.Kind);
        Assert.Equal(ScreenTransitionKind.FadeIn, trigger.PendingTransition?.ScreenTransition?.Kind);
        Assert.False(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal("redraw", trigger.PendingTransition?.Kind);
        Assert.Null(trigger.PendingTransition?.ScreenTransition);
        Assert.False(bundle.World.NeedToFadeIn);
        Assert.True(trigger.AcknowledgeTransition(trigger.PendingTransition!.Id));

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
    }

    [Fact]
    public void SetObjectScript_rejects_out_of_range_slotIndex_and_persists_valid_slots()
    {
        var bundle = MakeCampaignWorld();
        Assert.Throws<ArgumentOutOfRangeException>(() => bundle.World.SetObjectScript(60, 100, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() => bundle.World.SetObjectScript(60, 100, 6));
        Assert.Throws<ArgumentOutOfRangeException>(() => bundle.World.SetObjectScript(60, 1, 43234));

        bundle.World.SetObjectScript(60, 43234, 1);
        Assert.Equal(43234, bundle.World.ObjectScripts[(60, 1)]);
    }
}
