using System.Text.Json.Nodes;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class CombatScriptOpcodesTests
{
    private sealed class FixedRandom(int intVal = 0, float floatVal = 1f) : IBattleRandom
    {
        public int NextInclusive(int from, int to) => Math.Clamp(intVal, from, to);
        public float NextInclusive(float from, float to) => Math.Clamp(floatVal, from, to);
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("OK")])]);

    private static BattleRoleSnapshot MakeRole(int roleId, int hp = 100, int maxHp = 200, int mp = 50, int maxMp = 100,
        int attack = 40, int magicPower = 30, int defense = 20, int dex = 25, int flee = 15) =>
        new(roleId, 5, hp, maxHp, mp, maxMp,
            new BattleExperienceSnapshot(0, 5, 0),
            new Dictionary<string, BattleExperienceSnapshot>(),
            new int[6], new int[32], new int[9], 0,
            attack, magicPower, defense, dex, flee);

    private static DynamicEventWorld MakeWorld(RoleLiveState roles, IReadOnlyList<int> party) =>
        DynamicEventWorld.ForHost(
            new StaticSceneRules(new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]), []),
            new StaticLeader(320, 320, 0, 0, 0, 3,
                new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30)))),
            1, 0, 0, roles, party);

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
        var entries = JsonNode.Parse("""
            [{"id":"run","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]
            """)!.AsArray();
        var file = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "scene",
            ["entries"] = entries, ["commands"] = commands
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = count, ["byteLength"] = count * 8,
                ["sha256"] = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
            },
            ["files"] = new JsonArray("scene")
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["scene"] = file.ToJsonString() });
    }

    private static void SetCmd(JsonArray cmds, int index, int opcode, string bodyJson, int total)
    {
        var node = JsonNode.Parse(bodyJson)!.AsObject();
        node["label"] = $"L{index:D4}";
        node["next"] = index == total - 1 ? null : $"L{index + 1:D4}";
        node["source"] = JsonNode.Parse($$"""{"index":{{index}},"opcode":{{opcode}},"operands":[0,0,0]}""")!;
        cmds[index] = node;
    }

    private static ClassicBattlePlayer MakePlayer(int roleId = 0, int hp = 100, int maxHp = 200, int attack = 40, int defense = 20, int dex = 25) =>
        new(roleId, hp, maxHp, attack, defense, dex) { MagicPower = 30, FleeRate = 15 };

    private static ClassicBattleEnemy MakeEnemy(int id = 10, int hp = 100, int objId = 200, int level = 5,
        int collectValue = 0, int stealItem = 0, int stealCount = 0, int resSorcery = 0, int exp = 50, int cash = 30) =>
        new(id, level, hp, 20, 10, 15, 1)
        {
            ObjectId = objId,
            MaxHealth = hp,
            CollectValue = collectValue,
            StealItem = stealItem,
            StealItemCount = stealCount,
            ResistanceToSorcery = resSorcery,
            Experience = exp,
            Cash = cash
        };

    // -------------------------------------------------------------------------
    // Group 1: 0x0030 (upgraded to Full), 0x0031, 0x003A, 0x0068, 0x0089, 0x008A
    // -------------------------------------------------------------------------

    [Fact]
    public void Group1_boostStat_changeBattleSprite_enableAutoBattle_enemyTurnJump_setBattleResult()
    {
        // L0001: boostStat field=17 percent=50 roleOperand=0 (caller role 0 -> attack 40 * 50% = 20)
        // L0002: boostStat field=19 percent=25 roleOperand=2 (role 1 -> defense 20 * 25% = 5)
        // L0003: changeBattleSprite battleSprite=9 (caller role 0)
        // L0004: enableAutoBattle
        // L0005: enemyTurnJump -> L0007 (when IsEnemyMoving=true, skips L0006)
        // L0006: setMusic 99 (skipped)
        // L0007: setBattleResult result=3 (Won)
        var events = BuildEvents(9, cmds =>
        {
            SetCmd(cmds, 1, 0x0030, """{"op":"boostStat","field":17,"percent":50,"roleOperand":0}""", 9);
            SetCmd(cmds, 2, 0x0030, """{"op":"boostStat","field":19,"percent":25,"roleOperand":2}""", 9);
            SetCmd(cmds, 3, 0x0031, """{"op":"changeBattleSprite","battleSprite":9}""", 9);
            SetCmd(cmds, 4, 0x008A, """{"op":"enableAutoBattle"}""", 9);
            SetCmd(cmds, 5, 0x0068, """{"op":"enemyTurnJump","to":"L0007"}""", 9);
            SetCmd(cmds, 6, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 9);
            SetCmd(cmds, 7, 0x0089, """{"op":"setBattleResult","result":3}""", 9);
        });

        var roles = new RoleLiveState([MakeRole(0), MakeRole(1)]);
        var equip = BattleEquipmentState.CreateEmpty();
        var world = MakeWorld(roles, [0, 1]);
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(0), MakePlayer(1)], [MakeEnemy()]), new FixedRandom());
        battle.IsEnemyMoving = true;

        var session = new TriggerScriptSession(events, Language(), world,
            roleLiveState: roles, equipmentState: equip, random: new FixedRandom());
        session.RunBattleScript(1, 0, battle);

        Assert.Equal(20, battle.Current.Players[0].BoostAttack);
        Assert.Equal(5, battle.Current.Players[1].BoostDefense);
        Assert.Equal(20, equip.GetEffectRegisterField(0, BattleEquipmentState.SlotCount, 17));
        Assert.Equal(5, equip.GetEffectRegisterField(1, BattleEquipmentState.SlotCount, 19));
        Assert.Equal(9, battle.Current.Players[0].BattleSpriteOverride);
        Assert.Equal(9, equip.GetEffectRegisterField(0, BattleEquipmentState.SlotCount, 1));
        Assert.True(world.AutoBattle);
        Assert.True(battle.Current.AutoBattle);
        Assert.Null(session.Music); // L0006 skipped by 0x0068
        Assert.Equal(3, battle.Current.ScriptBattleResult);
        Assert.Equal(ClassicBattlePhase.Won, battle.Current.Phase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Standalone_nested_result_waits_for_the_outer_choice_before_committing(bool resume)
    {
        var events = BuildEvents(8, cmds =>
        {
            SetCmd(cmds, 1, 4, """{"op":"call","to":"L0005","eventObjectId":1}""", 8);
            SetCmd(cmds, 2, 10, """{"op":"confirmNoJump","to":"L0004"}""", 8);
            SetCmd(cmds, 3, 0x89, """{"op":"setBattleResult","result":1000}""", 8);
            SetCmd(cmds, 5, 0x89, """{"op":"setBattleResult","result":1}""", 8);
        });
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([MakePlayer()], [MakeEnemy()]), new FixedRandom());
        var session = new TriggerScriptSession(events, Language(), random: new FixedRandom());
        session.RunBattleScript(1, 0, battle);
        Assert.Equal(1, battle.Current.ScriptBattleResult);
        Assert.Null(battle.Completion);
        var choice = session.PendingConfirm!;
        Assert.True(session.AcknowledgeConfirm(choice.Id, resume));
        Assert.False(session.AcknowledgeConfirm(choice.Id, resume));
        Assert.Equal(resume ? 1000 : 1, battle.Current.ScriptBattleResult);
        if (resume)
        {
            Assert.Null(battle.Completion);
            battle.SelectAttack(0, 0);
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
            Assert.Equal(100, battle.Current.EnemyHp);
            Assert.Null(battle.Completion);
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(ClassicBattleSide.Player, battle.Current.LastAction!.Attacker);
            Assert.True(battle.Current.EnemyHp < 100);
        }
        else
        {
            Assert.Equal(ClassicBattlePhase.Lost, battle.Completion!.Outcome);
            Assert.Null(battle.Current.SelectingPlayerIndex);
            Assert.False(battle.ResolveNextAction());
            Assert.Throws<InvalidOperationException>(() => battle.SelectAttack(0, 0));
        }
    }

    [Fact]
    public void Group1_playerFlee_0x003A_escapes_normal_battle_and_jumps_on_boss()
    {
        var events = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x003A, """{"op":"playerFlee","to":"L0003"}""", 5);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 5);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":77,"mode":0}""", 5);
        });

        // Normal battle: escapes immediately, does not jump to L0003.
        var normalBattle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy()]), new FixedRandom(), isBossBattle: false);
        var s1 = new TriggerScriptSession(events, Language(), random: new FixedRandom());
        s1.RunBattleScript(1, 0, normalBattle);
        Assert.Equal(ClassicBattlePhase.Escaped, normalBattle.Current.Phase);
        Assert.Null(s1.Music);

        // Boss battle: cannot flee, jumps to L0003 and leaves phase Selecting.
        var bossBattle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy()]), new FixedRandom(), isBossBattle: true);
        var s2 = new TriggerScriptSession(events, Language(), random: new FixedRandom());
        s2.RunBattleScript(1, 0, bossBattle);
        Assert.Equal(ClassicBattlePhase.Selecting, bossBattle.Current.Phase);
        Assert.Equal(77, s2.Music?.MusicId);
    }

    // -------------------------------------------------------------------------
    // Group 2: 0x0021, 0x0039, 0x005B, 0x0060, 0x0064, 0x0033, 0x006A
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData(0, 4)]
    [InlineData(65531, 65535)]
    [InlineData(65532, 0)]
    public void Group2_damage_drain_halve_kill_hpAboveJump_collect_and_steal(int collected, int expected)
    {
        // L0001: inflictDamageToEnemy scope=0 damage=20 (slot 0: 100 -> 80)
        // L0002: inflictDamageToEnemy scope=1 damage=10 (slot 0: 80 -> 70, slot 1: 100 -> 90)
        // L0003: drainHpFromEnemy amount=30 (slot 0: 70 -> 40; moving player 0: 100 -> 130)
        // L0004: halveEnemyHp maxDamage=15 (slot 0: min(40/2+1=21, 15) = 15 -> 25)
        // L0005: enemyHpAboveJump percent=20 -> L0007 (25*100=2500 > 100*20=2000 -> JUMPS!)
        // L0006: setMusic 99 (skipped)
        // L0007: collectEnemyForItems -> L0010 (CollectValue=4 -> adds 4, no jump)
        // L0008: stealFromEnemy stealRate=10 (steals item 55 from slot 0)
        // L0009: killEnemy (slot 0: 25 -> 0, credits EXP 50 + Cash 30)
        var events = BuildEvents(11, cmds =>
        {
            SetCmd(cmds, 1, 0x0021, """{"op":"inflictDamageToEnemy","scope":0,"damage":20}""", 11);
            SetCmd(cmds, 2, 0x0021, """{"op":"inflictDamageToEnemy","scope":1,"damage":10}""", 11);
            SetCmd(cmds, 3, 0x0039, """{"op":"drainHpFromEnemy","amount":30}""", 11);
            SetCmd(cmds, 4, 0x005B, """{"op":"halveEnemyHp","maxDamage":15}""", 11);
            SetCmd(cmds, 5, 0x0064, """{"op":"enemyHpAboveJump","percent":20,"to":"L0007"}""", 11);
            SetCmd(cmds, 6, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 11);
            SetCmd(cmds, 7, 0x0033, """{"op":"collectEnemyForItems","to":"L0010"}""", 11);
            SetCmd(cmds, 8, 0x006A, """{"op":"stealFromEnemy","stealRate":10}""", 11);
            SetCmd(cmds, 9, 0x0060, """{"op":"killEnemy"}""", 11);
        });

        var roles = new RoleLiveState([MakeRole(0, hp: 100, maxHp: 200)]);
        var world = MakeWorld(roles, [0]);
        world.CollectValue = collected;
        var cash = new CashLiveState(100);
        var inv = new InventoryLiveState([]);
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(0, hp: 100, maxHp: 200)],
                [MakeEnemy(10, hp: 100, collectValue: 4, stealItem: 55, stealCount: 2, exp: 50, cash: 30),
                 MakeEnemy(11, hp: 100, objId: 201)]),
            new FixedRandom(intVal: 2));

        var session = new TriggerScriptSession(events, Language(), world,
            cashLiveState: cash, inventoryLiveState: inv, random: new FixedRandom(intVal: 2), roleLiveState: roles);
        session.RunBattleScript(1, 0, battle);

        Assert.Equal(0, battle.Current.Enemies[0].Hp);
        Assert.Equal(90, battle.Current.Enemies[1].Hp);
        Assert.Equal(130, battle.Current.Players[0].Hp);
        Assert.Equal(130, roles.Roles[0].Hp);
        Assert.Null(session.Music);
        Assert.Equal(expected, world.CollectValue);
        Assert.Equal(1, inv.GetAmount(55));
        Assert.Equal(1, battle.Current.Enemies[0].StealItemCount);
        Assert.True(battle.Current.LastStealResult?.Succeeded);
        Assert.Equal(50, battle.ExperienceGained);
        Assert.Equal(30, battle.CashGained);
    }

    [Fact]
    public void Group2_stealFromEnemy_coins_and_collect_zero_jumps()
    {
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x006A, """{"op":"stealFromEnemy","stealRate":0}""", 6); // rate 0 always succeeds
            SetCmd(cmds, 2, 0x0033, """{"op":"collectEnemyForItems","to":"L0004"}""", 6); // CollectValue=0 -> jump
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 6);
            SetCmd(cmds, 4, 0x0043, """{"op":"setMusic","musicId":42,"mode":0}""", 6);
        });

        var cash = new CashLiveState(100);
        // StealItem=0 (coins), StealItemCount=30, RandomLong(2,3) -> 2 => c = 15 stolen coins!
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy(10, hp: 100, collectValue: 0, stealItem: 0, stealCount: 30)]),
            new FixedRandom(intVal: 2));
        var session = new TriggerScriptSession(events, Language(), cashLiveState: cash, random: new FixedRandom(intVal: 2));
        session.RunBattleScript(1, 0, battle);

        Assert.Equal(115u, cash.Cash);
        Assert.Equal(15, battle.Current.Enemies[0].StealItemCount);
        Assert.Equal(15, battle.Current.LastStealResult?.StolenCash);
        Assert.Equal(42, session.Music?.MusicId);
    }

    // -------------------------------------------------------------------------
    // Group 3: 0x0028, 0x002A, 0x002E, 0x005E (including enemy poison script & resistance)
    // -------------------------------------------------------------------------

    [Fact]
    public void Group3_enemy_poison_and_status_respect_sorcery_resistance_and_run_enemy_poison_script()
    {
        // L0001: applyPoisonToEnemy scope=0 objectId=10 (res=3, rng=5 >= 3 -> succeeds & runs enemyScript at L0008!)
        // L0002: enemyLacksPoisonJump objectId=10 -> L0009 (has poison -> does NOT jump)
        // L0003: setStatusEnemy status=2 rounds=4 -> L0009 (res=3, rng=5 > 3 -> sets Sleep=4, does NOT jump)
        // L0004: curePoisonByObjectIdForEnemy scope=0 objectId=10
        // L0005: enemyLacksPoisonJump objectId=10 -> L0007 (cured -> JUMPS to L0007!)
        // L0006: setMusic 99 (skipped)
        // L0007: end keep
        // L0008: inflictDamageToEnemy scope=0 damage=7 (poison 10's enemyScript!) -> L0009 end keep
        var events = BuildEvents(10, cmds =>
        {
            SetCmd(cmds, 1, 0x0028, """{"op":"applyPoisonToEnemy","scope":0,"objectId":10}""", 10);
            SetCmd(cmds, 2, 0x005E, """{"op":"enemyLacksPoisonJump","objectId":10,"to":"L0009"}""", 10);
            SetCmd(cmds, 3, 0x002E, """{"op":"setStatusEnemy","status":2,"rounds":4,"to":"L0009"}""", 10);
            SetCmd(cmds, 4, 0x002A, """{"op":"curePoisonByObjectIdForEnemy","scope":0,"objectId":10}""", 10);
            SetCmd(cmds, 5, 0x005E, """{"op":"enemyLacksPoisonJump","objectId":10,"to":"L0007"}""", 10);
            SetCmd(cmds, 6, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 10);
            SetCmd(cmds, 7, 0x0000, """{"op":"end","mode":"keep"}""", 10);
            SetCmd(cmds, 8, 0x0021, """{"op":"inflictDamageToEnemy","scope":0,"damage":7}""", 10);
            SetCmd(cmds, 9, 0x0000, """{"op":"end","mode":"keep"}""", 10);
        });

        var records = new ObjectUnionRecord[210];
        for (int i = 0; i < records.Length; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        records[10] = new ObjectUnionRecord(10, ObjectUnionKind.Poison, Poison: new PoisonObjectInfo(2, 0, 0, 8));
        records[200] = new ObjectUnionRecord(200, ObjectUnionKind.Enemy, Enemy: new EnemyObjectInfo(10, 3, 0, 0, 0));
        var objTable = new RuntimeObjectUnionTable(records);

        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy(10, hp: 100, objId: 200)]),
            new FixedRandom(intVal: 5));
        var session = new TriggerScriptSession(events, Language(), random: new FixedRandom(intVal: 5), objectTable: objTable);
        session.RunBattleScript(1, 0, battle);

        Assert.Equal(93, battle.Current.Enemies[0].Hp); // poison enemyScript at L0008 dealt 7 dmg!
        Assert.Empty(battle.Current.Enemies[0].PoisonIds); // cured by 0x002A
        Assert.Equal(4, battle.Current.Enemies[0].Statuses[2]); // Sleep=4 set by 0x002E
        Assert.Null(session.Music); // L0006 skipped by 0x005E

        // Negative resistance case: rng=3 <= res=3 => 0x002E fails and jumps!
        var resistEvents = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x002E, """{"op":"setStatusEnemy","status":2,"rounds":4,"to":"L0003"}""", 5);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 5);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":55,"mode":0}""", 5);
        });
        var resistBattle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy(10, hp: 100, objId: 200)]),
            new FixedRandom(intVal: 3));
        var resistSession = new TriggerScriptSession(resistEvents, Language(), random: new FixedRandom(intVal: 3), objectTable: objTable);
        resistSession.RunBattleScript(1, 0, resistBattle);
        Assert.Empty(resistBattle.Current.Enemies[0].Statuses);
        Assert.Equal(55, resistSession.Music?.MusicId);
    }

    // -------------------------------------------------------------------------
    // Group 4: 0x0042, 0x0066, 0x0057, 0x0088, 0x0067
    // -------------------------------------------------------------------------

    [Theory]
    [InlineData("script")]
    [InlineData("attack")]
    [InlineData("attackAll")]
    public void Defeated_slots_are_not_targets_for_group_magic_poison_or_script_damage(string hit)
    {
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(1, attack: 200, dex: 200) with { AttackAll = hit == "attackAll" }],
                [MakeEnemy(10, hp: 1), MakeEnemy(11, hp: 3000)]), new FixedRandom(5));
        if (hit == "script") battle.KillEnemy(0);
        else
        {
            battle.SelectAttack(0, 0);
            Assert.True(battle.ResolveNextAction());
        }
        var defeated = battle.Current.Enemies[0];
        Assert.Equal(0, defeated.Hp);
        Assert.Equal(0, defeated.ObjectId);
        Assert.False(defeated.IsEmpty);
        Assert.Equal(10, defeated.Id);
        Assert.Equal(200, battle.Current.Enemies[1].ObjectId);

        var objects = new RuntimeObjectUnionTable([
            new(0, ObjectUnionKind.Undetermined), new(1, ObjectUnionKind.Magic, Magic: new(1, 0, 0, 0, 16))]);
        var spell = battle.SimulateMagic(-1, 1, 100, objects);
        Assert.Equal(new[] { 1 }, spell.DamageBySlot.Keys);
        battle.ApplyPoisonToEnemy(1, 0, 5);
        Assert.Empty(battle.Current.Enemies[0].PoisonIds);
        Assert.Equal(new[] { 5 }, battle.Current.Enemies[1].PoisonIds);
        int hp = battle.Current.Enemies[1].Hp;
        battle.InflictDamageToEnemy(1, 0, 7);
        Assert.Equal(hp - 7, battle.Current.Enemies[1].Hp);
        Assert.Equal(0, battle.Current.Enemies[0].Hp);
        Assert.Equal(50, battle.ExperienceGained);
        Assert.Equal(30, battle.CashGained);
    }

    [Fact]
    public void Group4_dynamic_magic_base_damage_simulateMagic_throwWeapon_and_enemyUseMagic()
    {
        // L0001: setMagicBaseDamageByMp magicId=30 mpMultiplier=0 (0->8; MP 50*8=400, MP->0)
        // L0002: setMagicBaseDamageByCash magicId=31 (cash 6000 -> spends 5000, cash->1000, baseDmg=2000)
        // L0003: simulateMagic magicId=30 baseDamage=100 enemyOperand=2 (targets slot 1!)
        // L0004: throwWeapon magicId=31 damageUnits=10 (caller slot 0; base=50 + 40*2 = 130)
        // L0005: enemyUseMagic magicId=30 magicRate=0 (slot 0: magic=30, rate=10)
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x0057, """{"op":"setMagicBaseDamageByMp","magicId":30,"mpMultiplier":0}""", 7);
            SetCmd(cmds, 2, 0x0088, """{"op":"setMagicBaseDamageByCash","magicId":31}""", 7);
            SetCmd(cmds, 3, 0x0042, """{"op":"simulateMagic","magicId":30,"baseDamage":100,"enemyOperand":2}""", 7);
            SetCmd(cmds, 4, 0x0066, """{"op":"throwWeapon","magicId":31,"damageUnits":10}""", 7);
            SetCmd(cmds, 5, 0x0067, """{"op":"enemyUseMagic","magicId":30,"magicRate":0}""", 7);
        });

        var records = new ObjectUnionRecord[40];
        for (int i = 0; i < records.Length; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        records[30] = new ObjectUnionRecord(30, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(5, 0, 0, 0, 0));
        records[31] = new ObjectUnionRecord(31, ObjectUnionKind.Magic, Magic: new MagicObjectInfo(6, 0, 0, 0, 0));
        var objTable = new RuntimeObjectUnionTable(records);
        var magicTable = new BattleMagicTable([new BattleMagicRecord(5, 0), new BattleMagicRecord(6, 0)]);

        var roles = new RoleLiveState([MakeRole(0, mp: 50)]);
        var cash = new CashLiveState(6000);
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(0, attack: 40)], [MakeEnemy(10, hp: 3000), MakeEnemy(11, hp: 3000, objId: 201)]),
            new FixedRandom(intVal: 2, floatVal: 10f));

        var session = new TriggerScriptSession(events, Language(), cashLiveState: cash, random: new FixedRandom(intVal: 2, floatVal: 10f),
            roleLiveState: roles, objectTable: objTable)
        {
            MagicTable = magicTable
        };
        session.RunBattleScript(1, 0, battle);

        Assert.Equal(0, roles.Roles[0].Mp);
        Assert.Equal(400, magicTable.GetOrCreate(5).BaseDamage);
        Assert.Equal(1000u, cash.Cash);
        Assert.Equal(2000, magicTable.GetOrCreate(6).BaseDamage);
        Assert.True(battle.Current.Enemies[1].Hp < 3000); // hit by simulateMagic (enemyOperand=2 -> slot 1)
        Assert.True(battle.Current.Enemies[0].Hp < 3000); // hit by throwWeapon (caller slot 0)
        Assert.Equal(30, battle.Current.Enemies[0].MagicId);
        Assert.Equal(10, battle.Current.Enemies[0].MagicRate); // 0 normalized to 10
    }

    // -------------------------------------------------------------------------
    // Group 5: 0x005C, 0x0069, 0x006B, 0x0091, 0x009C, 0x009E, 0x009F
    // -------------------------------------------------------------------------

    [Fact]
    public void Enemy_transform_replaces_stats_but_preserves_live_hp_status_poison_queue_and_script_cursors()
    {
        var calls = new List<int>();
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(1, hp: 200, defense: 200)],
                [MakeEnemy(hp: 500) with { TurnStartScript = 10, ReadyScript = 20 }]),
            new FixedRandom(5), runEnemyScript: (entry, _) => { calls.Add(entry); return entry + 1; });
        battle.SelectDefend(0);
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(new[] { 10, 20, 11 }, calls);
        battle.InflictDamageToEnemy(0, 0, 33);
        Assert.True(battle.TrySetEnemyStatus(0, (int)BattleStatus.Silence, 3));
        Assert.True(battle.AddEnemyPoison(0, 8, 31));
        Assert.True(battle.AddEnemyPoison(0, 9, 41));

        var events = BuildEvents(3, cmds =>
        {
            SetCmd(cmds, 1, 0x009F, """{"op":"enemyTransform","objectId":55}""", 3);
            SetCmd(cmds, 2, 0, """{"op":"end","mode":"keep"}""", 3);
        });
        var runner = new TriggerScriptSession(events, Language(), random: new FixedRandom())
        {
            EnemyTemplates = new BattleEnemyTemplateTable([MakeEnemy(55, hp: 200, stealItem: 12, stealCount: 2) with
            {
                MagicId = 7, MagicRate = 6, TurnStartScript = 60, ReadyScript = 70, Poisons = [99]
            }])
        };
        runner.RunBattleScript(1, 0, battle);
        var enemy = Assert.Single(battle.Current.Enemies);
        Assert.Equal((55, 55, 467), (enemy.Id, enemy.ObjectId, enemy.Hp));
        Assert.True(battle.IsEnemyHpAbovePercent(0, 100));
        Assert.Equal((7, 6, 12, 2), (enemy.MagicId, enemy.MagicRate, enemy.StealItem, enemy.StealItemCount));
        Assert.Equal(3, battle.GetEnemyStatus(0, BattleStatus.Silence));
        Assert.Equal(new[] { 8, 9 }, enemy.PoisonIds);

        battle.SelectDefend(0);
        Assert.True(battle.ResolveNextAction());
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(new[] { 10, 20, 11, 21, 31, 41, 12 }, calls);
        Assert.Equal(2, battle.GetEnemyStatus(0, BattleStatus.Silence));
    }

    [Fact]
    public void Group5_hiding_blowAway_notFirstOfKind_divide_summon_transform_and_enemyEscape()
    {
        // 1. Divide lone enemy (hp=100, copies=2 -> 3 enemies with (100+2)/3 = 34 HP each)
        var divEvents = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x009C, """{"op":"enemyDivide","copies":2,"failTarget":"L0003"}""", 5);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 5);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":99,"mode":0}""", 5);
        });
        var battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer()], [MakeEnemy(10, hp: 100, objId: 200)]), new FixedRandom());
        var divSession = new TriggerScriptSession(divEvents, Language(), random: new FixedRandom());
        divSession.RunBattleScript(1, 0, battle);
        Assert.Equal(3, battle.Current.Enemies.Count);
        Assert.All(battle.Current.Enemies, e => Assert.Equal(34, e.Hp));
        Assert.Null(divSession.Music);

        // 2. notFirstOfKindJump (0x0091): slot 0 falls through, slot 1 jumps!
        var kindEvents = BuildEvents(5, cmds =>
        {
            SetCmd(cmds, 1, 0x0091, """{"op":"notFirstOfKindJump","to":"L0003"}""", 5);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 5);
            SetCmd(cmds, 3, 0x0043, """{"op":"setMusic","musicId":88,"mode":0}""", 5);
        });
        var k0 = new TriggerScriptSession(kindEvents, Language(), random: new FixedRandom());
        k0.RunBattleScript(1, 0, battle);
        Assert.Null(k0.Music);
        var k1 = new TriggerScriptSession(kindEvents, Language(), random: new FixedRandom());
        k1.RunBattleScript(1, 1, battle);
        Assert.Equal(88, k1.Music?.MusicId);

        // 3. Kill slot 2, then summon (0x009E) enemy object 205 into the dead slot, and transform (0x009F) slot 1 into 205 keeping HP=34!
        var records = new ObjectUnionRecord[210];
        for (int i = 0; i < records.Length; i++) records[i] = new ObjectUnionRecord(i, ObjectUnionKind.Undetermined);
        records[205] = new ObjectUnionRecord(205, ObjectUnionKind.Enemy, Enemy: new EnemyObjectInfo(55, 0, 0, 0, 0));
        var objTable = new RuntimeObjectUnionTable(records);
        var templates = new BattleEnemyTemplateTable([MakeEnemy(55, hp: 500, objId: 205)]);

        battle.KillEnemy(2);
        var stEvents = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x009E, """{"op":"enemySummon","objectId":205,"count":1,"failTarget":"L0004"}""", 6);
            SetCmd(cmds, 2, 0x009F, """{"op":"enemyTransform","objectId":205}""", 6);
            SetCmd(cmds, 3, 0x006B, """{"op":"blowAwayEnemies","strength":-24}""", 6);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 6);
        });
        var stSession = new TriggerScriptSession(stEvents, Language(), random: new FixedRandom(), objectTable: objTable)
        {
            EnemyTemplates = templates
        };
        stSession.RunBattleScript(1, 1, battle);
        Assert.Equal(55, battle.Current.Enemies[2].Id);
        Assert.Equal(500, battle.Current.Enemies[2].Hp); // summoned with template HP
        Assert.Equal(55, battle.Current.Enemies[1].Id);
        Assert.Equal(34, battle.Current.Enemies[1].Hp); // transformed keeping its HP
        Assert.Equal(-24, battle.Current.BlowOffset);

        // 4. setBattleHidingTime (0x005C) hides party for 2 rounds, then enemyEscape (0x0069) terminates battle.
        var hideEvents = BuildEvents(4, cmds =>
        {
            SetCmd(cmds, 1, 0x005C, """{"op":"setBattleHidingTime","units":2}""", 4);
            SetCmd(cmds, 2, 0x0069, """{"op":"enemyEscape"}""", 4);
        });
        var hSession = new TriggerScriptSession(hideEvents, Language(), random: new FixedRandom());
        hSession.RunBattleScript(1, 0, battle);
        Assert.Equal(2, battle.Current.HidingTime);
        Assert.True(battle.Current.IsPartyHidden);
        Assert.Equal(0, battle.Current.ScriptBattleResult);
        Assert.Equal(ClassicBattlePhase.Won, battle.Current.Phase);
    }

    [Fact]
    public void Enemy_ready_and_turn_start_scripts_resume_at_the_opening_return_entry()
    {
        // ReadyScript at L0001: blowAwayEnemies 12, then end advance (returns L0003)
        // TurnStartScript at L0004: blowAwayEnemies 33, then end keep
        var events = BuildEvents(6, cmds =>
        {
            SetCmd(cmds, 1, 0x006B, """{"op":"blowAwayEnemies","strength":12}""", 6);
            SetCmd(cmds, 2, 0x0001, """{"op":"end","mode":"advance"}""", 6);
            SetCmd(cmds, 3, 0x0000, """{"op":"end","mode":"keep"}""", 6);
            SetCmd(cmds, 4, 0x006B, """{"op":"blowAwayEnemies","strength":33}""", 6);
            SetCmd(cmds, 5, 0x0000, """{"op":"end","mode":"keep"}""", 6);
        });

        var runner = new TriggerScriptSession(events, Language(), random: new FixedRandom());
        var entries = new List<int>();
        ClassicBattleSession? battle = null;
        battle = ClassicBattleSession.CreateWithCombatScripts(
            new([MakePlayer(0, hp: 200, maxHp: 200, attack: 10, dex: 50)],
                [MakeEnemy(10, hp: 500) with { ReadyScript = 1, TurnStartScript = 3 }]),
            new FixedRandom(intVal: 0),
            runEnemyScript: (addr, slot) =>
            {
                entries.Add(addr);
                return addr == 3 ? 4 : runner.RunBattleScript(addr, slot, battle!);
            });
        Assert.Equal(new[] { 3 }, entries);

        // Round 1: player defends, enemy runs ReadyScript (BlowOffset -> 12), then round end runs TurnStartScript (BlowOffset -> 33).
        battle.SelectDefend(0);
        Assert.True(battle.ResolveNextAction()); // player defend
        Assert.Equal(0, battle.Current.BlowOffset);
        Assert.True(battle.ResolveNextAction()); // enemy ready script + attack + round end turn-start script
        Assert.Equal(new[] { 3, 1, 4 }, entries);
        Assert.Equal(33, battle.Current.BlowOffset);
    }

    [Fact]
    public void Live_ClassicBattleLifecycleSession_runs_enemy_scripts_and_player_script_action_to_victory()
    {
        // L0001: enemy ReadyScript -> blowAwayEnemies 15 -> L0002 end keep
        // L0003: enemy TurnStartScript -> blowAwayEnemies 27 -> L0004 end keep
        // L0005: player throw/magic combat script -> killEnemy (slot 0) -> L0006 end keep
        var events = BuildEvents(7, cmds =>
        {
            SetCmd(cmds, 1, 0x006B, """{"op":"blowAwayEnemies","strength":15}""", 7);
            SetCmd(cmds, 2, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 3, 0x006B, """{"op":"blowAwayEnemies","strength":27}""", 7);
            SetCmd(cmds, 4, 0x0000, """{"op":"end","mode":"keep"}""", 7);
            SetCmd(cmds, 5, 0x0060, """{"op":"killEnemy"}""", 7);
            SetCmd(cmds, 6, 0x0000, """{"op":"end","mode":"keep"}""", 7);
        });

        var expTable = Enumerable.Range(0, 100).Select(i => i == 0 ? 0 : 1000).ToArray();
        var hidden = new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
        {
            ["health"] = new(0, 5, 0), ["magic"] = new(0, 5, 0), ["attack"] = new(0, 5, 0),
            ["magicPower"] = new(0, 5, 0), ["defense"] = new(0, 5, 0), ["dexterity"] = new(0, 5, 0), ["flee"] = new(0, 5, 0),
        };
        var role = new BattleRoleSnapshot(0, 5, 180, 200, 50, 100, new(0, 5, 0), hidden,
            new int[6], new int[32], new int[9], 0, 40, 30, 20, 50, 15);
        var player = new ClassicBattlePlayer(0, 180, 200, 40, 20, 50) { MagicPower = 30, FleeRate = 15 };
        var enemy = MakeEnemy(10, hp: 500, exp: 120, cash: 75) with { ReadyScript = 1, TurnStartScript = 3 };
        var growth = new Dictionary<int, ClassicBattleGrowthData> { [0] = new(expTable, []) };
        var cash = new CashLiveState(100);
        var scriptRunner = new TriggerScriptSession(events, Language(), random: new FixedRandom());

        var lifecycle = ClassicBattleLifecycleSession.CreateWithCombatScripts(
            [role], [player], [enemy], growth, new FixedRandom(intVal: 0),
            runEnemyScript: (combat, addr, slot) => scriptRunner.RunBattleScript(addr, slot, combat),
            cashLiveState: cash);

        // Round 1: player defends; enemy ReadyScript (BlowOffset=15) + TurnStartScript (BlowOffset=27) execute via lifecycle.
        Assert.Equal(27, lifecycle.Current.Combat.BlowOffset);
        lifecycle.SelectDefend(0);
        Assert.True(lifecycle.ResolveNextAction()); // player defend resets iBlow before action validation
        Assert.Equal(0, lifecycle.Current.Combat.BlowOffset);
        Assert.True(lifecycle.ResolveNextAction()); // enemy ready script + attack + round-end turn-start script
        Assert.Equal(27, lifecycle.Current.Combat.BlowOffset);
        Assert.Equal(ClassicBattlePhase.Selecting, lifecycle.Current.Combat.Phase);

        // Round 2: player commits a combat-script action (e.g. magic/item/throw) that executes L0005 (killEnemy) and settles Won.
        lifecycle.SelectScriptAction(0, 0, (combat, _, targetSlot) => scriptRunner.RunBattleScript(5, targetSlot, combat));
        Assert.True(lifecycle.ResolveNextAction());

        Assert.NotNull(lifecycle.Completion);
        Assert.Equal(ClassicBattlePhase.Won, lifecycle.Completion!.Outcome);
        Assert.Equal(120, lifecycle.Completion.ExperienceGranted);
        Assert.Equal(75, lifecycle.Completion.CashGranted);
        Assert.Equal(175u, cash.Cash);
    }
}
