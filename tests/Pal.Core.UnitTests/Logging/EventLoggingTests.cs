using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class EventLoggingTests
{
    [Fact]
    public void DynamicEventWorld_and_Session_and_TriggerScriptSession_log_and_forward_loggerFactory()
    {
        var loggerFactory = new FakeLoggerFactory();
        var rules = new StaticSceneRules(
            new SceneMap(10, new uint[16384], [new SceneFrame(0, 32, 15)]),
            []);
        var leader = new StaticLeader(
            160, 112, 0, 0, 0, 3,
            new SceneSprite(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30))));

        var world = DynamicEventWorld.ForHost(rules, leader, sceneId: 1, onEnter: 0, onTeleport: 0, loggerFactory: loggerFactory);
        world.Audio.PlayMusic(musicId: 8, loop: true, fadeSeconds: 0.0);

        var scripts = CreateSetMusicScripts();
        var language = new DialogueLanguagePackage("zh-Hans", []);

        var session = new DynamicEventSession(world, rules, scripts, language, loggerFactory: loggerFactory);
        var trigger = session.CreateScriptSession();
        trigger.StartAtAddress(1, caller: 0);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);

        var worldCategory = typeof(DynamicEventWorld).FullName!;
        var sessionCategory = typeof(DynamicEventSession).FullName!;
        var triggerCategory = typeof(TriggerScriptSession).FullName!;
        var audioCategory = typeof(AudioStateMachine).FullName!;

        Assert.Contains(loggerFactory.Events, e =>
            e.Category == worldCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "WorldInitialized"
            && Equals(e.Properties["SceneId"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == audioCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "MusicTransition"
            && Equals(e.Properties["MusicId"], 8));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == sessionCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "DynamicEventSessionStarted"
            && Equals(e.Properties["SceneId"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == triggerCategory
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "ScriptStarted"
            && Equals(e.Properties["ScriptEntry"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == triggerCategory
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "ScriptCompleted"
            && Equals(e.Properties["ScriptEntry"], 1));
    }

    private static TriggerEventCollection CreateSetMusicScripts()
    {
        var commands = new JsonArray
        {
            new JsonObject
            {
                ["label"] = "L0000", ["op"] = "raw", ["next"] = "L0001",
                ["source"] = new JsonObject { ["index"] = 0, ["opcode"] = 134, ["operands"] = new JsonArray(0, 65535, 8) }
            },
            new JsonObject
            {
                ["label"] = "L0001", ["op"] = "setMusic", ["musicId"] = 3, ["mode"] = 0, ["next"] = "L0002",
                ["source"] = new JsonObject { ["index"] = 1, ["opcode"] = 67, ["operands"] = new JsonArray(3, 0, 0) }
            },
            new JsonObject
            {
                ["label"] = "L0002", ["op"] = "end", ["mode"] = "keep", ["next"] = null,
                ["source"] = new JsonObject { ["index"] = 2, ["opcode"] = 0, ["operands"] = new JsonArray(0, 0, 0) }
            }
        };
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "scene",
            ["entries"] = new JsonArray(new JsonObject
            {
                ["id"] = "music",
                ["owner"] = new JsonObject { ["type"] = "eventObject", ["id"] = 5 },
                ["slot"] = "wTriggerScript",
                ["kind"] = "trigger",
                ["target"] = "L0001",
                ["sourceAddress"] = 1
            }),
            ["commands"] = commands
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = 3, ["byteLength"] = 24, ["sha256"] = new string('a', 64)
            },
            ["files"] = new JsonArray("scene")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(),
            new Dictionary<string, string> { ["scene"] = file.ToJsonString() });
    }
}
