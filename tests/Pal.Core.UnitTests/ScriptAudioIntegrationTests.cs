using System.Text.Json.Nodes;
using Pal.Core.Audio;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Save;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ScriptAudioIntegrationTests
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
            ["fileId"] = "audio",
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
            ["files"] = new JsonArray("audio")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["audio"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray commands, int index, int opcode, string bodyJson, int totalCount)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == totalCount - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        commands[index] = node;
    }

    private static NewGameWorldBundle CreateWorld()
    {
        var s = MinimalSprite(42);
        var objs = new[] { new SceneObject(1, 160, 112, 1, 0, 0, 42, 3, 0, 0, s) };
        var rules = new StaticSceneRules(MinimalMap(), objs);
        var bundle = DynamicEventWorld.CreateNewGame(new CampaignWorldDefinition(
            [new CampaignSceneDefinition(1, 101, 0, 0, 0, 1)],
            objs, Enumerable.Range(0, 6).Select(MakeRole).ToArray(), MinimalSprite(10), rules));
        bundle.World.EnteringScene = false;
        return bundle;
    }

    [Fact]
    public void All_five_audio_opcodes_are_marked_Full_in_trigger_and_auto_sessions()
    {
        int[] audioOpcodes = [0x0043, 0x0045, 0x0047, 0x0077, 0x00A3];
        foreach (int code in audioOpcodes)
        {
            Assert.True(TriggerScriptSession.SupportedOpcodes.TryGetValue(code, out var triggerCap));
            Assert.Equal(OpcodeSupportLevel.Full, triggerCap!.Level);
            Assert.True(DynamicEventSession.SupportedOpcodes.TryGetValue(code, out var autoCap));
            Assert.Equal(OpcodeSupportLevel.Full, autoCap!.Level);
        }
    }

    [Fact]
    public void Script_audio_opcodes_drive_world_audio_state_machine_and_sound_queue()
    {
        var events = BuildEvents(8, cmds =>
        {
            SetCmd(cmds, 1, 0x0043, """{"op":"setMusic","musicId":10,"mode":0}""", 8);
            SetCmd(cmds, 2, 0x0045, """{"op":"setBattleMusic","battleMusicId":35}""", 8);
            SetCmd(cmds, 3, 0x0047, """{"op":"playSound","soundId":128}""", 8);
            SetCmd(cmds, 4, 0x0043, """{"op":"setMusic","musicId":25,"mode":3}""", 8);
            SetCmd(cmds, 5, 0x0077, """{"op":"stopMusic","fadeUnits":1}""", 8);
            SetCmd(cmds, 6, 0x00A3, """{"op":"playCdMusic","track":4,"musicId":22}""", 8);
        });

        var bundle = CreateWorld();
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        Assert.Equal(35, bundle.World.Audio.BattleMusicId);
        // The CD fallback replaces the pending song, not the outgoing half of the 3s fade.
        Assert.Equal(22, bundle.World.Audio.PersistedMusic?.MusicId);
        Assert.Equal(22, bundle.World.Audio.PendingMusicId);
        Assert.True(bundle.World.Audio.PendingLoop);
        bundle.World.Audio.Advance(0.75);
        Assert.Equal(10, bundle.World.Audio.MusicId);
        Assert.Equal(AudioFadePhase.FadingOut, bundle.World.Audio.FadePhase);
        Assert.Equal(0.5, bundle.World.Audio.CurrentGain, precision: 6);

        bundle.World.Audio.Advance(0.75);
        Assert.Equal(22, bundle.World.Audio.MusicId);
        Assert.Null(bundle.World.Audio.PendingMusicId);
        Assert.Equal(AudioFadePhase.Idle, bundle.World.Audio.FadePhase);
        Assert.True(bundle.World.Audio.Loop);

        var sounds = bundle.World.Audio.DrainSounds();
        Assert.Single(sounds);
        Assert.Equal(128, sounds[0].SoundId);
        Assert.Equal(AudioSoundSource.Script, sounds[0].Source);
    }

    [Fact]
    public void StopMusic_via_script_drives_explicit_time_fade_out_to_silence()
    {
        var events = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x0043, """{"op":"setMusic","musicId":11,"mode":0}""", 4);
            SetCmd(cmds, 2, 0x0077, """{"op":"stopMusic","fadeUnits":0}""", 4);
        });

        var bundle = CreateWorld();
        var trigger = new TriggerScriptSession(events, MinimalLanguage(), bundle.World);
        trigger.StartAtAddress(1, 1);

        Assert.Equal(11, bundle.World.Audio.MusicId);
        Assert.Equal(AudioFadePhase.FadingOut, bundle.World.Audio.FadePhase);
        bundle.World.Audio.Advance(0.5);
        Assert.Equal(0.5, bundle.World.Audio.CurrentGain, precision: 6);
        bundle.World.Audio.Advance(0.5);
        Assert.Equal(0, bundle.World.Audio.MusicId);
        Assert.Equal(AudioFadePhase.Idle, bundle.World.Audio.FadePhase);
    }

    [Fact]
    public void Isolated_world_copy_clones_audio_state_independently()
    {
        var bundle = CreateWorld();
        bundle.World.Audio.ApplySetMusic(16, 0);
        bundle.World.Audio.ApplySetBattleMusic(40);
        bundle.World.Audio.PlaySound(77, AudioSoundSource.Script);

        var copy = bundle.World.CreateIsolatedCopy();
        copy.Audio.ApplySetMusic(99, 0);
        copy.Audio.DrainSounds();

        Assert.Equal(16, bundle.World.Audio.MusicId);
        Assert.Equal(40, bundle.World.Audio.BattleMusicId);
        Assert.Single(bundle.World.Audio.PendingSounds);
        Assert.Equal(99, copy.Audio.MusicId);
        Assert.Empty(copy.Audio.PendingSounds);
    }
}
