using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class BattleLoggingTests
{
    [Fact]
    public void ClassicBattleLifecycleSession_and_ClassicBattleSession_log_start_and_completion()
    {
        var loggerFactory = new FakeLoggerFactory();
        var (role, player, enemy, growth) = CreateOneShotKillFixture();
        using var random = OriginalBattleRandom.FromState(0x12345678);

        var lifecycle = new ClassicBattleLifecycleSession(
            role,
            player,
            enemy,
            growth,
            random,
            loggerFactory: loggerFactory);

        lifecycle.SelectAttack(0, 0);
        while (lifecycle.Completion is null && lifecycle.ResolveNextAction())
        {
        }

        Assert.NotNull(lifecycle.Completion);
        Assert.Equal(ClassicBattlePhase.Won, lifecycle.Completion!.Outcome);

        var lifecycleCategory = typeof(ClassicBattleLifecycleSession).FullName!;
        var combatCategory = typeof(ClassicBattleSession).FullName!;

        Assert.Contains(loggerFactory.Events, e =>
            e.Category == lifecycleCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleLifecycleStarted");
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == lifecycleCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleLifecycleCompleted"
            && Equals(e.Properties["Outcome"], ClassicBattlePhase.Won));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == combatCategory
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "ClassicBattleStarted");
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == combatCategory
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "ClassicBattleCompleted"
            && Equals(e.Properties["Outcome"], ClassicBattlePhase.Won));
    }

    [Fact]
    public void BattleSession_StartHeadless_logs_start_and_completion_and_forwards_logger()
    {
        var loggerFactory = new FakeLoggerFactory();
        var (role, player, enemy, growth) = CreateOneShotKillFixture();
        var content = new TriggerBattleContent(
            role,
            player,
            growth,
            new Dictionary<int, ClassicBattleEnemy> { [18] = enemy });
        var scripts = CreateStartBattleScripts(enemyTeamId: 18);
        var language = new DialogueLanguagePackage("zh-Hans", []);
        using var random = OriginalBattleRandom.FromState(0x12345678);

        var trigger = new TriggerScriptSession(scripts, language, content, random);
        trigger.StartAtAddress(1, 23);
        var request = Assert.IsType<TriggerBattleRequest>(trigger.PendingBattle);
        var repo = new BattleDataRepository(content, scripts, language);

        var session = BattleSession.StartHeadless(request.Setup, repo, loggerFactory: loggerFactory);
        session.SelectAttack(0, 0);
        while (session.Result is null)
        {
            if (session.PendingPause is { } pause)
                session.Acknowledge(pause.Sequence);
            else if (!session.Advance())
                break;
        }

        Assert.NotNull(session.Result);
        Assert.Equal(ClassicBattlePhase.Won, session.Result!.Outcome);

        var sessionCategory = typeof(BattleSession).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == sessionCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleSessionStarted"
            && Equals(e.Properties["EnemyTeamId"], 18));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == sessionCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleSessionCompleted"
            && Equals(e.Properties["Outcome"], ClassicBattlePhase.Won));
    }

    private static (BattleRoleSnapshot Role, ClassicBattlePlayer Player, ClassicBattleEnemy Enemy, ClassicBattleGrowthData Growth) CreateOneShotKillFixture()
    {
        var xp = new BattleExperienceSnapshot(0, 1, 0);
        var hidden = new ReadOnlyDictionary<string, BattleExperienceSnapshot>(
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
            {
                ["health"] = xp, ["magic"] = xp, ["attack"] = xp, ["magicPower"] = xp,
                ["defense"] = xp, ["dexterity"] = xp, ["flee"] = xp
            });
        var role = new BattleRoleSnapshot(
            0, 1, 100, 150, 50, 50, xp, hidden,
            new int[6], new int[32], new int[9], 0, 200, 20, 20, 100, 10);
        var player = new ClassicBattlePlayer(0, 100, 150, 200, 20, 100);
        var enemy = new ClassicBattleEnemy(7, 0, 1, 1, 1, 1, 1);
        var expTable = Enumerable.Range(0, 100).Select(i => i == 0 ? 0 : i * 100).ToArray();
        var growth = new ClassicBattleGrowthData(expTable, []);
        return (role, player, enemy, growth);
    }

    private static TriggerEventCollection CreateStartBattleScripts(int enemyTeamId)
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
                ["label"] = "L0001", ["op"] = "startBattle", ["enemyTeamId"] = enemyTeamId, ["isBoss"] = true,
                ["lossTarget"] = null, ["fleeTarget"] = null, ["next"] = "L0002",
                ["source"] = new JsonObject { ["index"] = 1, ["opcode"] = 7, ["operands"] = new JsonArray(enemyTeamId, 0, 0) }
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
                ["id"] = "battle",
                ["owner"] = new JsonObject { ["type"] = "eventObject", ["id"] = 23 },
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
