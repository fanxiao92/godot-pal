using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Core.Dialogue;
using System.Text.Json.Nodes;

namespace Pal.BattleSolver.Tests;

internal static class SolverBattleFixture
{
    internal static (BattleSetup Setup, BattleDataRepository Data) Create(int enemyHp = 1, int enemyAttack = 0,
        int playerAttack = 1000, bool boss = false, TriggerEventCollection? scripts = null,
        int readyScript = 0, int battleEndScript = 0, int roleHookScript = 0, int magicScript = 0, int turnStartScript = 0)
    {
        var role = new BattleRoleSnapshot(0, 2, 100, 100, 20, 20, new(0, 2, 0),
            new Dictionary<string, BattleExperienceSnapshot>
            {
                ["health"] = new(0, 2, 0), ["magic"] = new(0, 2, 0), ["attack"] = new(0, 2, 0),
                ["magicPower"] = new(0, 2, 0), ["defense"] = new(0, 2, 0),
                ["dexterity"] = new(0, 2, 0), ["flee"] = new(0, 2, 0)
            }, new int[6], new int[32], new int[9], 0, playerAttack, 0, 0, 1000, 999);
        if (magicScript != 0) role = role with { Magics = new[] { 40 }.Concat(new int[31]).ToArray() };
        var roles = roleHookScript == 0 ? new[] { role } : new[]
            { role with { CoveredByRoleId = 5 }, role with { RoleId = 5, CoveredByRoleId = 0 } };
        var content = new TriggerBattleContent(roles,
            roles.Select(r => new ClassicBattlePlayer(r.RoleId, 100, 100, playerAttack, 0, 1000)
                { FriendDeathScript = roleHookScript }).ToArray(),
            roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(Enumerable.Repeat(100, 100).ToArray(), [])),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, enemyHp, enemyAttack, 0, 0, 1)
                { ReadyScript = readyScript, BattleEndScript = battleEndScript, TurnStartScript = turnStartScript }] },
            magics: magicScript == 0 ? null : [new BattleMagicRecord(10, 1000)], allowFullRoster: true);
        var objects = magicScript == 0 ? null : new RuntimeObjectUnionTable(Enumerable.Range(0, 41)
            .Select(id => id == 40 ? new ObjectUnionRecord(id, ObjectUnionKind.Magic, Magic: new(10, magicScript, 0, 0, 10))
                : new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)).ToArray());
        var data = new BattleDataRepository(content, scripts, scripts is null ? null : new DialogueLanguagePackage("zh-Hans", []), objects);
        var state = new BattleStateSnapshot(roles.Select(r => r.RoleId).ToArray(), 0, roles, BattleEquipmentState.CreateEmpty().Capture(),
            roles.Select(r => new BattlePoisonRow(r.RoleId, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(), [], 123, [], [],
            new(0, 0, false, 0, 0, [], []));
        return (new(1, data.DataVersion, new(18, boss, 0, 20, null, 22, BattleSource.Story, BattleGoal.Win),
            0x12345678, state), data);
    }

    internal static JsonObject Command(int address, int opcode, string op, JsonObject fields)
    {
        fields["label"] = $"L{address:X4}";
        fields["op"] = op;
        fields["next"] = $"L{address + 1:X4}";
        fields["source"] = new JsonObject { ["index"] = address, ["opcode"] = opcode, ["operands"] = new JsonArray(0, 0, 0) };
        return fields;
    }

    internal static TriggerEventCollection Scripts(params JsonObject[] commands)
    {
        int count = Math.Max(10, commands.Max(c => c["source"]!["index"]!.GetValue<int>()) + 2);
        var all = new JsonArray();
        for (int i = 0; i < count; i++)
            all.Add(commands.FirstOrDefault(c => c["source"]!["index"]!.GetValue<int>() == i)
                ?? Command(i, 0, "end", new() { ["mode"] = "keep" }));
        all[count - 1]!["next"] = null;
        var index = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful",
            ["source"] = new JsonObject { ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = count, ["byteLength"] = count * 8, ["sha256"] = new string('a', 64) },
            ["files"] = new JsonArray("shared")
        };
        var file = new JsonObject { ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "shared",
            ["entries"] = new JsonArray(), ["commands"] = all };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["shared"] = file.ToJsonString() });
    }
}
