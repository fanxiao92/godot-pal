using System.Text.Json.Nodes;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ObservableStubOpcodesTests
{
    private static SceneSprite MinimalSprite(int spriteId = 1) =>
        new(spriteId, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

    private static SceneMap MinimalMap(int mapId = 101) =>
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
            ["fileId"] = "stubs",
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
            ["files"] = new JsonArray("stubs")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["stubs"] = file.ToJsonString() });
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
    public void Formerly_M8_ObservableStub_opcodes_are_now_upgraded_to_Full()
    {
        int[] upgradedOpcodes = [0x0045, 0x0047, 0x0077, 0x00A3, 0x0092];
        foreach (int code in upgradedOpcodes)
        {
            Assert.True(TriggerScriptSession.SupportedOpcodes.TryGetValue(code, out var triggerCap));
            Assert.Equal(OpcodeSupportLevel.Full, triggerCap!.Level);
            Assert.True(DynamicEventSession.SupportedOpcodes.TryGetValue(code, out var autoCap));
            Assert.Equal(OpcodeSupportLevel.Full, autoCap!.Level);
        }
    }

    [Fact]
    public void ObservableStub_opcodes_pass_through_explicit_state_and_events_without_silent_skip()
    {
        // L0001: 0x0045 setBattleMusic battleMusicId=35
        // L0002: 0x0047 playSound soundId=128
        // L0003: 0x0077 stopMusic fadeUnits=0 (2s)
        // L0004: 0x00A3 playCdMusic track=4, musicId=22
        // L0005: 0x0092 showMagicCastAnimation playerOperand=1
        // L0006: end keep
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0045, """{"op":"setBattleMusic","battleMusicId":35}""", 7);
            SetCmd(cmds, 2, 0x0047, """{"op":"playSound","soundId":128}""", 7);
            SetCmd(cmds, 3, 0x0077, """{"op":"stopMusic","fadeUnits":0}""", 7);
            SetCmd(cmds, 4, 0x00A3, """{"op":"playCdMusic","track":4,"musicId":22}""", 7);
            SetCmd(cmds, 5, 0x0092, """{"op":"showMagicCastAnimation","playerOperand":1}""", 7);
        });

        var s = MinimalSprite(42);
        var objs = new[] { new SceneObject(1, 160, 112, 1, 0, 0, 42, 3, 0, 0, s) };
        var rules = new StaticSceneRules(MinimalMap(), objs);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            [new CampaignSceneDefinition(1, 101, 0, 0, 0, 1)],
            objs, Enumerable.Range(0, 6).Select(MakeRole).ToArray(), MinimalSprite(10), rules));
        bundle.World.EnteringScene = false;

        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(35, bundle.World.BattleMusic);
        Assert.Equal(2, bundle.World.LastStopMusicRequest?.FadeSeconds);
        Assert.Equal(4, bundle.World.LastCdMusicRequest?.Track);
        Assert.Equal(22, bundle.World.LastCdMusicRequest?.FallbackMusicId);
        Assert.Equal(22, trigger.Music?.MusicId);

        var sounds = bundle.World.ConsumeSoundRequests();
        Assert.Single(sounds);
        Assert.Equal(128, sounds[0].SoundId);
        Assert.Empty(bundle.World.SoundRequests);

        // 0x0092 is strictly battle-gated (WIN95 script.c:2643): exploration is a pure no-op.
        var anims = bundle.World.ConsumeMagicCastAnimationRequests();
        Assert.Empty(anims);
        Assert.Empty(bundle.World.MagicCastAnimationRequests);
    }
}
