using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Tests.E2E;
using Xunit;

namespace Pal.Core.UnitTests.Battle;

public sealed class BattleTacticsSimulationTests
{
    private sealed class SeededRandom(int seed) : IBattleRandom
    {
        private readonly Random _rng = new(seed);
        public int NextInclusive(int from, int to) => from >= to ? from : _rng.Next(from, to + 1);
        public float NextInclusive(float from, float to) => from >= to ? from : from + (float)_rng.NextDouble() * (to - from);
    }

    private static RuntimeObjectUnionTable BuildObjectTable(params ObjectUnionRecord[] entries)
    {
        int maxId = entries.Length == 0 ? 1 : entries.Max(e => e.ObjectId) + 1;
        var records = new ObjectUnionRecord[maxId];
        for (int i = 0; i < maxId; i++)
            records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        foreach (var entry in entries)
            records[entry.ObjectId] = entry;
        return new RuntimeObjectUnionTable(records);
    }

    private static ObjectUnionRecord MagicObj(int objId, int magicId, int scriptOnSuccess = 0, int flags = 10) =>
        new(objId, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(magicId, scriptOnSuccess, 0, 0, flags));

    private static BattleRoleSnapshot MakeRole(int roleId, int level, int hp, int maxHp, int mp, int maxMp,
        int attack, int magicPower, int defense, int dex, int flee) =>
        new(roleId, level, hp, maxHp, mp, maxMp,
            new BattleExperienceSnapshot(0, level, 0),
            new Dictionary<string, BattleExperienceSnapshot>(),
            new int[6], new int[32], new int[9], 0,
            attack, magicPower, defense, dex, flee);

    private static TriggerEventCollection BuildSupportScriptCollection()
    {
        var cmds = new JsonArray();
        void AddCmd(int idx, string op, int opcode, int op0, int op1, int op2, Action<JsonObject>? extra = null)
        {
            var obj = new JsonObject
            {
                ["label"] = $"L{idx:X4}",
                ["next"] = $"L{idx + 1:X4}",
                ["op"] = op,
                ["source"] = new JsonObject
                {
                    ["index"] = idx,
                    ["opcode"] = opcode,
                    ["operands"] = new JsonArray(op0, op1, op2)
                }
            };
            extra?.Invoke(obj);
            cmds.Add(obj);
        }

        AddCmd(0, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; });
        // 1: changeHp(+75) -> end (气疗术)
        AddCmd(1, "changeHp", 0x1B, 0, 75, 0, o => { o["scope"] = 0; o["amount"] = 75; });
        AddCmd(2, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; });
        // 3: changeHp(+150) -> end (观音咒)
        AddCmd(3, "changeHp", 0x1B, 0, 150, 0, o => { o["scope"] = 0; o["amount"] = 150; });
        AddCmd(4, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; });
        // 5: revivePlayer(1) -> end (还魂咒)
        AddCmd(5, "revivePlayer", 0x22, 0, 1, 0, o => { o["scope"] = 0; o["healthTenths"] = 1; });
        AddCmd(6, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; });
        // 7: setStatusPlayer(6, 7) -> end (金刚咒 - NOT heal)
        AddCmd(7, "setStatusPlayer", 0x2D, 6, 7, 0, o => { o["status"] = 6; o["rounds"] = 7; });
        AddCmd(8, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; });
        // 9: clearPlayerStatus(0) -> end (净衣咒 - NOT heal)
        AddCmd(9, "clearPlayerStatus", 0x2F, 0, 0, 0, o => { o["status"] = 0; });
        AddCmd(10, "end", 0x00, 0, 0, 0, o => { o["mode"] = "keep"; o["next"] = null; });

        var root = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF",
                ["chunk"] = 4,
                ["byteOrder"] = "little",
                ["instructionCount"] = cmds.Count,
                ["byteLength"] = cmds.Count * 8,
                ["sha256"] = new string('a', 64)
            },
            ["files"] = new JsonArray("shared")
        };
        var fileDoc = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "shared",
            ["entries"] = new JsonArray(),
            ["commands"] = cmds
        };
        return TriggerEventCollection.Parse(root.ToJsonString(), new Dictionary<string, string>
        {
            ["shared"] = fileDoc.ToJsonString()
        });
    }

    [Fact]
    public void Unsigned_negative_base_damage_is_never_selected_as_attack_magic()
    {
        var objTable = BuildObjectTable(
            MagicObj(303, magicId: 66),
            MagicObj(327, magicId: 8)
        );
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(magicNumber: 66, baseDamage: 64537, elemental: 7, costMp: 20, soundId: 169, type: (int)BattleMagicType.Normal),
            new BattleMagicRecord(magicNumber: 8, baseDamage: 70, elemental: 4, costMp: 8, soundId: 115, type: (int)BattleMagicType.Normal),
        ]);

        var decision = BattleTactics.SelectMagic(
            choices: [303, 327], currentMp: 200, needRevive: false, needHeal: false, livingEnemyCount: 3,
            unaffordableMagics: null, objTable: objTable, magicTable: magicTable, events: null);

        Assert.Equal(327, decision.ObjectId);
        Assert.Equal(1, decision.ChoiceIndex);
    }

    [Fact]
    public void Script_driven_heal_and_revive_classification_ignores_buff_and_cure_spells()
    {
        var events = BuildSupportScriptCollection();
        var objTable = BuildObjectTable(
            MagicObj(309, magicId: 39, scriptOnSuccess: 7, flags: 2),
            MagicObj(307, magicId: 31, scriptOnSuccess: 9, flags: 2),
            MagicObj(296, magicId: 33, scriptOnSuccess: 1, flags: 3),
            MagicObj(297, magicId: 35, scriptOnSuccess: 3, flags: 3),
            MagicObj(300, magicId: 36, scriptOnSuccess: 5, flags: 3)
        );
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(39, 0, costMp: 11, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(31, 0, costMp: 7, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(33, 0, costMp: 6, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(35, 0, costMp: 10, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(36, 0, costMp: 20, type: (int)BattleMagicType.ApplyToPlayer),
        ]);

        var healDecision = BattleTactics.SelectMagic(
            choices: [309, 307, 296, 297], currentMp: 100, needRevive: false, needHeal: true, livingEnemyCount: 3,
            unaffordableMagics: null, objTable: objTable, magicTable: magicTable, events: events);
        Assert.Equal(297, healDecision.ObjectId);
        Assert.True(healDecision.IsHeal);

        var reviveDecision = BattleTactics.SelectMagic(
            choices: [309, 307, 297, 300], currentMp: 100, needRevive: true, needHeal: true, livingEnemyCount: 3,
            unaffordableMagics: null, objTable: objTable, magicTable: magicTable, events: events);
        Assert.Equal(300, reviveDecision.ObjectId);
        Assert.True(reviveDecision.IsRevive);
    }

    [Fact]
    public void Team19_offline_simulation_wins_consistently_across_twenty_seeds()
    {
        var events = BuildSupportScriptCollection();
        var objTable = BuildObjectTable(
            MagicObj(296, magicId: 33, scriptOnSuccess: 1, flags: 3),
            MagicObj(297, magicId: 35, scriptOnSuccess: 3, flags: 3),
            MagicObj(303, magicId: 66, scriptOnSuccess: 0, flags: 10),
            MagicObj(307, magicId: 31, scriptOnSuccess: 9, flags: 2),
            MagicObj(309, magicId: 39, scriptOnSuccess: 7, flags: 2),
            MagicObj(327, magicId: 8, scriptOnSuccess: 0, flags: 10),
            MagicObj(345, magicId: 10, scriptOnSuccess: 0, flags: 10),
            MagicObj(338, magicId: 15, scriptOnSuccess: 0, flags: 26)
        );
        var magicTable = new BattleMagicTable([
            new BattleMagicRecord(33, 0, costMp: 6, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(35, 0, costMp: 10, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(66, 64537, costMp: 20, type: (int)BattleMagicType.Normal),
            new BattleMagicRecord(31, 0, costMp: 7, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(39, 0, costMp: 11, type: (int)BattleMagicType.ApplyToPlayer),
            new BattleMagicRecord(8, 70, elemental: 4, costMp: 8, type: (int)BattleMagicType.Normal),
            new BattleMagicRecord(10, 77, elemental: 0, costMp: 10, type: (int)BattleMagicType.Normal),
            new BattleMagicRecord(15, 44, elemental: 0, costMp: 5, type: (int)BattleMagicType.AttackAll),
        ]);

        int wins = 0;
        var lossSummaries = new List<string>();
        for (int seed = 1; seed <= 20; seed++)
        {
            var def = new ClassicBattleDefinition(
                Players:
                [
                    // Effective panels including C1 equipped gear (iron sword / armor / accessories)
                    new ClassicBattlePlayer(0, Hp: 177, MaxHp: 177, Attack: 65, Defense: 55, Dexterity: 38)
                    {
                        MagicPower = 38, Mp = 125, MaxMp = 125, Magics = [296, 345]
                    },
                    new ClassicBattlePlayer(1, Hp: 240, MaxHp: 240, Attack: 35, Defense: 48, Dexterity: 58)
                    {
                        MagicPower = 78, Mp = 240, MaxMp = 240, Magics = [303, 307, 309, 327, 297]
                    }
                ],
                Enemies:
                [
                    new ClassicBattleEnemy(495, Level: 2, Hp: 350, Attack: 0, Defense: 0, Dexterity: 0, PhysicalResistance: 2)
                    {
                        ElementalResistance = [4, 4, 4, 4, 4]
                    },
                    new ClassicBattleEnemy(485, Level: 4, Hp: 800, Attack: 8, Defense: 0, Dexterity: 0, PhysicalResistance: 3)
                    {
                        MagicId = 338, MagicRate = 4, DualMove = 1, ElementalResistance = [5, 5, 5, 5, 5]
                    },
                    new ClassicBattleEnemy(495, Level: 2, Hp: 350, Attack: 0, Defense: 0, Dexterity: 0, PhysicalResistance: 2)
                    {
                        ElementalResistance = [4, 4, 4, 4, 4]
                    }
                ]);

            var roles = new RoleLiveState([
                MakeRole(0, 3, 177, 177, 125, 125, 42, 31, 37, 33, 36),
                MakeRole(1, 5, 240, 240, 240, 240, 20, 64, 28, 55, 18)
            ]);
            var session = ClassicBattleSession.CreateWithCombatScripts(def, new SeededRandom(seed), isBossBattle: true);
            session.BindMagicContext(objTable, magicTable);
            session.BindCommandContext(
                runTriggerScript: (addr, caller) =>
                {
                    var (healAmt, _, isProtect, _) = events.SummarizeSupportScript(addr);
                    if (healAmt > 0 && roles.Roles.TryGetValue(caller, out var live) && live.Hp > 0)
                        roles.SetField(caller, 9, Math.Min(live.MaxHp, live.Hp + healAmt));
                    if (isProtect)
                        session.TrySetPlayerStatusByRole(caller, 6, 7);
                    return (addr, true);
                },
                roleLiveState: roles);

            int turnGuard = 0;
            while (session.Current.Phase is ClassicBattlePhase.Selecting or ClassicBattlePhase.Resolving && ++turnGuard < 100)
            {
                bool healedThisRound = false;
                while (session.Current.Phase == ClassicBattlePhase.Selecting)
                {
                    int sel = session.Current.SelectingPlayerIndex!.Value;
                    var players = session.Current.Players;
                    var enemies = session.Current.Enemies;
                    var choices = def.Players[sel].Magics;
                    bool anyDead = players.Any(p => p.Hp <= 0);
                    bool needHeal = BattleTactics.ShouldHeal(sel, players, enemies, healedThisRound);
                    bool needProtect = BattleTactics.ShouldCastProtect(players, enemies);
                    var decision = BattleTactics.SelectMagic(
                        choices, players[sel].Mp, anyDead, needHeal,
                        BattleTactics.CountLivingEnemies(enemies), null, objTable, magicTable, events, needProtect);
                    if (decision.ChoiceIndex >= 0)
                    {
                        if (decision.IsHeal || decision.IsRevive || decision.IsProtect)
                        {
                            int ally = BattleTactics.SelectAllyTarget(players, decision.IsRevive, decision.IsProtect);
                            session.SelectMagic(sel, decision.ObjectId, ally);
                            if (!decision.IsProtect && sel > 0) healedThisRound = true;
                        }
                        else
                        {
                            int enemy = BattleTactics.SelectLowestHpLivingEnemy(enemies);
                            session.SelectMagic(sel, decision.ObjectId, enemy);
                        }
                    }
                    else
                    {
                        int enemy = BattleTactics.SelectLowestHpLivingEnemy(enemies);
                        session.SelectAttack(sel, enemy);
                    }
                }
                while (session.Current.Phase == ClassicBattlePhase.Resolving)
                    session.ResolveNextAction();
            }

            if (session.Current.Phase == ClassicBattlePhase.Won)
                wins++;
            else if (lossSummaries.Count < 4)
            {
                string ps = string.Join(",", session.Current.Players.Select(p => $"{p.Hp}/{p.Mp}"));
                string es = string.Join(",", session.Current.Enemies.Select(e => e.Hp));
                lossSummaries.Add($"s{seed}:ph={session.Current.Phase},t={turnGuard},P[{ps}],E[{es}]");
            }
        }

        Assert.True(wins == 20, $"Expected 20 wins, got {wins}. Sample losses: {string.Join(" | ", lossSummaries)}");
    }

    [Fact]
    public void ShouldHeal_scales_with_max_hp_for_late_game_three_member_boss_battles()
    {
        var counts = new ClassicBattleCounts(0, 0);
        IReadOnlyList<ClassicBattlePlayerView> party =
        [
            new ClassicBattlePlayerView(0, 0, Hp: 720, counts, null) { MaxHp = 800, Mp = 300, MaxMp = 400 },
            new ClassicBattlePlayerView(1, 1, Hp: 320, counts, null) { MaxHp = 800, Mp = 450, MaxMp = 500 },
            new ClassicBattlePlayerView(2, 2, Hp: 760, counts, null) { MaxHp = 800, Mp = 260, MaxMp = 350 },
        ];
        IReadOnlyList<ClassicBattleEnemyView> boss =
        [
            new ClassicBattleEnemyView(0, 520, Hp: 3500)
        ];

        // Member 1 is at 320/800 (40% MaxHp) in a late-game boss fight; support (index 1 or 2) must heal!
        Assert.True(BattleTactics.ShouldHeal(selectingIndex: 2, party, boss, healedThisRound: false));
        // Primary DPS (index 0) does not stop attacking when only 1 member is injured
        Assert.False(BattleTactics.ShouldHeal(selectingIndex: 0, party, boss, healedThisRound: false));
    }

    [Fact]
    public void ShouldRestoreMp_triggers_only_for_low_mp_casters_in_sustained_boss_fights()
    {
        var counts = new ClassicBattleCounts(0, 0);
        IReadOnlyList<ClassicBattlePlayerView> party =
        [
            new ClassicBattlePlayerView(0, 0, Hp: 600, counts, null) { MaxHp = 700, Mp = 200, MaxMp = 300 },
            new ClassicBattlePlayerView(1, 1, Hp: 550, counts, null) { MaxHp = 700, Mp = 25, MaxMp = 400 },
        ];
        IReadOnlyList<ClassicBattleEnemyView> boss = [new ClassicBattleEnemyView(0, 520, Hp: 2500)];
        IReadOnlyList<ClassicBattleEnemyView> weakMob = [new ClassicBattleEnemyView(0, 495, Hp: 120)];

        Assert.False(BattleTactics.ShouldRestoreMp(0, party, boss));
        Assert.True(BattleTactics.ShouldRestoreMp(1, party, boss));
        Assert.False(BattleTactics.ShouldRestoreMp(1, party, weakMob));
    }
}
