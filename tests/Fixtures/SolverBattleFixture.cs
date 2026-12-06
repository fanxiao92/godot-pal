using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Core.Dialogue;
using System.Text.Json.Nodes;

namespace Pal.BattleSolver.Tests;

internal static class SolverBattleFixture
{
    internal static (BattleSetup Setup, BattleDataRepository Data) UndeclaredEquipment()
    {
        var (setup, data) = Equipment();
        var roles = setup.State.Roles.Select(r => r with { Equipment = new int[6] }).ToArray();
        var equipment = BattleEquipmentState.FromSnapshot(setup.State.Equipment);
        equipment.SyncFromRoles(new(roles));
        equipment.SetEffectRegisterField(0, 6, 17, 77);
        return (setup with { State = setup.State with
            { Roles = roles, Equipment = equipment.Capture() with { Declared = false } } }, data);
    }

    internal static (BattleSetup Setup, BattleDataRepository Data) Equipment(TriggerEventCollection? overrideScripts = null,
        bool fullRoster = false, int readyScript = 0, int poisonScript = 0)
    {
        var (seed, _) = Create(1000, playerAttack: 20);
        var role = seed.State.Roles[0] with { Equipment = [0, 0, 0, 99, 0, 0] };
        var roles = fullRoster ? Enumerable.Range(0, 6).Select(id => role with
            { RoleId = id, Equipment = id == 0 ? role.Equipment : new int[6] }).ToArray() : new[] { role };
        var scripts = overrideScripts ?? Scripts(
            Command(1, 0x18, "equipItem", new() { ["equipPartWord"] = 14, ["itemId"] = 100 }),
            Command(2, 0x1A, "setPlayerStat", new() { ["field"] = 17, ["value"] = 35, ["roleOperand"] = 0 }),
            Command(3, 0x17, "setExtraAttr", new() { ["equipPartWord"] = 14, ["field"] = 19, ["value"] = 10 }),
            Command(4, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0005" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var content = new TriggerBattleContent(roles, roles.Select(r => new ClassicBattlePlayer(r.RoleId, 100, 100, 20, 0, 1000)).ToArray(),
            roles.ToDictionary(r => r.RoleId, _ => new ClassicBattleGrowthData(Enumerable.Repeat(100, 100).ToArray(), [])),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, 1000, 0, 0, 0, 1) { ReadyScript = readyScript }] },
            shopObjects: [new(100, 40, true, 0), new(101, 0, true, 0), new(102, 60, true, 0)],
            stores: [new(2, [100, 101, 102])], initialCash: 999, allowFullRoster: true);
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 103).Select(id => id switch
        {
            44 when poisonScript != 0 => new ObjectUnionRecord(id, ObjectUnionKind.Poison, Poison: new(1, 0, poisonScript, 0)),
            99 => new ObjectUnionRecord(id, ObjectUnionKind.Item, Item: new(0, 70, 0, 0, 0, 0, 2 | 64)),
            100 => new ObjectUnionRecord(id, ObjectUnionKind.Item, Item: new(0, 40, 0, 1, 0, 0, 2 | 64)),
            102 => new ObjectUnionRecord(id, ObjectUnionKind.Item, Item: new(0, 60, 0, 1, 0, 0, 2 | 128)),
            _ => new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)
        }).ToArray());
        var data = new BattleDataRepository(content, scripts, new DialogueLanguagePackage("zh-Hans", []), objects);
        var equipment = BattleEquipmentState.CreateEmpty();
        equipment.SyncFromRoles(new(roles));
        return (seed with { DataVersion = data.DataVersion, State = seed.State with
            { Roles = roles, Equipment = equipment.Capture() with { Declared = true }, Inventory = [new(100, 1, 0)] } }, data);
    }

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
