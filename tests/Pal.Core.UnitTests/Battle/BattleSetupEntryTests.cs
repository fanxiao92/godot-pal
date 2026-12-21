using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Exploration;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Core.Tests;

public sealed partial class BattleSetupEntryTests
{
    [Theory]
    [InlineData(null, false, BattleSource.Story, BattleGoal.Win)]
    [InlineData(null, true, BattleSource.Story, BattleGoal.ContinueGame)]
    [InlineData("story", false, BattleSource.Story, BattleGoal.Win)]
    [InlineData("encounter", false, BattleSource.Encounter, BattleGoal.WinOrEscape)]
    [InlineData("encounter", true, BattleSource.Encounter, BattleGoal.WinOrEscape)]
    public void Start_battle_source_metadata_reaches_the_accepted_setup_with_its_authoritative_default_goal(
        string? source, bool lossBranch, BattleSource expectedSource, BattleGoal expectedGoal)
    {
        var command = Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = false,
            ["lossTarget"] = lossBranch ? "L0003" : null, ["fleeTarget"] = "L0004" });
        if (source is not null) command["battleSource"] = source;
        var scripts = Scripts(command);
        var content = new TriggerBattleContent(Role(0), new(0, 100, 150, 40, 20, 100), Growth(),
            new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 100, 20, 20, 20, 1) });
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var trigger = new TriggerScriptSession(scripts, new DialogueLanguagePackage("zh-Hans", []), content, random);
        BattleConfiguration? published = null;
        trigger.BattleStarting += (_, configuration) => published = configuration;
        trigger.StartAtAddress(1, 23);
        var request = Assert.IsType<TriggerBattleRequest>(trigger.PendingBattle);
        var expected = new BattleConfiguration(18, false, 0, 2, lossBranch ? 3 : null, 4, expectedSource, expectedGoal);
        Assert.Equal(expected, published);
        Assert.Equal(expected, request.Setup.Configuration);
        Assert.Equal(expected, request.Session.Setup.Configuration);
        Assert.Equal(expected, BattleSetupJson.Deserialize(BattleSetupJson.Serialize(request.Setup)).Configuration);
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Theory]
    [InlineData("\"unknown\"")]
    [InlineData("null")]
    [InlineData("1")]
    public void Start_battle_source_metadata_rejects_unknown_or_non_string_values(string sourceJson)
    {
        var command = Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = false,
            ["lossTarget"] = null, ["fleeTarget"] = "L0004", ["battleSource"] = JsonNode.Parse(sourceJson) });
        Assert.Throws<InvalidDataException>(() => Scripts(command));
    }

    [Fact]
    public void Start_battle_publishes_its_configuration_before_the_existing_lifecycle_is_created()
    {
        var scripts = Scripts(Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = false,
            ["lossTarget"] = "L0003", ["fleeTarget"] = "L0004" }));
        var role = Role(0);
        var content = new TriggerBattleContent(role, new(0, 100, 150, 40, 20, 100), Growth(),
            new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 100, 20, 20, 20, 1) });
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var trigger = new TriggerScriptSession(scripts, new DialogueLanguagePackage("zh-Hans", []), content, random);
        BattleConfiguration? published = null;
        uint? observedRandom = null;
        trigger.BattleStarting += (owner, config) =>
        {
            Assert.Same(trigger, owner);
            Assert.Null(owner.PendingBattle);
            published = config;
            observedRandom = random.CurrentState;
        };
        trigger.StartAtAddress(1, 23);
        Assert.True(published is not null, "The real startBattle boundary must publish before constructing its existing lifecycle.");
        Assert.Equal(new BattleConfiguration(18, false, 0, 2, 3, 4, BattleSource.Story, BattleGoal.ContinueGame), published);
        Assert.Equal(0x12345678u, observedRandom);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, trigger.Phase);
        Assert.Equal(100, trigger.PendingBattle!.Session.Current.Players[0].Hp);
        Assert.Equal(100, trigger.PendingBattle.Session.Current.Enemies[0].Hp);
        Assert.Equal(ClassicBattlePhase.Selecting, trigger.PendingBattle.Session.Current.Phase);
    }

    [Fact]
    public void World_capture_reads_every_current_owner_without_drawing_entropy_or_retaining_shared_values()
    {
        var (seed, data, _) = Input();
        var roles = new RoleLiveState(seed.State.Roles);
        var content = new TriggerBattleContent(seed.State.Roles,
            seed.State.Roles.Select(r => new ClassicBattlePlayer(r.RoleId, r.Hp, r.MaxHp, r.Attack, r.Defense, r.Dexterity)).ToArray(),
            new Dictionary<int, ClassicBattleGrowthData> { [0] = Growth(), [5] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, 1, 0, 0, 0, 1)] }, allowFullRoster: true);
        var world = DynamicEventWorld.ForHost(new StaticSceneRules(new SceneMap(2, new uint[16384]),
            [new SceneObject(23, 300, 320, 1, 9, 0, 0, 0, 0, 0) { TriggerMode = 2, TriggerEntry = 4, AutoEntry = 5 }]),
            new StaticLeader(320, 336, 2, 7, 3, 3, new SceneSprite(17, [new SceneFrame(0, 20, 30)])), 6, 10, 11, roles, [0]);
        world.CollectValue = 12;
        world.AutoBattle = true;
        world.SetObjectScript(40, 0, 1);
        var equipment = BattleEquipmentState.FromSnapshot(seed.State.Equipment);
        var inventory = new InventoryLiveState(seed.State.Inventory!);
        var cash = new CashLiveState(123);
        var poisons = new PartyPoisonState([0], [seed.State.Poisons[0].Slots], new Dictionary<int, int> { [44] = 88 });
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var trigger = TriggerScriptSession.ForSharedRoles(Scripts(Command(1, 0, "end", new() { ["mode"] = "keep" })),
            new DialogueLanguagePackage("zh-Hans", []), content, random, roles, world,
            cashLiveState: cash, inventoryLiveState: inventory, equipmentState: equipment, partyPoisons: poisons,
            objectTable: new RuntimeObjectUnionTable(Enumerable.Range(0, 45).Select(id => id == 44
                ? new ObjectUnionRecord(id, ObjectUnionKind.Poison, Poison: new(1, 0, 0, 0))
                : new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)).ToArray()));
        trigger.MagicTable = new([new(10, 543)]);
        trigger.StartAtAddress(0, 23);
        BattleSetup? captured = null;
        Exception? rejected = Record.Exception(() => captured = trigger.CaptureBattleSetup(data.DataVersion, seed.Configuration));
        Assert.True(rejected is null, "Current world owners must export a complete independent battle setup.");
        Assert.Equal(0x12345678u, random.CurrentState);
        var copy = Assert.IsType<BattleSetup>(captured);
        Assert.Equal(0x12345678u, copy.RandomState);
        Assert.Equal(BattleSetupJson.Serialize(seed with { State = copy.State }), BattleSetupJson.Serialize(copy));
        Assert.Equal(2, copy.State.Roles.Count);
        Assert.Equal(987, copy.State.Roles.Single(r => r.RoleId == 5).Avatar);
        Assert.Equal(555, copy.State.Equipment.Registers.Single(r => r.RoleId == 5 && r.RegisterIndex == 6).Fields[74]);
        Assert.Equal(0, copy.State.Equipment.Registers.Single(r => r.RoleId == 5 && r.RegisterIndex == 6).AttackAll);
        Assert.Null(copy.State.Equipment.Registers.Single(r => r.RoleId == 5 && r.RegisterIndex == 6).CooperativeMagic);
        Assert.Equal(new PoisonSlot(44, 9), copy.State.Poisons[0].Slots[15]);
        Assert.Equal(new BattlePoisonLevel(44, 88), Assert.Single(copy.State.PoisonLevels));
        Assert.Equal(new InventorySlot(30, 4, 2), Assert.Single(copy.State.Inventory!));
        Assert.Equal(123u, copy.State.Cash);
        Assert.Equal(new BattleObjectScript(40, 1, 0), Assert.Single(copy.State.ObjectScripts));
        Assert.Equal(new BattleMagicDamage(10, 543), Assert.Single(copy.State.MagicDamage));
        Assert.Equal((6, 12, true, 23, 23), (copy.State.Script.EffectiveSceneId,
            copy.State.Script.CollectValue, copy.State.Script.AutoBattle, copy.State.Script.Caller, copy.State.Script.LastCaller));
        Assert.Null(copy.State.ExternalConditions);
        string frozen = BattleSetupJson.Serialize(copy);
        roles.IncreaseHpMp(5, 1, 1);
        world.SetObjectScript(40, 8, 1);
        world.CollectValue = 99;
        trigger.MagicTable.GetOrCreate(10).BaseDamage = 9;
        equipment.SetEffectRegisterField(5, 6, 74, 3);
        poisons.CureByKind(0, 44);
        Assert.Equal(frozen, BattleSetupJson.Serialize(copy));
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.True(copy.State.Script.AutoBattle);
        var started = BattleSession.StartHeadless(copy, data);
        Assert.True(started.Current.AutoBattle);
        Assert.Equal(ClassicBattlePhase.Resolving, started.Current.Phase);
        poisons.TryAddPoison(0, 44, 0, poisonLevel: 1);
        var unchanged = trigger.CaptureBattleSetup(data.DataVersion, seed.Configuration);
        Assert.True(unchanged.State.PoisonLevels.Count == 0, "World capture must omit unchanged fixed poison levels.");
    }

    [Fact]
    public void Existing_value_commands_reach_the_setup_entry_and_escape_keeps_its_branch_and_resources()
    {
        var (setup, data, _) = Input(enemy: new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { Experience = 80, Cash = 150 });
        setup = setup with { State = setup.State with
            { Roles = setup.State.Roles.Select(r => r.RoleId == 0 ? r with { FleeRate = 999 } : r).ToArray() } };
        BattleResult Play(BattleSession battle)
        {
            Exception? rejected = Record.Exception(() => { battle.Select(new(BattleCommandKind.Flee)); battle.Advance(); });
            Assert.True(rejected is null, "Existing battle commands must enter through the setup-only command seam.");
            var result = Assert.IsType<BattleResult>(battle.Result);
            Assert.Equal(ClassicBattlePhase.Escaped, result.Outcome);
            Assert.Equal(22, result.BranchAddress);
            Assert.Null(result.ScriptResultWord);
            Assert.Equal(100, result.State.Roles.Single(r => r.RoleId == 0).Hp);
            Assert.Equal(20, result.State.Roles.Single(r => r.RoleId == 0).Mp);
            Assert.Equal(123u, result.State.Cash);
            Assert.Equal(new InventorySlot(30, 4, 2), result.State.Inventory!.Single());
            Assert.Equal(0, result.CashGranted);
            Assert.Equal(0, result.ExperienceGranted);
            return result;
        }
        var original = Play(BattleSession.StartHeadless(setup, data));
        var offline = Play(BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), data.ExportJson()));
        Assert.Equal(original.EventHash, offline.EventHash);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(1)]
    [InlineData(65535)]
    [InlineData(0)]
    [InlineData(0, true)]
    [InlineData(null)]
    public void Friend_death_hook_returns_to_the_survivors_queued_defense_after_the_owned_receipt(
        int? resultWord, bool enemyEscape = false)
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            enemyEscape ? Command(2, 0x69, "enemyEscape", new()) :
            resultWord is int word ? Command(2, 0x89, "setBattleResult", new() { ["result"] = word })
                : Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1, enemy: new(7, 0, 1000, 1000, 0, 1000, 1));
        setup = setup with { State = setup.State with { PartyRoleIds = [0, 5],
            Roles = setup.State.Roles.Select(r => r with { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1,
                CoveredByRoleId = r.RoleId == 0 ? 5 : 0 }).ToArray(),
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        battle.SelectDefend(1);
        Assert.True(battle.Advance());
        Assert.Equal("roleHook", battle.PendingPause!.Kind);
        int receipt = battle.PendingPause.Sequence;
        Assert.True(battle.Acknowledge(receipt));
        Assert.False(battle.Acknowledge(receipt));
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.Null(battle.Result);
        Assert.Null(battle.Settlement);
        Assert.Equal(resultWord, battle.Current.ScriptBattleResult);
        Assert.Equal(130u, battle.State.Cash);
        Assert.Equal(enemyEscape ? 1 : 0, battle.Events.SelectMany(e => e.Sounds).Count(s => s.Kind == BattleSfxKind.EnemyEscape));
        Assert.Equal(new[] { 0, 100 }, battle.State.Roles.Select(r => r.Hp).Order());
        Assert.Equal(new[] { 0, 100 }, battle.Current.Players.Select(p => p.Hp).Order());
        Assert.Equal(1000, battle.Current.Enemies[0].Hp);
        int survivor = battle.Current.Players.Single(p => p.Hp > 0).PartyIndex;
        int defense = battle.Current.Players[survivor].Counts.Defense;
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        Assert.Equal(defense + 2, battle.Current.Players[survivor].Counts.Defense);
        var boundary = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.RoundBoundary, boundary.Category);
        Assert.True(battle.Acknowledge(boundary.Sequence));
        battle.SelectAttack(survivor, 0);
        Assert.Equal(2, battle.Current.Round);
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(65535)]
    public void Ready_script_uses_the_last_result_before_the_enemy_acts(int lastWord)
    {
        var scripts = Scripts(
            Command(1, 0x89, "setBattleResult", new() { ["result"] = 1 }),
            Command(2, 0x89, "setBattleResult", new() { ["result"] = lastWord }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, enemy: new ClassicBattleEnemy(7, 0, 1, 1, 0, 1, 1) { ReadyScript = 1 });
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        Assert.Equal(lastWord, battle.Current.ScriptBattleResult);
        if (lastWord == 1000)
        {
            Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
            Assert.Null(battle.Result);
            Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
            var boundary = Assert.IsType<BattlePause>(battle.PendingPause);
            Assert.Equal(BattlePauseCategory.RoundBoundary, boundary.Category);
            Assert.True(battle.Acknowledge(boundary.Sequence));
            battle.SelectAttack(0, 0);
            Assert.True(battle.Advance());
            Assert.Equal(2, battle.Current.Round);
            Assert.Equal(0, battle.Current.Enemies[0].Hp);
        }
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(lastWord, result.ScriptResultWord);
        Assert.Equal(lastWord switch { 1 => ClassicBattlePhase.Lost, 65535 => ClassicBattlePhase.Escaped,
            _ => ClassicBattlePhase.Won }, result.Outcome);
        Assert.Equal(lastWord switch { 1 => 21, 65535 => 22, _ => 20 }, result.BranchAddress);
        Assert.All(result.Events.Where(e => e.Script is not null), e => Assert.Equal(ClassicBattlePhase.Resolving, e.Combat.Phase));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Ready_script_keeps_its_result_private_across_a_nested_call_and_choice(bool resume)
    {
        var scripts = Scripts(
            Command(1, 4, "call", new() { ["to"] = "L0005", ["eventObjectId"] = 1 }),
            Command(2, 10, "confirmNoJump", new() { ["to"] = "L0004" }),
            Command(3, 0x89, "setBattleResult", new() { ["result"] = 1000 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(5, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, enemy: new ClassicBattleEnemy(7, 0, 1, 1, 0, 1, 1) { ReadyScript = 1 });
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        var choice = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal(BattlePauseCategory.Choice, choice.Category);
        Assert.Null(battle.Result);
        Assert.Null(battle.Settlement);
        Assert.False(battle.Advance());
        Assert.True(battle.SelectChoice(choice.Sequence, resume));
        Assert.False(battle.SelectChoice(choice.Sequence, resume));
        if (resume)
        {
            Assert.Null(battle.Result);
            Assert.Null(battle.Settlement);
            Assert.Equal(1000, battle.Current.ScriptBattleResult);
            Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
            Assert.Equal(BattlePauseCategory.RoundBoundary, battle.PendingPause!.Category);
        }
        else
        {
            Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
            Assert.Equal(3, battle.Result.ScriptResultWord);
            Assert.Equal(1, battle.Current.EnemyHp);
        }
    }

    [Theory]
    [InlineData("redraw", 5, 0, 60)]
    [InlineData("redraw", 5, 2, 120)]
    [InlineData("fadeOut", 0x50, 0, 1)]
    [InlineData("fadeOut", 0x50, 3, 3)]
    [InlineData("fadeIn", 0x51, 65535, 1)]
    [InlineData("sceneFade", 0x93, -2, -2)]
    [InlineData("fadeScene", 0x73, 1, 1)]
    [InlineData("fadeToScene", 0x9B, 0, 2)]
    [InlineData("toggleDayNightPalette", 0x80, 1, 0)]
    [InlineData("colorFade", 0x8C, 0, 1)]
    public void Presentation_transition_parameters_keep_their_original_scalar_meaning(string op, int opcode, int argument, int parameter)
    {
        JsonObject fields = op switch
        {
            "redraw" => new() { ["delayUnits"] = argument, ["updateGestures"] = 0 },
            "fadeOut" or "fadeIn" => new() { ["delay"] = argument },
            "sceneFade" => new() { ["step"] = argument },
            "fadeScene" => new() { ["speed"] = argument },
            "toggleDayNightPalette" => new() { ["paletteOnly"] = argument },
            "colorFade" => new() { ["color"] = 7, ["delay"] = argument, ["fromColor"] = 0 },
            _ => new()
        };
        var (setup, data, _) = Input(Scripts(Command(1, opcode, op, fields),
            Command(2, 0, "end", new() { ["mode"] = "keep" })), magicScript: 1);
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.PendingPause?.Transition?.Parameter == parameter,
            "Presentation transition parameters must retain their original scalar meaning.");
        Assert.Equal(op, battle.PendingPause!.Transition!.Kind);
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        Assert.Equal(123u, battle.Result.State.Cash);
    }

    [Fact]
    public void Script_effects_are_ordered_in_the_event_stream_and_report_the_invocation_result()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            Command(2, 0x88, "setMagicBaseDamageByCash", new() { ["magicId"] = 40 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.True(result.Events.Any(e => e.Script?.Op == "changeCash"),
            "Every battle script instruction must be observable in the deterministic event stream.");
        Assert.Equal(new[] { "changeCash", "setMagicBaseDamageByCash", "end" },
            result.Events.Where(e => e.Script is not null).Select(e => e.Script!.Op).ToArray());
        Assert.Equal(130u, result.Events.Single(e => e.Script?.Op == "setMagicBaseDamageByCash").State.Cash);
        Assert.Equal(52, result.Events.Single(e => e.Script?.Op == "end").State.MagicDamage.Single().BaseDamage);
        var invocation = Assert.Single(result.ScriptOutcomes);
        Assert.Equal(1, invocation.ScriptAddress);
        Assert.Equal(0, invocation.Caller);
        Assert.Equal(1, invocation.ReturnEntry);
        Assert.True(invocation.Success);
        Assert.Equal("combat", invocation.Context);
        Assert.Equal(0u, result.State.Cash);
        Assert.Equal(52, result.State.MagicDamage.Single().BaseDamage);
        Assert.Equal(123u, setup.State.Cash);
        Assert.Equal(543, setup.State.MagicDamage.Single().BaseDamage);
    }

    [Fact]
    public void Script_party_changes_update_scope_and_poison_owners_without_replacing_the_combat_roster()
    {
        var scripts = Scripts(
            Command(1, 0x75, "setParty", new() { ["roleId0"] = 6, ["roleId1"] = 0, ["roleId2"] = 0 }),
            Command(2, 0x79, "roleInPartyJump", new() { ["roleNameWord"] = 50, ["to"] = "L0004" }),
            Command(3, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0004" }),
            Command(4, 0x1B, "changeHp", new() { ["scope"] = 1, ["amount"] = 10 }),
            Command(5, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0006" }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        setup = setup with { State = setup.State with
            { Roles = setup.State.Roles.Select(r => r with { NameWord = r.RoleId == 0 ? 10 : 50 }).ToArray() } };
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => { battle.Advance(); });
        Assert.True(rejected is null, "Script party changes must execute against private world values.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(new[] { 5 }, result.State.PartyRoleIds);
        Assert.Equal(5, result.State.LeaderRoleId);
        Assert.Equal(0, Assert.Single(result.Events.Last().Combat.Players).RoleId);
        Assert.Equal(130u, result.State.Cash);
        Assert.Equal(86, result.State.Roles.Single(r => r.RoleId == 5).Hp);
        Assert.Equal(125, result.State.Roles.Single(r => r.RoleId == 0).Hp);
        var poison = Assert.Single(result.State.Poisons);
        Assert.Equal(5, poison.RoleId);
        Assert.All(poison.Slots, slot => Assert.Equal(new PoisonSlot(0, 0), slot));
        Assert.Equal(0, result.State.Equipment.Registers.Single(r => r.RoleId == 5 && r.RegisterIndex == 6).Fields.GetValueOrDefault(74));
        Assert.Equal(new[] { 0 }, setup.State.PartyRoleIds);
        Assert.Equal(new PoisonSlot(44, 9), setup.State.Poisons[0].Slots[15]);
        Assert.Equal(76, setup.State.Roles.Single(r => r.RoleId == 5).Hp);
    }

    [Fact]
    public void Script_setParty_rejects_an_invalid_suffix_before_committing_a_world_effect()
    {
        var scripts = Scripts(
            Command(1, 0x75, "setParty", new() { ["roleId0"] = 6, ["roleId1"] = 0, ["roleId2"] = 7 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.Throws<InvalidDataException>(() => { battle.Advance(); });
        Assert.Null(battle.Result);
        Assert.Equal([0], setup.State.PartyRoleIds);
        Assert.Equal(new PoisonSlot(44, 9), setup.State.Poisons[0].Slots[15]);
    }

    [Fact]
    public void Script_setParty_deduplicates_repeated_role_slots_preserving_order()
    {
        var scripts = Scripts(
            Command(1, 0x75, "setParty", new() { ["roleId0"] = 1, ["roleId1"] = 6, ["roleId2"] = 1 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => battle.Advance());
        Assert.Null(rejected);
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(new[] { 0, 5 }, result.State.PartyRoleIds);
        Assert.Equal(new[] { 0, 5 }, result.State.Poisons.Select(p => p.RoleId));
    }

    [Fact]
    public void Battle_dialogue_waits_for_receipt_and_keeps_clear_parts_and_delayed_replay_deterministic()
    {
        var scripts = Scripts(
            Command(1, 0xFFFF, "showDialog", new() { ["messageId"] = 61, ["descriptionLineWord"] = 0 }),
            Command(2, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0003" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var language = new DialogueLanguagePackage("zh-Hans",
            [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A"), DialogueMessagePart.Clear, DialogueMessagePart.FromText("B")])]);
        var (setup, data, _) = Input(scripts, magicScript: 1, language: language);
        BattleResult Play(BattleSession battle, bool delay)
        {
            battle.SelectMagic(0, 40, 0);
            Exception? rejected = Record.Exception(() => { battle.Advance(); });
            Assert.True(rejected is null, "Battle dialogue must expose a receipt instead of rejecting the setup.");
            Assert.Equal("display", battle.PendingPause?.Kind);
            Assert.Equal(1, battle.PendingPause!.ScriptAddress);
            var display = Assert.IsType<BattleDialoguePresentation>(battle.PendingPause.Dialogue);
            Assert.Equal(3, display.Content.Parts.Count);
            Assert.True(display.Content.Parts[1].IsClear);
            Assert.Equal("AB", string.Concat(display.Content.Parts.Select(p => p.Text)));
            Assert.Equal(123u, battle.State.Cash);
            if (delay) for (int i = 0; i < 5; i++) Assert.False(battle.Advance());
            Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
            Assert.Null(battle.PendingPause);
            var result = Assert.IsType<BattleResult>(battle.Result);
            Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
            Assert.Equal(130u, result.State.Cash);
            Assert.Single(result.Events.Where(e => e.Pause?.Kind == "display"));
            return result;
        }
        var delayed = Play(BattleSession.StartPresented(setup, data), true);
        var immediate = Play(BattleSession.FromJsonPresented(BattleSetupJson.Serialize(setup), data.ExportJson()), false);
        Assert.Equal(delayed.EventHash, immediate.EventHash);
        Assert.Equal(JsonSerializer.Serialize(delayed), JsonSerializer.Serialize(immediate));
    }

    [Theory]
    [InlineData("zero-facing", 0)]
    [InlineData("inactive-zone", 0)]
    [InlineData("scene", 0)]
    [InlineData("scene", 301)]
    [InlineData("scene", 6)]
    [InlineData("scene", 7)]
    public void World_noop_and_ignored_scene_branches_preserve_their_read_after_write_values(string scenario, int target)
    {
        var commands = scenario switch
        {
            "zero-facing" => new[]
            {
                Command(1, 0x16, "setObjectFacing", new() { ["eventObjectId"] = 0, ["direction"] = 2, ["frame"] = 9 }),
                Command(2, 0, "end", new() { ["mode"] = "keep" })
            },
            "inactive-zone" => new[]
            {
                Command(1, 0x83, "objectOutOfZoneJump", new() { ["eventObjectId"] = 23, ["zoneUnits"] = 1, ["to"] = "L0003" }),
                Command(2, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0003" }),
                Command(3, 0, "end", new() { ["mode"] = "keep" })
            },
            _ => new[]
            {
                Command(1, 0x59, "changeScene", new() { ["sceneId"] = target }),
                Command(2, 0x95, "sceneMatchJump", new() { ["sceneId"] = target == 7 ? 7 : 6, ["to"] = "L0004" }),
                Command(3, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0004" }),
                Command(4, 0, "end", new() { ["mode"] = "keep" })
            }
        };
        var (setup, data, _) = Input(Scripts(commands), magicScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => { battle.Advance(); });
        Assert.True(rejected is null, "Zero-facing and inactive-target branches must not require a caller object.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.True(result.State.Cash == 123, "Ignored scene changes must preserve later scene branches.");
        Assert.Equal(target == 7 ? 7 : 6, result.State.Script.EffectiveSceneId);
    }

    [Fact]
    public void Scripted_battle_entry_keeps_live_vitals_above_the_current_maxima()
    {
        var (setup, data, _) = Input();
        var roles = new RoleLiveState(setup.State.Roles);
        roles.SetField(0, 9, 151);
        roles.SetField(0, 10, 51);
        setup = setup with { State = setup.State with { Roles = roles.Roles.Values.ToArray() } };

        var battle = BattleSession.StartHeadless(setup, data);

        var player = Assert.Single(battle.Current.Players);
        Assert.Equal((151, 150, 51, 50), (player.Hp, player.MaxHp, player.Mp, player.MaxMp));
    }

    [Fact]
    public void Restored_weapon_sound_reaches_combat_and_script_changes_survive_settlement()
    {
        var scripts = Scripts(
            Command(1, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 1, ["field"] = 74, ["value"] = 59 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1);
        var roles = new RoleLiveState(setup.State.Roles);
        roles.SetField(0, 70, 47);
        setup = setup with { State = setup.State with { Roles = roles.Roles.Values.ToArray() } };
        var battle = BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), data.ExportJson());
        battle.SelectAttack(0, 0);
        battle.Advance();

        var settled = new RoleLiveState(Assert.IsType<BattleResult>(battle.Result).State.Roles);
        Assert.Contains(battle.Events.SelectMany(e => e.Sounds),
            sound => sound.Kind == BattleSfxKind.PlayerWeapon && sound.SoundId == 47);
        Assert.Equal(47, settled.GetField(0, 70));
        Assert.Equal(59, settled.GetField(0, 74));
    }

    [Fact]
    public void Collect_enemy_wraps_the_setup_word_without_a_world()
    {
        var scripts = Scripts(
            Command(1, 0x33, "collectEnemyForItems", new() { ["to"] = "L0002" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1,
            enemy: new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { CollectValue = 65535 });
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        battle.Advance();

        Assert.Equal(11, Assert.IsType<BattleResult>(battle.Result).State.Script.CollectValue);
        Assert.Equal(12, setup.State.Script.CollectValue);
    }

    [Fact]
    public void Collected_value_and_versioned_store_zero_execute_without_a_world()
    {
        var scripts = Scripts(
            Command(1, 0x34, "transformCollectedEnemies", new() { ["to"] = "L0003" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0004" }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1, storeZeroItems: Enumerable.Range(100, 9).ToArray());
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => { battle.Advance(); });
        Assert.True(rejected is null, "Captured collect value and versioned store zero must execute without a world.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(123u, result.State.Cash);
        Assert.Equal(4, result.State.Script.CollectValue);
        Assert.Contains(new InventorySlot(107, 1, 0), result.State.Inventory!);
        Assert.Equal(12, setup.State.Script.CollectValue);
        var offline = BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), data.ExportJson());
        offline.SelectMagic(0, 40, 0);
        Assert.True(offline.Advance());
        Assert.Equal(result.EventHash, offline.Result!.EventHash);
    }

    [Fact]
    public void Transformed_enemy_retains_its_original_current_end_entry_before_recovery()
    {
        var scripts = Scripts(
            Command(1, 0x9F, "enemyTransform", new() { ["objectId"] = 43 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0005" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }),
            Command(6, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0007" }),
            Command(7, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1, enemyObjectScript: 4);
        setup = setup with { State = setup.State with { MagicDamage = [new(10, 0)],
            ObjectScripts = [new(40, 1, 0), new(7, 0, 0), new(7, 1, 6), new(7, 2, 0),
                new(43, 0, 0), new(43, 1, 4), new(43, 2, 0)] } };
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        battle.AcknowledgeRoundBoundary();
        Assert.Equal(43, battle.Current.Enemies[0].ObjectId);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Equal(0, battle.Current.Enemies[0].ObjectId);
        Assert.True(battle.PendingPause?.Kind == "battleEnd", "Transformed enemy end entry must pause before settlement.");
        Assert.Equal(6, battle.PendingPause!.ScriptAddress);
        Assert.Equal(123u, battle.State.Cash);
        Assert.Null(battle.Result);
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        Assert.Equal(130u, battle.Result.State.Cash);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Current_enemy_script_zero_entries_survive_initialization_and_transform(bool transform)
    {
        var commands = new List<JsonObject>
        {
            transform ? Command(1, 0x9F, "enemyTransform", new() { ["objectId"] = 43 })
                : Command(1, 0x78, "noop", new()),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0005" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" })
        };
        var (setup, data, _) = Input(Scripts(commands.ToArray()), magicScript: 1, enemyObjectScript: 4);
        setup = setup with { State = setup.State with
        {
            MagicDamage = [new(10, 0)],
            ObjectScripts = [new(40, 1, 0), new(7, 0, 0), new(7, 1, 0), new(7, 2, 0),
                new(43, 0, 4), new(43, 1, 4), new(43, 2, 4)]
        } };
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        battle.AcknowledgeRoundBoundary();
        Assert.Equal(123u, battle.State.Cash);
        if (transform) Assert.Equal(43, battle.Current.Enemies[0].ObjectId);
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Null(battle.PendingPause);
        Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        Assert.Equal(123u, battle.Result.State.Cash);
    }

    [Fact]
    public void Enemy_poison_script_zero_override_is_consumed_instead_of_the_fixed_entry()
    {
        var scripts = Scripts(
            Command(1, 0x28, "applyPoisonToEnemy", new() { ["scope"] = 0, ["objectId"] = 44 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0005" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1, poisonEnemyScript: 4);
        setup = setup with { State = setup.State with { ObjectScripts = [new(40, 1, 0), new(44, 2, 0)] } };
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(123u, result.State.Cash);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Contains(44, result.Events.Last().Combat.Enemies[0].PoisonIds);
        Assert.Contains(new BattleObjectScript(44, 2, 0), result.State.ObjectScripts);
    }

    [Fact]
    public void Offline_json_entry_resolves_a_verified_content_package_and_rejects_missing_or_changed_versions()
    {
        var (setup, data, fixedMagic) = Input();
        setup = setup with { State = setup.State with { MagicDamage = [] } };
        fixedMagic.BaseDamage = 999;
        string package = data.ExportJson();
        Assert.StartsWith("{", package);
        Assert.StartsWith("sha256:", data.DataVersion);
        Assert.Equal(data.DataVersion, setup.DataVersion);
        var original = BattleSession.StartHeadless(setup, data);
        var offline = BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), package);
        foreach (var session in new[] { original, offline })
        {
            session.SelectAttack(0, 0);
            Assert.True(session.Advance());
            Assert.Equal(100, Assert.Single(session.Result!.State.MagicDamage).BaseDamage);
        }
        Assert.Equal(original.Result!.EventHash, offline.Result!.EventHash);
        Assert.Equal(JsonSerializer.Serialize(original.Result), JsonSerializer.Serialize(offline.Result));
        string changed = package.Replace("\"baseDamage\":100", "\"baseDamage\":101", StringComparison.Ordinal);
        Assert.NotEqual(package, changed);
        var hashError = Assert.Throws<InvalidDataException>(() =>
            BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), changed));
        Assert.Contains("content hash mismatch", hashError.Message);
        var missing = setup with { DataVersion = setup.DataVersion + "-missing" };
        Assert.Contains("Unknown battle data version", Assert.Throws<InvalidDataException>(() =>
            BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(missing), package)).Message);
        Assert.Contains("Battle data package", Assert.Throws<InvalidDataException>(() =>
            BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), "{}")).Message);
    }

    [Fact]
    public void Hook_receipt_retains_a_dead_queued_slot_without_a_new_strike()
    {
        var scripts = Scripts(Command(1, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1,
            enemy: new(7, 0, 1000, 1000, 1000, 100, 1));
        var first = setup.State.Roles.Single(r => r.RoleId == 0) with
            { Hp = 150, Attack = 1, Defense = 1000, Dexterity = 999, CoveredByRoleId = 5 };
        var second = setup.State.Roles.Single(r => r.RoleId == 5) with
            { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1, CoveredByRoleId = 0 };
        setup = setup with { RandomState = 1, State = setup.State with { PartyRoleIds = [0, 5], Roles = [first, second],
            Poisons = [new(0, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()),
                new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        var session = BattleSession.StartPresented(setup, data);
        session.SelectAttack(0, 0);
        session.SelectAttack(1, 0);
        Assert.Equal(new[] { (ClassicBattleSide.Player, 0), (ClassicBattleSide.Enemy, 0), (ClassicBattleSide.Player, 1) },
            session.Current.ActionQueue.Select(entry => (entry.Side, entry.ActorIndex)).ToArray());
        Assert.True(session.Advance());
        Assert.True(session.Advance());
        Assert.Equal("roleHook", session.PendingPause?.Kind);
        Assert.Equal(0, session.Current.Players[1].Hp);
        Assert.True(session.Acknowledge(session.PendingPause!.Sequence));
        Assert.Null(session.PendingPause);
        var strike = session.Events.Last(item => item.Kind == "action");
        Assert.True(session.Advance());
        var pass = session.Events.Last(item => item.Kind == "action");
        Assert.True(pass.Sequence > strike.Sequence);
        Assert.Same(strike.Combat.LastAction, pass.Combat.LastAction);
        Assert.Equal("roundBoundary", session.PendingPause?.Kind);
    }

    [Fact]
    public void Friend_death_hook_waits_then_applies_the_same_script_and_settlement_after_delayed_receipt()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            Command(2, 0x21, "inflictDamageToEnemy", new() { ["scope"] = 1, ["damage"] = 1000 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1,
            enemy: new(7, 0, 1000, 1000, 0, 1000, 1));
        var first = setup.State.Roles.Single(r => r.RoleId == 0) with
            { Attack = 1, Defense = 0, Dexterity = 1, CoveredByRoleId = 5 };
        var second = setup.State.Roles.Single(r => r.RoleId == 5) with
            { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1, CoveredByRoleId = 0 };
        setup = setup with { State = setup.State with { PartyRoleIds = [0, 5], Roles = [first, second],
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        BattleResult Play(bool delay)
        {
            var session = BattleSession.StartPresented(setup, data);
            session.SelectDefend(0);
            session.SelectDefend(1);
            Assert.True(session.Advance());
            Assert.Equal("roleHook", session.PendingPause?.Kind);
            Assert.Equal(ClassicBattleHookKind.FriendDeath, session.Current.PendingRoleHook!.Kind);
            Assert.Equal(123u, session.State.Cash);
            Assert.Single(session.Current.Players.Where(p => p.Hp == 0));
            if (delay) for (int i = 0; i < 4; i++) Assert.False(session.Advance());
            Assert.True(session.Acknowledge(session.PendingPause!.Sequence));
            Assert.Null(session.PendingPause);
            var result = Assert.IsType<BattleResult>(session.Result);
            Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
            Assert.Equal(130u, result.State.Cash);
            Assert.Equal(new[] { 75, 125 }, result.State.Roles.Select(r => r.Hp).Order().ToArray());
            return result;
        }
        var delayed = Play(true);
        var immediate = Play(false);
        Assert.Equal(delayed.EventHash, immediate.EventHash);
        Assert.Equal(JsonSerializer.Serialize(delayed), JsonSerializer.Serialize(immediate));
    }

    [Fact]
    public void Friend_death_hook_with_word_max_damage_keeps_the_enemy_and_does_not_settle()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            Command(2, 0x21, "inflictDamageToEnemy", new() { ["scope"] = 1, ["damage"] = 65535 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1,
            enemy: new(7, 0, 1000, 1000, 0, 1000, 1) { Cash = 23, Experience = 17, DeathSound = 29 });
        setup = setup with { State = setup.State with { PartyRoleIds = [0, 5],
            Roles = setup.State.Roles.Select(role => role with { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1,
                CoveredByRoleId = role.RoleId == 0 ? 5 : 0 }).ToArray(),
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        battle.SelectDefend(1);
        Assert.True(battle.Advance());
        Assert.Equal(ClassicBattleHookKind.FriendDeath, battle.Current.PendingRoleHook!.Kind);
        Assert.Equal(1000, battle.Current.EnemyHp);
        Assert.Equal(123u, battle.State.Cash);
        Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
        Assert.Null(battle.PendingPause);
        Assert.Single(battle.Events, e => e.Script is { ScriptAddress: 2, Op: "inflictDamageToEnemy" });
        Assert.Equal((1001, 7), (battle.Current.EnemyHp, battle.Current.Enemies[0].ObjectId));
        Assert.Equal(130u, battle.State.Cash);
        Assert.DoesNotContain(battle.Events.SelectMany(e => e.Sounds),
            s => s.Kind is BattleSfxKind.EnemyDeath or BattleSfxKind.EnemiesCleared);
        Assert.Null(battle.Settlement);
        Assert.Null(battle.Result);
    }

    [Fact]
    public void Mutable_panels_come_from_setup_and_later_source_edits_cannot_change_the_session()
    {
        var (setup, data, _) = Input();
        var role = setup.State.Roles.Single(r => r.RoleId == 0) with
            { Attack = 13, Defense = 14, Dexterity = 15, MagicPower = 16, FleeRate = 17 };
        setup = setup with { State = setup.State with { Roles = [role, setup.State.Roles.Single(r => r.RoleId == 5)] } };
        var session = BattleSession.StartHeadless(setup, data);
        Assert.Equal(13, session.Current.Players[0].Attack);
        Assert.Equal(14, session.Current.Players[0].Defense);
        Assert.Equal(15, session.Current.Players[0].Dexterity);
        ((int[])role.Magics)[0] = 99;
        ((int[])role.Statuses)[5] = 4;
        Assert.Equal(40, session.State.Roles.Single(r => r.RoleId == 0).Magics[0]);
        Assert.Equal(0, session.State.Roles.Single(r => r.RoleId == 0).Statuses[5]);
        Assert.Empty(session.Current.Players[0].Statuses);
        Assert.Equal(16, session.State.Roles.Single(r => r.RoleId == 0).MagicPower);
        Assert.Equal(17, session.State.Roles.Single(r => r.RoleId == 0).FleeRate);
    }

    [Fact]
    public void Magic_script_uses_captured_scene_and_objects_and_resumes_only_after_receipt()
    {
        var scripts = Scripts(
            Command(1, 0x95, "sceneMatchJump", new() { ["sceneId"] = 6, ["to"] = "L0003" }),
            Command(2, 0x41, "markFailed", new()),
            Command(3, 0x94, "stateMatchJump", new() { ["eventObjectId"] = 23, ["state"] = 1, ["to"] = "L0005" }),
            Command(4, 0x41, "markFailed", new()),
            Command(5, 0x92, "showMagicCastAnimation", new() { ["playerOperand"] = 1 }),
            Command(6, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0007" }),
            Command(7, 0x90, "setObjectScript", new() { ["objectId"] = 42, ["value"] = 0, ["slotIndex"] = 2 }),
            Command(8, 0x19, "incPlayerAttr", new() { ["field"] = 17, ["delta"] = 13, ["roleOperand"] = 6 }),
            Command(9, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        BattleResult Play(BattleSetup input, bool delay)
        {
            var session = BattleSession.StartPresented(input, data);
            session.SelectMagic(0, 40, 0);
            Assert.True(session.Advance());
            Assert.Equal("showMagicCastAnimation", session.PendingPause?.Kind);
            Assert.NotNull(session.PendingPause!.MagicCastSegment);
            Assert.Equal(123u, session.State.Cash);
            Assert.Equal(1000, session.State.Roles.Single(r => r.RoleId == 5).Attack);
            if (delay) for (int i = 0; i < 4; i++) Assert.False(session.Advance());
            Assert.True(session.Acknowledge(session.PendingPause.Sequence));
            Assert.Null(session.PendingPause);
            var result = Assert.IsType<BattleResult>(session.Result);
            Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
            Assert.Equal(130u, result.State.Cash);
            Assert.Equal(1013, result.State.Roles.Single(r => r.RoleId == 5).Attack);
            Assert.Contains(new BattleObjectScript(42, 2, 0), result.State.ObjectScripts);
            Assert.Contains(new BattleObjectScript(40, 1, 0), result.State.ObjectScripts);
            Assert.Equal(543, Assert.Single(result.State.MagicDamage).BaseDamage);
            return result;
        }
        var delayed = Play(setup, true);
        var immediate = Play(BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup)), false);
        Assert.Equal(delayed.EventHash, immediate.EventHash);
        Assert.Equal(JsonSerializer.Serialize(delayed), JsonSerializer.Serialize(immediate));
        Assert.Equal(123u, setup.State.Cash);
    }

    [Fact]
    public void Battle_end_receipts_preserve_growth_order_script_effects_and_roundtrip_determinism()
    {
        var scripts = Scripts(
            Command(1, 0x19, "incPlayerAttr", new() { ["field"] = 17, ["delta"] = 11, ["roleOperand"] = 6 }),
            Command(2, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0003" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1);
        var original = Run(setup, data, delay: true);
        Assert.Equal(ClassicBattlePhase.Won, original.Outcome);
        Assert.Equal(130u, original.State.Cash);
        Assert.Equal(1011, original.State.Roles.Single(r => r.RoleId == 5).Attack);
        Assert.Equal(125, original.State.Roles.Single(r => r.RoleId == 0).Hp);
        Assert.Equal(35, original.State.Roles.Single(r => r.RoleId == 0).Mp);
        Assert.Equal(55, original.State.Roles.Single(r => r.RoleId == 5).HiddenExperience["attack"].Count);
        var roundtrip = Run(BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup)), data, delay: false);
        var twice = Run(setup, data, delay: false);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(roundtrip));
        Assert.Equal(original.EventHash, roundtrip.EventHash);
        Assert.Equal(original.EventHash, twice.EventHash);
        Assert.Equal(123u, setup.State.Cash);
        Assert.Equal(1000, setup.State.Roles.Single(r => r.RoleId == 5).Attack);
    }

    private static BattleResult Run(BattleSetup setup, BattleDataRepository data, bool delay)
    {
        var session = BattleSession.StartPresented(setup, data);
        session.SelectAttack(0, 0);
        Assert.True(session.Advance());
        Assert.NotNull(session.PendingPause);
        Assert.Equal("battleEnd", session.PendingPause.Kind);
        Assert.Equal(100, session.State.Roles.Single(r => r.RoleId == 0).Hp);
        Assert.Equal(123u, session.State.Cash);
        Assert.False(session.Acknowledge(session.PendingPause.Sequence + 1));
        if (delay)
        {
            string atPause = JsonSerializer.Serialize(session.State);
            for (int i = 0; i < 5; i++) Assert.False(session.Advance());
            Assert.Equal(atPause, JsonSerializer.Serialize(session.State));
        }
        int receipt = session.PendingPause.Sequence;
        Assert.True(session.Acknowledge(receipt));
        Assert.False(session.Acknowledge(receipt));
        Assert.Null(session.PendingPause);
        return Assert.IsType<BattleResult>(session.Result);
    }

    [Theory]
    [InlineData(3, ClassicBattlePhase.Won)]
    [InlineData(1, ClassicBattlePhase.Lost)]
    [InlineData(65535, ClassicBattlePhase.Escaped)]
    public void Settlement_cures_low_poisons_for_the_whole_party_after_end_scripts(int word, ClassicBattlePhase outcome)
    {
        var scripts = Scripts(
            Command(1, 0x89, "setBattleResult", new() { ["result"] = word }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 3,
            enemy: new ClassicBattleEnemy(7, 0, 100, 1, 1, 1, 1) { TurnStartScript = 1 });
        var slots = setup.State.Poisons[0].Slots.ToArray();
        slots[1] = new(43, 17);
        setup = setup with { State = setup.State with
        {
            PartyRoleIds = [0, 5], Poisons = [new(0, slots), new(5, slots.ToArray())],
            PoisonLevels = [new(44, 3), new(43, 4)]
        } };

        var battle = BattleSession.StartPresented(setup, data);
        if (outcome == ClassicBattlePhase.Won)
        {
            var pause = Assert.IsType<BattlePause>(battle.PendingPause);
            Assert.Equal("battleEnd", pause.Kind);
            Assert.All(battle.State.Poisons, row => Assert.Equal(new PoisonSlot(44, 9), row.Slots[15]));
            Assert.True(battle.Acknowledge(pause.Sequence));
        }
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(new[] { 0, 5 }, result.State.Poisons.Select(row => row.RoleId));
        Assert.All(result.State.Poisons, row =>
        {
            Assert.Equal(new PoisonSlot(0, 0), row.Slots[15]);
            Assert.Equal(new PoisonSlot(43, 17), row.Slots[1]);
        });
        Assert.All(battle.Current.Players, player => Assert.Equal(new[] { 43 }, player.PoisonIds));
    }

    [Fact]
    public void Setup_only_entry_finishes_battle_and_keeps_full_private_state()
    {
        var (setup, data, fixedMagic) = Input();
        string inputBefore = BattleSetupJson.Serialize(setup);
        var session = BattleSession.StartHeadless(setup, data);
        session.SelectAttack(0, 0);
        Assert.True(session.Advance(), "The setup-only entry must resolve the selected action.");
        var result = Assert.IsType<BattleResult>(session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(20, result.BranchAddress);
        Assert.Null(result.ScriptResultWord);
        Assert.Equal(2, result.State.Roles.Count);
        var spectator = Assert.Single(result.State.Roles, r => r.RoleId == 5);
        Assert.Equal(76, spectator.Hp);
        Assert.Equal(321, spectator.MagicPower);
        Assert.Equal(987, spectator.Avatar);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 55), spectator.HiddenExperience["attack"]);
        Assert.Equal(new InventorySlot(30, 4, 2), Assert.Single(result.State.Inventory!));
        Assert.Equal(123u, result.State.Cash);
        Assert.Equal(89, result.State.Equipment.LastUnequippedItem);
        var register = Assert.Single(result.State.Equipment.Registers, r => r.RoleId == 5 && r.RegisterIndex == 6);
        Assert.Equal(555, register.Fields[74]);
        Assert.Equal(17, register.Fields[23]);
        Assert.Equal(0, register.AttackAll);
        Assert.Null(register.CooperativeMagic);
        Assert.Equal(new PoisonSlot(0, 0), result.State.Poisons[0].Slots[15]); // Fixed level 1.
        Assert.Equal(new BattleObjectScript(40, 1, 0), Assert.Single(result.State.ObjectScripts));
        Assert.Equal(new BattleMagicDamage(10, 543), Assert.Single(result.State.MagicDamage));
        Assert.Equal(100, fixedMagic.BaseDamage);
        Assert.Equal(inputBefore, BattleSetupJson.Serialize(setup));
        // Two queue draws, additive/critical/role-0/final-scale strike draws, then health count:
        // original LCG state 0x12345678 after seven transitions is the literal 0xEA0F8185.
        Assert.Equal(0xEA0F8185u, result.RandomState);
        Assert.NotEmpty(result.Events);
        Assert.Equal(0, result.Events.Last().Combat.Enemies[0].Hp);
        Assert.False(session.Advance());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(99)]
    public void Current_poison_levels_are_overrides_and_still_drive_cure_rules(int currentLevel)
    {
        var scripts = Scripts(Command(1, 0x2C, "curePoisonsByLevel", new() { ["scope"] = 1, ["maxLevel"] = 98 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1);
        setup = setup with { State = setup.State with
        {
            PoisonLevels = [new(44, currentLevel)],
            Poisons = [new(0, new[] { new PoisonSlot(44, 0) }.Concat(Enumerable.Repeat(new PoisonSlot(0, 0), 15)).ToArray())]
        } };
        BattleResult Play(BattleSession session)
        {
            Assert.True(currentLevel == 1 ? session.State.PoisonLevels.Count == 0
                : session.State.PoisonLevels.SequenceEqual(new[] { new BattlePoisonLevel(44, 99) }),
                "Battle state must transport only current poison-level overrides.");
            session.SelectAttack(0, 0);
            Assert.True(session.Advance());
            while (session.PendingPause is { } pause) Assert.True(session.Acknowledge(pause.Sequence));
            var result = Assert.IsType<BattleResult>(session.Result);
            Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
            Assert.Equal(currentLevel == 1 ? 0 : 44, result.State.Poisons[0].Slots[0].PoisonId);
            return result;
        }
        var original = Play(BattleSession.StartHeadless(setup, data));
        var offline = Play(BattleSession.FromJsonHeadless(BattleSetupJson.Serialize(setup), data.ExportJson()));
        Assert.Equal(original.EventHash, offline.EventHash);
        Assert.Equal(JsonSerializer.Serialize(original), JsonSerializer.Serialize(offline));
    }

    [Theory]
    [InlineData("configuration")]
    [InlineData("state")]
    [InlineData("state.roles")]
    [InlineData("state.partyRoleIds")]
    [InlineData("state.equipment")]
    [InlineData("state.poisons")]
    [InlineData("state.objectScripts")]
    [InlineData("state.magicDamage")]
    [InlineData("state.script")]
    [InlineData("state.poisonLevels")]
    public void Incomplete_setup_fields_have_located_input_diagnostics(string path)
    {
        var (setup, data, _) = Input();
        var root = JsonNode.Parse(BattleSetupJson.Serialize(setup))!;
        var parent = root;
        string[] parts = path.Split('.');
        foreach (string part in parts.SkipLast(1)) parent = parent[part]!;
        parent[parts[^1]] = null;
        Exception? rejected = Record.Exception(() => BattleSession.FromJsonHeadless(root.ToJsonString(), data.ExportJson()));
        Assert.True(rejected is InvalidDataException && rejected.Message.Contains(path, StringComparison.Ordinal),
            "Battle setup malformed field must have a located diagnostic: " + path);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Combat_auto_controls_preserve_the_captured_script_global_flag(bool globalAuto)
    {
        var (setup, data, _) = Input();
        setup = setup with { State = setup.State with { Script = setup.State.Script with { AutoBattle = globalAuto } } };
        string source = BattleSetupJson.Serialize(setup);
        var session = BattleSession.StartHeadless(setup, data);
        Assert.Equal(globalAuto, session.Current.AutoBattle);
        Assert.Equal(globalAuto ? ClassicBattlePhase.Resolving : ClassicBattlePhase.Selecting, session.Current.Phase);
        session.SelectAutoBattle();
        Assert.True(session.Current.AutoBattle);
        Assert.True(session.State.Script.AutoBattle == globalAuto,
            "Combat auto controls must preserve the captured script-global auto flag.");
        session.DisableAutoBattle();
        Assert.Equal(globalAuto, session.Current.AutoBattle);
        Assert.True(session.State.Script.AutoBattle == globalAuto,
            "Combat auto controls must preserve the captured script-global auto flag.");
        Assert.Equal(source, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Script_enable_auto_battle_still_updates_both_owned_flags()
    {
        var scripts = Scripts(Command(1, 0x8A, "enableAutoBattle", new()),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var session = BattleSession.StartHeadless(setup, data);
        Assert.False(session.State.Script.AutoBattle);
        Assert.False(session.Current.AutoBattle);
        session.SelectMagic(0, 40, 0);
        Assert.True(session.Advance());
        var result = Assert.IsType<BattleResult>(session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.True(result.State.Script.AutoBattle);
        Assert.True(result.Events.Last().Combat.AutoBattle);
    }

    [Fact]
    public void Private_rng_playback_uses_the_script_selected_rng_before_the_owned_merge()
    {
        var scripts = Scripts(
            Command(1, 0x36, "setPlayingRng", new() { ["rngId"] = 4 }),
            Command(2, 0x37, "playRng", new() { ["startFrame"] = 2, ["endFrame"] = 0, ["speed"] = 0 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        var playback = Assert.IsType<Pal.Core.Cutscene.RngPlaybackSpec>(battle.PendingPause?.Transition?.RngPlayback);
        Assert.Equal((4, 2, -1, 16, false),
            (playback.RngId, playback.StartFrame, playback.EndFrame, playback.SpeedFps, playback.IsSkippable));
        Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
        Assert.Contains(battle.Result!.State.WorldEffects, e => e.Op == "setPlayingRng");
        Assert.Contains(battle.Result!.State.WorldEffects, e => e.Op == "playRng");
    }

    [Theory]
    [InlineData(0, 76, 20)]
    [InlineData(1, 86, 30)]
    public void Private_combined_vitals_match_the_existing_world_command_before_cast_ack(int scope, int otherHp, int otherMp)
    {
        var scripts = Scripts(
            Command(1, 0x1D, "changeHpMp", new() { ["scope"] = scope, ["amount"] = 10 }),
            Command(2, 0x92, "showMagicCastAnimation", new() { ["playerOperand"] = 1 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var roles = new RoleLiveState(setup.State.Roles);
        var world = DynamicEventWorld.ForHost(new StaticSceneRules(new SceneMap(2, new uint[16384]), []),
            new StaticLeader(320, 320, 0, 0, 0, 3, new SceneSprite(17, [new SceneFrame(0, 20, 30)])),
            6, 0, 0, roles, [0, 5]);
        var reference = new TriggerScriptSession(Scripts(
            Command(1, 0x1D, "changeHpMp", new() { ["scope"] = scope, ["amount"] = 10 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" })), new DialogueLanguagePackage("zh-Hans", []), world);
        reference.StartAtAddress(1, 0);
        Assert.Equal((110, 30, otherHp, otherMp),
            (roles.Roles[0].Hp, roles.Roles[0].Mp, roles.Roles[5].Hp, roles.Roles[5].Mp));
        var state = setup.State with
        {
            PartyRoleIds = [0, 5],
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())]
        };
        var battle = BattleSession.StartPresented(setup with { State = state, CombatRoleIds = [0] }, data);
        battle.SelectMagic(0, 40, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        var failure = Record.Exception(() => battle.Advance());
        Assert.Contains(battle.Events, item => item.Script?.Op == "changeHpMp");
        var observed = (battle.Roles()[0].Hp, battle.Roles()[0].Mp, battle.Roles()[5].Hp, battle.Roles()[5].Mp);
        Assert.True(failure is null && observed.Equals((110, 30, otherHp, otherMp)),
            "Private battle HP/MP commands must retain the world owner's combined vital changes.");
        Assert.Equal((110, 30, otherHp, otherMp),
            observed);
        Assert.Equal("showMagicCastAnimation", battle.PendingPause?.Kind);
        Assert.Equal((100, 20, 76, 20),
            (setup.State.Roles[0].Hp, setup.State.Roles[0].Mp, setup.State.Roles[1].Hp, setup.State.Roles[1].Mp));
    }

    [Fact]
    public void Host_script_clock_preserves_due_late_reset_and_wrap_without_battle_time_inputs()
    {
        var clock = new ScriptUpdateClock();
        Assert.True(clock.TakeDue(500), "The host update clock must retain the existing due-tick contract.");
        Assert.False(clock.TakeDue(500));
        Assert.False(clock.TakeDue(599));
        Assert.True(clock.TakeDue(600));
        Assert.True(clock.TakeDue(1200));
        Assert.False(clock.TakeDue(1200));
        Assert.False(clock.TakeDue(1299));
        Assert.True(clock.TakeDue(1300));
        clock.Reset(1400);
        Assert.False(clock.TakeDue(1399));
        Assert.True(clock.TakeDue(1400));
        clock.Reset();
        Assert.True(clock.TakeDue(uint.MaxValue - 49));
        Assert.False(clock.TakeDue(49));
        Assert.True(clock.TakeDue(50));
        Assert.False(clock.TakeDue(50));
    }

    [Theory]
    [InlineData("map-order")]
    [InlineData("same-scene")]
    [InlineData("sprite-order")]
    [InlineData("atomic")]
    public void Owned_result_preserves_ordered_world_values_and_publishes_a_complete_commit(string scenario)
    {
        var body = new List<(int Opcode, string Op, JsonObject Fields)>();
        if (scenario is "map-order" or "atomic")
        {
            body.Add((0x59, "changeScene", new() { ["sceneId"] = 2 }));
            body.Add((0x99, "changeSceneMap", new() { ["sceneId"] = 65535, ["mapNum"] = 777 }));
            body.Add((0x59, "changeScene", new() { ["sceneId"] = 3 }));
            body.Add((0x6E, "moveParty", new() { ["xOffset"] = 0, ["yOffset"] = 0, ["layerUnits"] = 2 }));
        }
        if (scenario == "same-scene")
        {
            body.Add((0x59, "changeScene", new() { ["sceneId"] = 2 }));
            body.Add((0x59, "changeScene", new() { ["sceneId"] = 1 }));
        }
        if (scenario is "sprite-order" or "atomic")
        {
            body.Add((0x65, "setPlayerSprite", new() { ["playerRole"] = 5, ["spriteNum"] = 111, ["reload"] = 1 }));
            body.Add((0x1A, "setPlayerStat", new() { ["roleOperand"] = 6, ["field"] = 2, ["value"] = 222 }));
        }
        if (scenario == "atomic") body.Add((0x98, "setFollower", new() { ["spriteNum0"] = 17, ["spriteNum1"] = 18 }));
        var commands = new List<JsonObject>
        {
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true,
                ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" })
        };
        commands.AddRange(body.Select((step, index) => Command(index + 3, step.Opcode, step.Op, step.Fields)));
        commands.Add(Command(body.Count + 3, 0, "end", new() { ["mode"] = "keep" }));
        var scripts = Scripts(commands.ToArray());
        var reference = WorldCommitFixture.Create(scripts);
        var referenceScript = new TriggerScriptSession(scripts, new DialogueLanguagePackage("zh-Hans", []), reference.World);
        referenceScript.StartAtAddress(3, 0);
        if (scenario is "map-order" or "atomic")
            Assert.Equal((1, 3, 101, 777, 303, 2, 777, 16),
                (reference.World.SceneId, reference.World.EffectiveSceneId, reference.World.Scenes[1].MapId,
                    reference.World.Scenes[2].MapId, reference.World.Scenes[3].MapId,
                    reference.World.PendingMapReload!.SceneId, reference.World.PendingMapReload.NewMapId,
                    (int)reference.World.Leader.Layer));
        if (scenario == "same-scene") Assert.Equal((1, true),
            (reference.World.PendingSceneChange!.TargetSceneId, reference.World.EnteringScene));
        if (scenario is "sprite-order" or "atomic") Assert.Equal((222, 111),
            (reference.Roles.Roles[5].SpriteNum, reference.World.PlayerSpriteNumbers[5]));

        var live = WorldCommitFixture.Create(scripts);
        string before = live.Observe();
        live.Trigger.StartAtAddress(1, 1);
        var request = Assert.IsType<TriggerBattleRequest>(live.Trigger.PendingBattle);
        Assert.Equal(new[] { 0 }, request.Session.Current.Players.Select(player => player.RoleId));
        request.Session.SelectAttack(0, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, request.Session.Current.Phase);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause?.Kind);
        int budget = 16;
        while (request.Session.PendingPause is { } pause && budget-- > 0) Assert.True(request.Session.Acknowledge(pause.Sequence));
        Assert.True(budget > 0);
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(7, result.CashGranted);
        foreach (var step in body.Select((value, index) => (value.Op, Address: index + 3)))
            Assert.Contains(result.Events, item => item.Script?.ScriptAddress == step.Address && item.Script.Op == step.Op);
        if (scenario is "sprite-order" or "atomic") Assert.Equal(222, result.State.Roles.Single(role => role.RoleId == 5).SpriteNum);
        Assert.Equal(before, live.Observe());
        string expected = reference.Observe(result);
        var publications = new List<string>();
        bool attempted = false, reentrant = false;
        live.World.WorldChanged += () =>
        {
            if (scenario == "atomic" && !attempted)
            {
                attempted = true;
                reentrant = live.Trigger.AcknowledgeBattle(request.Id, result);
            }
            publications.Add(live.Observe());
        };
        var failure = Record.Exception(() => Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result)));
        Assert.True(failure is null && live.Observe() == expected && publications.Count == 1
            && publications.All(value => value == expected) && !reentrant,
            "An owned result must preserve ordered world values and publish only its complete commit.");
        Assert.Equal(130u, live.Cash.Cash);
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Single(publications);
    }

    [Theory]
    [InlineData("showBuyMenu", 0x26, "interactive")]
    [InlineData("showSellMenu", 0x27, "interactive")]
    [InlineData("requestReload", 0x4E, "terminal")]
    [InlineData("quitGame", 0xA0, "terminal")]
    public void Private_closure_rejects_external_inputs_by_opcode_without_publishing_world_values(string op, int opcode, string category)
    {
        JsonObject fields = op switch
        {
            "confirmNoJump" => new() { ["to"] = "L0006" },
            "showBuyMenu" => new() { ["storeId"] = 1 },
            _ => new()
        };
        var scripts = Scripts(Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true,
                ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x1E, "changeCash", new() { ["amount"] = 5, ["to"] = "L0006" }),
            Command(4, opcode, op, fields), Command(5, 0, "end", new() { ["mode"] = "keep" }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts, includeShops: true);
        string before = live.Observe();
        int notifications = 0;
        live.World.WorldChanged += () => notifications++;
        live.Trigger.StartAtAddress(1, 1);
        var request = live.Trigger.PendingBattle!;
        Assert.NotNull(request.Setup.State.Cash);
        Assert.NotNull(request.Setup.State.Inventory);
        request.Session.SelectAttack(0, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, request.Session.Current.Phase);
        Assert.True(request.Session.Advance());
        var pause = Assert.IsType<BattlePause>(request.Session.PendingPause);
        Assert.Equal(("battleEnd", 3), (pause.Kind, pause.ScriptAddress));
        var failure = Record.Exception(() => request.Session.Acknowledge(pause.Sequence));
        Assert.Equal(before, live.Observe());
        Assert.Equal(0, notifications);
        Assert.True(failure is InvalidDataException
            && failure.Message.Contains($"unsupported {category} input", StringComparison.Ordinal)
            && failure.Message.Contains($"0x{opcode:X4}", StringComparison.Ordinal),
            "A private closure must diagnose its unsupported external input and exact opcode.");
        Assert.Null(request.Session.Result);
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, null));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Teleport_validates_the_current_selected_callee_before_any_callee_effect(bool changeScene)
    {
        var scripts = Scripts(
            changeScene ? Command(1, 0x59, "changeScene", new() { ["sceneId"] = 2 }) :
                Command(1, 0x6D, "setSceneScripts", new() { ["sceneId"] = 1, ["onEnter"] = 0, ["onTeleport"] = 20 }),
            Command(2, 0x38, "teleportParty", new() { ["to"] = "L0004" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(10, 0, "end", new() { ["mode"] = "keep" }),
            Command(20, 0x1E, "changeCash", new() { ["amount"] = 5, ["to"] = "L0017" }),
            Command(21, 0x26, "showBuyMenu", new() { ["storeId"] = 1 }),
            Command(22, 0, "end", new() { ["mode"] = "keep" }),
            Command(23, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1, includeShops: true);
        var script = setup.State.Script with { EffectiveSceneId = 1 };
        var external = new BattleExternalConditions { SceneTeleports = [new(1, 10), new(2, 20)] };
        var battle = BattleSession.StartHeadless(setup with { State = setup.State with { Script = script, ExternalConditions = external } }, data);
        battle.SelectMagic(0, 40, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        var failure = Record.Exception(() => battle.Advance());
        Assert.Contains(battle.Events, item => item.Script?.Op == "teleportParty");
        Assert.True(failure is InvalidDataException && failure.Message.Contains("unsupported interactive input", StringComparison.Ordinal)
            && failure.Message.Contains("0x0026", StringComparison.Ordinal) && battle.State.Cash == 123,
            "The selected teleport callee must be validated before any callee effect.");
        Assert.Null(battle.Result);
        Assert.Equal(123u, setup.State.Cash);
    }

    [Theory]
    [InlineData(false, true, 222, 1000, true)]
    [InlineData(false, false, 0, 555, false)]
    [InlineData(true, true, 0, 555, false)]
    public void Teleport_keeps_combat_success_empty_entry_and_battle_end_failure_arms(
        bool battleEnd, bool hasEntry, int sprite, int dexterity, bool success)
    {
        var scripts = Scripts(Command(1, 0x38, "teleportParty", new() { ["to"] = "L0004" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(4, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 6, ["field"] = 20, ["value"] = 555 }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }),
            Command(10, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 6, ["field"] = 2, ["value"] = 222 }),
            Command(11, 0, "end", new() { ["mode"] = "keep" }),
            Command(20, 0x0A, "confirmNoJump", new() { ["to"] = "L0016" }),
            Command(21, 0, "end", new() { ["mode"] = "keep" }),
            Command(22, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: battleEnd ? 1 : 0, magicScript: battleEnd ? 0 : 1);
        var script = setup.State.Script with { EffectiveSceneId = 1 };
        var external = new BattleExternalConditions
        {
            SceneTeleports = hasEntry ? [new(1, 10), new(2, 20)] : [new(2, 20)]
        };
        var session = BattleSession.StartHeadless(setup with { State = setup.State with { Script = script, ExternalConditions = external } }, data);
        if (battleEnd) session.SelectAttack(0, 0); else session.SelectMagic(0, 40, 0);
        Assert.True(session.Advance());
        while (session.PendingPause is { } pause) Assert.True(session.Acknowledge(pause.Sequence));
        var result = Assert.IsType<BattleResult>(session.Result);
        Assert.Equal((sprite, dexterity), (result.State.Roles.Single(role => role.RoleId == 5).SpriteNum,
            result.State.Roles.Single(role => role.RoleId == 5).Dexterity));
        Assert.Equal(success, result.ScriptOutcomes.Single(row => row.Context == (battleEnd ? "battleEnd" : "combat")).Success);
    }

    [Theory]
    [InlineData("center", 0x3B)]
    [InlineData("upper", 0x3C)]
    [InlineData("lower", 0x3D)]
    public void Portraitless_battle_dialogue_never_backs_up_or_restores_the_world(string box, int opcode)
    {
        var dialog = new JsonObject { ["box"] = box, ["color"] = 42, ["rngWord"] = 1 };
        if (box != "center") dialog["portraitId"] = 0;
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 5, "redraw", new() { ["delayUnits"] = 2, ["updateGestures"] = 0 }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }),
            Command(10, opcode, "setDialog", dialog),
            Command(11, 5, "redraw", new() { ["delayUnits"] = 2, ["updateGestures"] = 1 }),
            Command(12, 0, "end", new() { ["mode"] = "keep" }),
            Command(20, 0x15, "setPartyFacing", new() { ["direction"] = 0, ["gesture"] = 9, ["memberIndex"] = 0 }),
            Command(21, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts, battleEndScript: 10);
        using var random = live.Random;
        live.Trigger.StartAtAddress(20, 28);
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        var pause = request.Session.PendingPause!;
        Assert.Equal("redraw", pause.Kind);
        Assert.False(pause.Transition!.RestoreRngBackup);
        Assert.True(request.Session.Acknowledge(pause.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.DoesNotContain(result.Events, e => e.Script?.Visual?.Kind is BattleVisualIntentKind.BackupRng or BattleVisualIntentKind.RestoreRng);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.False(live.Trigger.Context.PlayingRng);
        Assert.False(live.Trigger.PendingTransition!.RestoreRngBackup);
        Assert.Empty(live.World.DrainScreenBufferOperations());
        Assert.False(live.World.CutsceneCanvas.HasBackup);
        Assert.Equal(9, live.World.ResolveLeaderFrame(3));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Repeated_rng_redraws_commit_each_restore_once_and_reject_stale_canvas_receipts(bool presented)
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x3C, "setDialog", new() { ["box"] = "upper", ["portraitId"] = 1, ["color"] = 0, ["rngWord"] = 1 }),
            Command(4, 5, "redraw", new() { ["delayUnits"] = 1, ["updateGestures"] = 1 }),
            Command(5, 5, "redraw", new() { ["delayUnits"] = 2, ["updateGestures"] = 0 }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts);
        using var random = live.Random;
        var canvas = live.World.CutsceneCanvas;
        canvas.Clear(12);
        var privateCanvas = canvas.Clone();
        privateCanvas.Clear(23);
        privateCanvas.Backup();
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause!.Sequence));
        for (int i = 0; i < 2; i++)
        {
            var pause = request.Session.PendingPause!;
            Assert.True(pause.Transition!.RestoreRngBackup);
            Assert.True(privateCanvas.Restore());
            Assert.True(request.Session.Acknowledge(pause.Sequence));
        }
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.False(live.Trigger.AcknowledgeBattle(Guid.NewGuid(), result, privateCanvas));
        Assert.Equal((12, 1, false), ((int)canvas.Pixels[0], canvas.Revision, canvas.HasBackup));
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result, presented ? privateCanvas : null));
        privateCanvas.Clear(99);
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, result, privateCanvas));
        Assert.Equal(presented ? (23, 4) : (12, 3), ((int)canvas.Pixels[0], canvas.Revision));
        Assert.Equal(new[] { ScreenBufferOperationKind.Backup, ScreenBufferOperationKind.Restore, ScreenBufferOperationKind.Restore },
            live.World.DrainScreenBufferOperations().Select(op => op.Kind));
    }

    [Fact]
    public void Owned_enemy_end_replays_dialogue_and_audio_globals_via_world_effects()
    {
        var scripts = Scripts(
            Command(1, 0x3D, "setDialog", new() { ["box"] = "lower", ["portraitId"] = 1, ["color"] = 42, ["rngWord"] = 1 }),
            Command(2, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(3, 0xFFFF, "showDialog", new() { ["messageId"] = 61, ["descriptionLineWord"] = 0 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(10, 0xFFFF, "showDialog", new() { ["messageId"] = 61, ["descriptionLineWord"] = 0 }),
            Command(11, 0x3E, "setDialog", new() { ["box"] = "centerWindow", ["color"] = 51 }),
            Command(12, 0x43, "setMusic", new() { ["musicId"] = 12, ["mode"] = 1 }),
            Command(13, 0x4F, "fadeToRed", new()),
            Command(14, 0x41, "markFailed", new()),
            Command(15, 0, "end", new() { ["mode"] = "keep" }));
        var language = new DialogueLanguagePackage("zh-Hans", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]);
        var live = WorldCommitFixture.Create(scripts, battleEndScript: 10, language: language);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 28);
        var initial = new TriggerDialogueContext("lower", 1, 42, true, 24);
        Assert.Equal(initial, live.Trigger.Context);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        Assert.Equal("display", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        Assert.Equal(initial, live.Trigger.Context);
        Assert.Null(live.Trigger.Music);
        Assert.False(live.Trigger.FadedToRed);
        var red = Assert.IsType<BattlePause>(request.Session.PendingPause);
        Assert.Equal(("fadeToRed", 13), (red.Kind, red.ScriptAddress));
        Assert.Null(request.Session.Result);
        Assert.DoesNotContain(request.Session.Events, e => e.Script?.ScriptAddress == 14);
        Assert.True(request.Session.Acknowledge(red.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.False(Assert.Single(result.ScriptOutcomes).Success);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, live.Trigger.Phase);
        Assert.Equal(new TriggerDialogueContext("centerWindow", 0, 51, true, 24), live.Trigger.PendingDisplay!.Context);
        Assert.Equal(new TriggerMusicState(12, 1), live.Trigger.Music);
        Assert.True(live.Trigger.FadedToRed);
        Assert.False(live.Trigger.ScriptSuccess);
        Assert.Equal(28, live.Trigger.Caller);
        Assert.Equal(1, live.Trigger.ReturnEntry);
    }

    [Theory]
    [InlineData("setMusic", 0x43, 12, 3, "SetMusic", 12, 3, 5)]
    [InlineData("setBattleMusic", 0x45, 17, 0, "SetBattleMusic", 9, 0, 17)]
    [InlineData("playSound", 0x47, 7, 0, "PlaySound", 9, 0, 5)]
    [InlineData("stopMusic", 0x77, 0, 0, "StopMusic", 0, 0, 5)]
    [InlineData("stopMusic", 0x77, 2, 0, "StopMusic", 0, 0, 5)]
    [InlineData("playCdMusic", 0xA3, -1, 12, "PlayCdMusic", 12, 0, 5)]
    [InlineData("playCdMusic", 0xA3, 6, 13, "PlayCdMusic", 13, 0, 5)]
    public void Script_audio_keeps_typed_original_operands_and_merges_only_persisted_facts(
        string op, int opcode, int value, int parameter, string kind, int musicId, int mode, int battleMusic)
    {
        JsonObject fields = op switch
        {
            "setMusic" => new() { ["musicId"] = value, ["mode"] = parameter },
            "setBattleMusic" => new() { ["battleMusicId"] = value },
            "playSound" => new() { ["soundId"] = value },
            "stopMusic" => new() { ["fadeUnits"] = value },
            _ => new() { ["track"] = value, ["musicId"] = parameter }
        };
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, opcode, op, fields), Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var reference = WorldCommitFixture.Create(scripts);
        using var referenceRandom = reference.Random;
        reference.World.Audio.ApplySetMusic(9, 0);
        reference.World.Audio.ApplySetBattleMusic(5);
        reference.Trigger.StartAtAddress(3, 0);
        Assert.Equal(new TriggerMusicState(musicId, mode), reference.World.Audio.PersistedMusic);
        Assert.Equal(battleMusic, reference.World.Audio.BattleMusicId);
        var live = WorldCommitFixture.Create(scripts);
        using var random = live.Random;
        live.World.Audio.ApplySetMusic(9, 0);
        live.World.Audio.ApplySetBattleMusic(5);
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        var effect = Assert.Single(result.Events, item => item.Script?.Op == op).Script!;
        var effectJson = JsonSerializer.SerializeToElement(effect, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        Assert.True(effectJson.TryGetProperty("audio", out var intent) && intent.ValueKind == JsonValueKind.Object,
            "Battle script audio must expose typed original operands without reinterpreting CommandJson.");
        Assert.Equal(kind, intent.GetProperty("kind").GetString());
        Assert.Equal(value, intent.GetProperty("value").GetInt32());
        Assert.Equal(parameter, intent.GetProperty("parameter").GetInt32());
        Assert.Equal(new TriggerMusicState(9, 0), live.World.Audio.PersistedMusic);
        Assert.Equal(5, live.World.Audio.BattleMusicId);
        Assert.Null(live.World.LastStopMusicRequest);
        Assert.Null(live.World.LastCdMusicRequest);
        Assert.Empty(live.World.SoundRequests);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(reference.World.Audio.PersistedMusic, live.World.Audio.PersistedMusic);
        Assert.Equal(reference.World.Audio.BattleMusicId, live.World.Audio.BattleMusicId);
        Assert.Equal(reference.World.LastStopMusicRequest, live.World.LastStopMusicRequest);
        Assert.Equal(reference.World.LastCdMusicRequest, live.World.LastCdMusicRequest);
        Assert.Equal(reference.World.SoundRequests, live.World.SoundRequests);
        // Playing time is a host observation, and cannot change serialized rule results.
        string frozen = JsonSerializer.Serialize(result);
        live.World.Audio.Advance(100);
        Assert.Equal(frozen, JsonSerializer.Serialize(result));
    }

    [Fact]
    public void Presented_audio_receipt_survives_ack_replay_and_skips_only_presented_sound_dispatch()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x47, "playSound", new() { ["soundId"] = 45 }),
            Command(4, 0x4D, "waitForAnyKey", new()),
            Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        var receipt = new BattlePresentedAudio(request.Id);

        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));

        // Battle now suspends at waitForAnyKey after emitting playSound(45).
        Assert.Equal("waitForAnyKey", request.Session.PendingPause!.Kind);
        var beforeReplayEvent = Assert.Single(request.Session.Events, e => e.Script?.Audio?.Kind == ScriptAudioKind.PlaySound);
        live.World.Audio.PresentScript(beforeReplayEvent.Script!.Audio!);
        Assert.True(receipt.RecordPresented(beforeReplayEvent));
        Assert.Single(live.World.Audio.DrainSounds(), s => s.SoundId == 45 && s.Source == AudioSoundSource.Script);

        // Acknowledge triggers BattleSession.Replay(), rebuilding all BattleEvent instances.
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        var afterReplayEvent = Assert.Single(result.Events, e => e.Script?.Audio?.Kind == ScriptAudioKind.PlaySound);
        Assert.False(ReferenceEquals(beforeReplayEvent, afterReplayEvent));

        string beforeCommitJson = JsonSerializer.Serialize(result);
        uint beforeCommitRng = result.RandomState;
        int beforeCommitExp = result.ExperienceGranted;
        ClassicBattlePhase beforeCommitOutcome = result.Outcome;

        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result, presentedCanvas: null, presentedAudio: receipt));
        Assert.Equal([45], live.World.SoundRequests.Select(s => s.SoundId).ToArray());
        Assert.Empty(live.World.Audio.PendingSounds);
        Assert.Equal(beforeCommitJson, JsonSerializer.Serialize(result));
        Assert.Equal(beforeCommitRng, result.RandomState);
        Assert.Equal(beforeCommitExp, result.ExperienceGranted);
        Assert.Equal(beforeCommitOutcome, result.Outcome);
    }

    [Fact]
    public void Presented_audio_receipt_dispatches_unpresented_duplicate_and_distinct_sound_requests()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x47, "playSound", new() { ["soundId"] = 45 }),
            Command(4, 0x47, "playSound", new() { ["soundId"] = 45 }),
            Command(5, 0x47, "playSound", new() { ["soundId"] = 46 }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        var receipt = new BattlePresentedAudio(request.Id);

        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause!.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        var soundEvents = result.Events.Where(e => e.Script?.Audio?.Kind == ScriptAudioKind.PlaySound).ToArray();
        Assert.Equal(3, soundEvents.Length);

        // Only the first playSound(45) was presented; the second playSound(45) and playSound(46) were not.
        Assert.True(receipt.RecordPresented(soundEvents[0]));
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result, presentedCanvas: null, presentedAudio: receipt));
        Assert.Equal([45, 45, 46], live.World.SoundRequests.Select(s => s.SoundId).ToArray());
        Assert.Equal([45, 46], live.World.Audio.PendingSounds.Select(s => s.SoundId).ToArray());
    }

    [Fact]
    public void Presented_audio_receipt_rejects_foreign_request_and_keeps_core_only_and_outer_script_dispatch()
    {
        var scripts = Scripts(
            Command(1, 0, "end", new() { ["mode"] = "keep" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x47, "playSound", new() { ["soundId"] = 45 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(5, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(6, 0x47, "playSound", new() { ["soundId"] = 45 }),
            Command(7, 0, "end", new() { ["mode"] = "keep" }));

        // Core-only (no receipt): both battle sound and outer script sound dispatch normally.
        var coreOnly = WorldCommitFixture.Create(scripts);
        using var coreRandom = coreOnly.Random;
        coreOnly.Trigger.StartAtAddress(5, 28);
        var coreRequest = coreOnly.Trigger.PendingBattle!;
        coreRequest.Session.SelectAttack(0, 0);
        Assert.True(coreRequest.Session.Advance());
        Assert.True(coreRequest.Session.Acknowledge(coreRequest.Session.PendingPause!.Sequence));
        var coreResult = Assert.IsType<BattleResult>(coreRequest.Session.Result);
        Assert.True(coreOnly.Trigger.AcknowledgeBattle(coreRequest.Id, coreResult));
        Assert.Equal([45, 45], coreOnly.World.SoundRequests.Select(s => s.SoundId).ToArray());
        Assert.Equal([45, 45], coreOnly.World.Audio.PendingSounds.Select(s => s.SoundId).ToArray());

        // Foreign request receipt is rejected fail-closed; valid receipt skips battle sound but outer script still dispatches.
        var live = WorldCommitFixture.Create(scripts);
        using var liveRandom = live.Random;
        live.Trigger.StartAtAddress(5, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause!.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        var battleSoundEvent = Assert.Single(result.Events, e => e.Script?.Audio?.Kind == ScriptAudioKind.PlaySound);

        var foreignReceipt = new BattlePresentedAudio(Guid.NewGuid());
        Assert.True(foreignReceipt.RecordPresented(battleSoundEvent));
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, result, presentedCanvas: null, presentedAudio: foreignReceipt));
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, live.Trigger.Phase);
        Assert.Empty(live.World.SoundRequests);

        var validReceipt = new BattlePresentedAudio(request.Id);
        Assert.True(validReceipt.RecordPresented(battleSoundEvent));
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result, presentedCanvas: null, presentedAudio: validReceipt));
        Assert.Equal([45, 45], live.World.SoundRequests.Select(s => s.SoundId).ToArray());
        Assert.Equal([45], live.World.Audio.PendingSounds.Select(s => s.SoundId).ToArray());
    }

    [Theory]
    [InlineData("setMusic", 0x43, 12, 1, 12, 1, 12, true)]
    [InlineData("setMusic", 0x43, 12, 3, 12, 3, 12, true)]
    [InlineData("stopMusic", 0x77, 2, 0, 0, 0, 0, false)]
    [InlineData("playCdMusic", 0xA3, 6, 13, 13, 0, 13, true)]
    public void Presented_music_receipt_commits_persisted_words_and_exit_battle_restores_looping_world_track(
        string op, int opcode, int value, int parameter,
        int expectedPersistedId, int expectedPersistedMode, int expectedFinalMusicId, bool expectedFinalPlaying)
    {
        JsonObject fields = op switch
        {
            "setMusic" => new() { ["musicId"] = value, ["mode"] = parameter },
            "stopMusic" => new() { ["fadeUnits"] = value },
            _ => new() { ["track"] = value, ["musicId"] = parameter }
        };
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, opcode, op, fields),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts);
        using var random = live.Random;
        live.World.Audio.SetAvailableCdTracks([6]);
        live.World.Audio.ApplySetMusic(9, 0);
        live.World.Audio.ApplySetBattleMusic(5);
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        var receipt = new BattlePresentedAudio(request.Id);

        live.World.Audio.EnterBattle();
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause!.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        var musicEvent = Assert.Single(result.Events, e => e.Script?.Audio is not null);
        live.World.Audio.PresentScript(musicEvent.Script!.Audio!);
        Assert.True(receipt.RecordPresented(musicEvent));
        // Complete any in-battle fade started by the script, then play victory fanfare before exit.
        live.World.Audio.Advance(10.0);
        live.World.Audio.EnterBattleVictory(isBoss: true, expGained: true);
        Assert.Equal(AudioStateMachine.BossBattleWinMusicId, live.World.Audio.MusicId);

        void OnWorldChanged()
        {
            live.World.WorldChanged -= OnWorldChanged;
            live.World.Audio.ExitBattle();
        }
        live.World.WorldChanged += OnWorldChanged;
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result, presentedCanvas: null, presentedAudio: receipt));

        Assert.Equal(new TriggerMusicState(expectedPersistedId, expectedPersistedMode), live.World.Audio.PersistedMusic);
        Assert.Null(live.World.Audio.CdTrack);
        Assert.Equal(AudioFadePhase.FadingOut, live.World.Audio.FadePhase);
        Assert.Equal(expectedFinalMusicId, live.World.Audio.PendingMusicId);
        Assert.True(live.World.Audio.PendingLoop);

        // battle.c:1849 always uses a 1.0s fade (0.5s out + 0.5s in), never replaying 0043's 0s/3s or 0077's 6s fade.
        live.World.Audio.Advance(0.5);
        Assert.Equal(expectedFinalMusicId, live.World.Audio.MusicId);
        live.World.Audio.Advance(0.5);
        Assert.Equal(AudioFadePhase.Idle, live.World.Audio.FadePhase);
        Assert.Equal(expectedFinalPlaying, live.World.Audio.IsPlaying);
        if (expectedFinalPlaying)
            Assert.True(live.World.Audio.Loop);
    }

    [Theory]
    [InlineData("fadeOut", 0x50, 0)]
    [InlineData("fadeOut", 0x50, 3)]
    [InlineData("fadeIn", 0x51, 65535)]
    [InlineData("sceneFade", 0x93, -2)]
    [InlineData("fadeScene", 0x73, 1)]
    [InlineData("fadeToScene", 0x9B, 0)]
    [InlineData("toggleDayNightPalette", 0x80, 0)]
    [InlineData("toggleDayNightPalette", 0x80, 1)]
    [InlineData("colorFade", 0x8C, 0)]
    [InlineData("redraw", 5, 2)]
    public void Private_screen_transitions_keep_the_existing_spec_and_ordered_palette_facts(string op, int opcode, int argument)
    {
        JsonObject fields = op switch
        {
            "fadeOut" or "fadeIn" => new() { ["delay"] = argument },
            "sceneFade" => new() { ["step"] = argument },
            "fadeScene" => new() { ["speed"] = argument },
            "toggleDayNightPalette" => new() { ["paletteOnly"] = argument },
            "colorFade" => new() { ["color"] = 7, ["delay"] = argument, ["fromColor"] = 1 },
            "redraw" => new() { ["delayUnits"] = argument, ["updateGestures"] = 0 },
            _ => new()
        };
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x8B, "setPalette", new() { ["paletteId"] = 7 }),
            Command(4, 0x53, "useDayPalette", new()),
            Command(5, opcode, op, fields), Command(6, 0, "end", new() { ["mode"] = "keep" }),
            Command(20, 0x50, "fadeOut", new() { ["delay"] = 0 }),
            Command(21, 0, "end", new() { ["mode"] = "keep" }));
        WorldCommitFixture Prepare()
        {
            var fixture = WorldCommitFixture.Create(scripts);
            fixture.World.SetPalette(4);
            fixture.World.SetNightPalette(true);
            if (op == "redraw")
            {
                fixture.Trigger.StartAtAddress(20, 0);
                Assert.Equal("fadeOut", fixture.Trigger.PendingTransition!.Kind);
                Assert.True(fixture.Trigger.AcknowledgeTransition(fixture.Trigger.PendingTransition.Id));
                Assert.True(fixture.World.NeedToFadeIn);
            }
            return fixture;
        }
        ScreenTransitionSpec expected = op switch
        {
            "fadeOut" => ScreenTransitionSpec.FadeOut(argument, 7, false),
            "fadeIn" => ScreenTransitionSpec.FadeIn(argument, 7, false),
            "sceneFade" => ScreenTransitionSpec.SceneFade(argument, 7, false),
            "fadeScene" => ScreenTransitionSpec.FadeScene(argument, 7, false),
            "fadeToScene" => ScreenTransitionSpec.FadeToScene(7, false),
            "toggleDayNightPalette" => ScreenTransitionSpec.ToggleDayNightPalette(argument != 0, 7, true),
            "colorFade" => ScreenTransitionSpec.ColorFade(7, argument, true, 7, false),
            _ => ScreenTransitionSpec.FadeIn(1, 7, false)
        };
        var reference = Prepare();
        using var referenceRandom = reference.Random;
        reference.Trigger.StartAtAddress(3, 0);
        Assert.Equal(op, reference.Trigger.PendingTransition!.Kind);
        Assert.Equal(expected, reference.Trigger.PendingTransition.ScreenTransition);
        Assert.True(reference.Trigger.AcknowledgeTransition(reference.Trigger.PendingTransition.Id));
        var live = Prepare();
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        Assert.Equal(op, request.Session.PendingPause!.Kind);
        Assert.Equal(4, live.World.PaletteId);
        Assert.True(live.World.NightPalette);
        Assert.Equal(op == "redraw", live.World.NeedToFadeIn);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(reference.World.PaletteId, live.World.PaletteId);
        Assert.Equal(reference.World.NightPalette, live.World.NightPalette);
        Assert.Equal(reference.World.NeedToFadeIn, live.World.NeedToFadeIn);
        Assert.Equal(reference.World.PendingPaletteApply, live.World.PendingPaletteApply);
    }

    [Theory]
    [InlineData("avatar")]
    [InlineData("addMagic")]
    [InlineData("removeMagic")]
    public void Active_role_enemy_end_writes_survive_settlement_and_the_owned_merge(string mutation)
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            mutation == "avatar"
                ? Command(3, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 1, ["field"] = 0, ["value"] = 321 })
                : Command(3, mutation == "addMagic" ? 0x55 : 0x56, mutation,
                    new() { ["magicId"] = 40, ["roleOperand"] = 1 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts, activeMagics: mutation == "removeMagic"
            ? new[] { 40 }.Concat(new int[31]).ToArray() : null);
        using var random = live.Random;
        var original = live.Roles.Roles[0];
        bool Expected(BattleRoleSnapshot role) => mutation switch
        {
            "avatar" => role.Avatar == 321,
            "addMagic" => role.Magics.Contains(40),
            _ => !role.Magics.Contains(40)
        };
        Assert.False(Expected(original));
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        Assert.Contains(request.Session.Events, e => e.Script?.ScriptAddress == 4
            && Expected(e.State.Roles.Single(role => role.RoleId == 0)));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.True(Expected(result.State.Roles.Single(role => role.RoleId == 0)),
            "Private active role script writes must survive the lifecycle settlement.");
        Assert.Same(original, live.Roles.Roles[0]);
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.True(Expected(live.Roles.Roles[0]));
        Assert.Equal((125, 35), (live.Roles.Roles[0].Hp, live.Roles.Roles[0].Mp));
        Assert.Equal(1, live.Roles.Roles[0].HiddenExperience["attack"].Count);
    }

    [Theory]
    [InlineData("avatar")]
    [InlineData("addMagic")]
    [InlineData("removeMagic")]
    public void Active_role_combat_script_writes_survive_the_action_and_victory(string mutation)
    {
        var scripts = Scripts(mutation == "avatar"
                ? Command(3, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 1, ["field"] = 0, ["value"] = 321 })
                : Command(3, mutation == "addMagic" ? 0x55 : 0x56, mutation,
                    new() { ["magicId"] = mutation == "addMagic" ? 41 : 40, ["roleOperand"] = 1 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 3);
        bool Expected(BattleRoleSnapshot role) => mutation switch
        {
            "avatar" => role.Avatar == 321,
            "addMagic" => role.Magics.Contains(41),
            _ => !role.Magics.Contains(40)
        };
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
        Assert.True(battle.Advance());
        Assert.Contains(battle.Events, e => e.Script?.ScriptAddress == 4
            && Expected(e.State.Roles.Single(role => role.RoleId == 0)));
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.True(Expected(result.State.Roles.Single(role => role.RoleId == 0)),
            "Private active role script writes must survive the combat action.");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Active_role_script_magic_changes_reach_the_next_command_catalog(bool learn)
    {
        int magic = learn ? 41 : 40;
        var scripts = Scripts(Command(3, learn ? 0x55 : 0x56, learn ? "addMagic" : "removeMagic",
                new() { ["magicId"] = magic, ["roleOperand"] = 1 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 3, enemy: new(7, 0, 10000, 0, 0, 0, 1));
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        for (int action = 0; action < 8 && battle.Current.Phase == ClassicBattlePhase.Resolving; action++)
        {
            Assert.True(battle.Advance());
            battle.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Phase);
        Assert.Null(battle.Result);
        Assert.Contains(battle.Events, e => e.Script?.ScriptAddress == 4);
        Assert.Equal(learn, battle.State.Roles.Single(role => role.RoleId == 0).Magics.Contains(magic));
        Assert.True(battle.QueryCommands(0).Options.Any(option => option.Command.Kind == BattleCommandKind.Magic
                && option.Command.ObjectId == magic) == learn,
            "Private script magic changes must reach the next formal command catalog.");
        if (learn)
        {
            battle.SelectMagic(0, magic, 0);
            Assert.Equal(ClassicBattlePhase.Resolving, battle.Current.Phase);
            Assert.True(battle.Advance());
        }
        else
        {
            string before = BattleSetupJson.Serialize(setup with { State = battle.State });
            var error = Assert.Throws<InvalidOperationException>(() => battle.SelectMagic(0, magic, 0));
            Assert.Equal("This player command is not available at the current selection boundary.", error.Message);
            Assert.Equal(before, BattleSetupJson.Serialize(setup with { State = battle.State }));
        }
    }

    [Fact]
    public void Active_role_writes_are_visible_to_the_next_owned_enemy_end_before_recovery()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 1, ["field"] = 0, ["value"] = 321 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts, battleEndScripts: [3, 6]);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 28);
        var battle = live.Trigger.PendingBattle!.Session;
        for (int target = 0; target < 2; target++)
        {
            battle.SelectAttack(0, target);
            Assert.True(battle.Advance());
            for (int action = 0; action < 8 && battle.Current.Phase == ClassicBattlePhase.Resolving; action++)
            {
                Assert.True(battle.Advance());
                battle.AcknowledgeRoundBoundary();
            }
        }
        Assert.Equal(("battleEnd", 3, 0), (battle.PendingPause!.Kind, battle.PendingPause.ScriptAddress, battle.PendingPause.Caller));
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.Equal(("battleEnd", 6, 1), (battle.PendingPause!.Kind, battle.PendingPause.ScriptAddress, battle.PendingPause.Caller));
        Assert.Equal(321, battle.State.Roles.Single(role => role.RoleId == 0).Avatar);
        Assert.Equal(0, live.Roles.Roles[0].Avatar);
        Assert.Null(battle.Result);
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.Equal(321, battle.Result!.State.Roles.Single(role => role.RoleId == 0).Avatar);
    }

    [Fact]
    public void Active_role_hook_metadata_and_magic_keep_the_live_action_counts_and_recovery()
    {
        var scripts = Scripts(
            Command(1, 0x1A, "setPlayerStat", new() { ["roleOperand"] = 6, ["field"] = 0, ["value"] = 321 }),
            Command(2, 0x55, "addMagic", new() { ["magicId"] = 41, ["roleOperand"] = 6 }),
            Command(3, 0x21, "inflictDamageToEnemy", new() { ["scope"] = 1, ["damage"] = 1000 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1, enemy: new(7, 0, 1000, 1000, 0, 1000, 1));
        setup = setup with { State = setup.State with { PartyRoleIds = [0, 5],
            Roles = setup.State.Roles.Select(role => role with { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1,
                CoveredByRoleId = role.RoleId == 0 ? 5 : 0 }).ToArray(),
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        battle.SelectDefend(1);
        Assert.True(battle.Advance());
        Assert.Equal("roleHook", battle.PendingPause!.Kind);
        var counts = battle.Current.Players.ToDictionary(player => player.RoleId, player => player.Counts);
        Assert.All(counts.Values, count => Assert.Equal((0, 0), (count.Attack, count.Health)));
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(321, result.State.Roles.Single(role => role.RoleId == 5).Avatar);
        Assert.Contains(41, result.State.Roles.Single(role => role.RoleId == 5).Magics);
        Assert.Equal(new[] { 75, 125 }, result.State.Roles.Select(role => role.Hp).Order());
        foreach (var role in result.State.Roles)
        {
            Assert.Equal(counts[role.RoleId].Attack, role.HiddenExperience["attack"].Count);
            Assert.Equal(counts[role.RoleId].Health, role.HiddenExperience["health"].Count);
        }
    }

    [Theory]
    [InlineData("zero-object")]
    [InlineData("object")]
    [InlineData("typed")]
    public void Enemy_object_identity_requires_positive_object_id_and_binds_script_bank(string identity)
    {
        var scripts = Scripts(Command(3, 0, "end", new() { ["mode"] = "keep" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts,
            enemy: new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { ObjectId = identity == "zero-object" ? 0 : 7 },
            enemyObjectScript: identity == "typed" ? 3 : 0);
        setup = setup with { State = setup.State with { ObjectScripts = [new(7, 1, 5)] } };
        if (identity == "zero-object")
        {
            Assert.Throws<InvalidDataException>(() => BattleSession.StartPresented(setup, data));
            return;
        }
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Equal(("battleEnd", 5), (battle.PendingPause!.Kind, battle.PendingPause.ScriptAddress));
        Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        Assert.NotNull(battle.Result);
        var zero = setup with { State = setup.State with { ObjectScripts = [new(7, 1, 0)] } };
        var disabled = BattleSession.StartPresented(zero, data);
        disabled.SelectAttack(0, 0);
        Assert.True(disabled.Advance());
        Assert.Null(disabled.PendingPause);
        Assert.NotNull(disabled.Result);
    }

    [Theory]
    [InlineData("shake")]
    [InlineData("wave")]
    [InlineData("buffers")]
    [InlineData("rng-dialog")]
    [InlineData("redraw-rng")]
    [InlineData("fadeRed")]
    public void Private_screen_facts_and_ordered_buffer_intents_merge_like_the_existing_world_rules(string effect)
    {
        var body = effect switch
        {
            "shake" => new[] { Command(3, 0x35, "shakeScreen", new() { ["times"] = 3, ["level"] = 0 }),
                Command(4, 0x35, "shakeScreen", new() { ["times"] = 0, ["level"] = 2 }) },
            "wave" => new[] { Command(3, 0x71, "waveScreen", new() { ["level"] = 65535, ["progression"] = -1 }) },
            "buffers" => new[] { Command(3, 0xA6, "backupScreen", new()), Command(4, 0xA6, "backupScreen", new()),
                Command(5, 0x8E, "restoreScreen", new()) },
            "fadeRed" => new[] { Command(3, 0x4F, "fadeToRed", new()) },
            _ => new[] { Command(3, 0x3D, "setDialog", new() { ["box"] = "lower", ["portraitId"] = 1, ["color"] = 42, ["rngWord"] = 1 }),
                effect == "redraw-rng" ? Command(4, 5, "redraw", new() { ["delayUnits"] = 1, ["updateGestures"] = 0 }) : Command(4, 0x8E, "restoreScreen", new()) }
        };
        var scripts = Scripts(new[] {
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }) }.Concat(body)
            .Append(Command(3 + body.Length, 0, "end", new() { ["mode"] = "keep" })).ToArray());
        WorldCommitFixture Prepare()
        {
            var fixture = WorldCommitFixture.Create(scripts);
            fixture.World.SetScreenShake(2, 9);
            fixture.World.SetScreenWave(7, -1);
            Assert.Equal(new ScreenWaveFrame(6, 0, true), fixture.World.StepScreenWave());
            fixture.World.RequestScreenBackup();
            Assert.Equal(new[] { new ScreenBufferOperation(1, ScreenBufferOperationKind.Backup) }, fixture.World.DrainScreenBufferOperations());
            return fixture;
        }
        static string Facts(DynamicEventWorld world) => JsonSerializer.Serialize(new {
            world.ShakeTime, world.ShakeLevel, world.ScreenWave, world.ScreenWaveProgression, world.ScreenWavePhase,
            world.HasScreenBackup, world.ScreenBackupRevision, world.ScreenRestoreRevision, world.ScreenRefreshRevision,
            world.ScreenClearRevision, world.LastFadeToRedSpec });
        var reference = Prepare();
        using var referenceRandom = reference.Random;
        reference.Trigger.StartAtAddress(3, 0);
        if (effect == "fadeRed")
        {
            var red = Assert.IsType<TriggerTransitionRequest>(reference.Trigger.PendingTransition);
            Assert.Equal("fadeToRed", red.Kind);
            Assert.Same(reference.World.LastFadeToRedSpec, red.ScreenTransition);
            Assert.True(reference.Trigger.AcknowledgeTransition(red.Id));
        }
        else if (reference.Trigger.PendingTransition is { } transition)
        {
            Assert.Equal("redraw", transition.Kind);
            Assert.True(transition.RestoreRngBackup);
            Assert.True(reference.Trigger.AcknowledgeTransition(transition.Id));
        }
        Assert.Equal(TriggerScriptPhase.Completed, reference.Trigger.Phase);
        if (effect == "shake") Assert.Equal((0, 2, 1), (reference.World.ShakeTime, reference.World.ShakeLevel, reference.World.ScreenRefreshRevision));
        if (effect == "wave") Assert.Equal((65535, -1, 1), (reference.World.ScreenWave, reference.World.ScreenWaveProgression, reference.World.ScreenWavePhase));
        if (effect == "buffers") Assert.Equal((3, 1, 1), (reference.World.ScreenBackupRevision, reference.World.ScreenRestoreRevision, reference.World.ScreenRefreshRevision));
        if (effect is "rng-dialog" or "redraw-rng") Assert.Equal((2, 1, 1), (reference.World.ScreenBackupRevision, reference.World.ScreenRestoreRevision, reference.World.ScreenRefreshRevision));
        if (effect == "fadeRed") Assert.Equal(ScreenTransitionSpec.FadeToRed(0, false), reference.World.LastFadeToRedSpec);
        var expectedOperations = reference.World.DrainScreenBufferOperations();
        var live = Prepare();
        using var random = live.Random;
        string opening = Facts(live.World);
        live.Trigger.StartAtAddress(1, 28);
        var request = live.Trigger.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal("battleEnd", request.Session.PendingPause!.Kind);
        Assert.True(request.Session.Acknowledge(request.Session.PendingPause.Sequence));
        if (effect == "fadeRed")
        {
            var red = Assert.IsType<BattlePause>(request.Session.PendingPause);
            Assert.Equal("fadeToRed", red.Transition!.Kind);
            Assert.Equal(opening, Facts(live.World));
            Assert.True(request.Session.Acknowledge(red.Sequence));
        }
        else if (effect == "redraw-rng")
        {
            var pause = Assert.IsType<BattlePause>(request.Session.PendingPause);
            Assert.Equal("redraw", pause.Kind);
            Assert.True(pause.Transition!.RestoreRngBackup);
            Assert.Equal(0, pause.Transition.Parameter);
            Assert.True(request.Session.Acknowledge(pause.Sequence));
        }
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Contains(result.Events, item => item.Script?.ScriptAddress == 3 + body.Length);
        Assert.Equal(opening, Facts(live.World));
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.True(Facts(reference.World) == Facts(live.World)
                && expectedOperations.SequenceEqual(live.World.DrainScreenBufferOperations()),
            "Private screen facts and ordered buffer intents must merge with the existing world rules.");
        if (effect is "buffers" or "rng-dialog") Assert.Equal(1, live.Trigger.ScreenRestoreCount);
        Assert.Contains(result.Events, item => item.Script?.Visual is not null);
        Assert.False(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Empty(live.World.DrainScreenBufferOperations());
    }

    private sealed record WorldCommitFixture(TriggerScriptSession Trigger, DynamicEventWorld World,
        RoleLiveState Roles, CashLiveState Cash, InventoryLiveState Inventory, BattleEquipmentState Equipment,
        PartyPoisonState Poisons, OriginalBattleRandom Random, IReadOnlyList<uint> MapCells, IReadOnlyList<SceneObject> InitialObjects)
    {
        internal static WorldCommitFixture Create(TriggerEventCollection scripts, bool includeShops = false,
            int scene1Teleport = 0, int scene2Teleport = 0, bool blockPlacement = false,
            int battleEndScript = 3, DialogueLanguagePackage? language = null, IReadOnlyList<int>? activeMagics = null,
            IReadOnlyList<int>? battleEndScripts = null)
        {
            var roles = new[] { Role(0), Role(5) };
            if (activeMagics is not null) roles[0] = roles[0] with { Magics = activeMagics };
            var sprite = new SceneSprite(17, Enumerable.Range(0, 12).Select(id => new SceneFrame(id, 20, 30)));
            var objects = new[] { new SceneObject(1, 144, 120, 1, 0, 0, 0, 0, 0, 0),
                new SceneObject(2, 200, 200, 1, 0, 0, 0, 0, 0, 0) };
            var mapCells = new uint[16384];
            if (blockPlacement) mapCells[905] = 0x2000; // (144,120) resolves to map cell (4,7,1).
            var rules = new StaticSceneRules(new SceneMap(101, mapCells, [new SceneFrame(0, 32, 16)]), [objects[0]]);
            var bundle = DynamicEventWorld.CreateNewGame(new(
                [new(1, 101, 0, scene1Teleport, 0, 1), new(2, 202, 0, scene2Teleport, 1, 2), new(3, 303, 0, 0, 2, 2)],
                objects, roles, sprite, rules));
            bundle.World.EnteringScene = false;
            var content = new TriggerBattleContent(roles,
                roles.Select(role => new ClassicBattlePlayer(role.RoleId, role.Hp, role.MaxHp, 1000, 1000, 1000)).ToArray(),
                roles.ToDictionary(role => role.RoleId, _ => Growth()),
                new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = (battleEndScripts ?? [battleEndScript])
                    .Select(entry => new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { Cash = 7, BattleEndScript = entry }).ToArray() },
                shopObjects: includeShops ? [new(30, 2, true, 0)] : null,
                stores: includeShops ? [new(1, new[] { 30 })] : null, allowFullRoster: true);
            var random = OriginalBattleRandom.FromState(0x12345678);
            var inventory = new InventoryLiveState([new(30, 4, 2)]);
            var cash = new CashLiveState(123);
            var equipment = BattleEquipmentState.Initialize(content);
            var poisons = new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());
            var trigger = TriggerScriptSession.ForSharedRoles(scripts, language ?? new DialogueLanguagePackage("zh-Hans", []),
                content, random, bundle.RoleLiveState, bundle.World, cashLiveState: cash, inventoryLiveState: inventory,
                equipmentState: equipment, partyPoisons: poisons);
            return new(trigger, bundle.World, bundle.RoleLiveState, cash, inventory, equipment, poisons, random,
                Array.AsReadOnly(mapCells), Array.AsReadOnly(objects));
        }

        internal string Observe(BattleResult? result = null) => System.Text.Json.JsonSerializer.Serialize(new
        {
            World.SceneId, World.EffectiveSceneId, World.EnteringScene, World.PendingSceneChange, World.PendingMapReload,
            Maps = World.Scenes.Values.OrderBy(row => row.SceneId).Select(row => new { row.SceneId, row.MapId }).ToArray(),
            World.Leader.X, World.Leader.Y, World.Leader.Layer, World.Leader.Direction, World.Leader.StepPhase,
            World.PartyTrail, World.PartyRoles, World.Followers, World.PartyMemberPoses, World.IsPartyWalking,
            World.PlayerSpriteNumbers, World.PendingPlayerSpriteReload,
            Roles = (result?.State.Roles ?? Roles.Roles.Values.OrderBy(role => role.RoleId).ToArray())
                .Select(role => role with { HiddenExperience = role.HiddenExperience.OrderBy(pair => pair.Key, StringComparer.Ordinal)
                    .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal) }).ToArray(),
            Cash = result?.State.Cash ?? Cash.Cash,
            Stock = result?.State.Inventory ?? Inventory.Slots.Where(slot => slot.ItemId != 0).ToArray(),
            Equipment = result?.State.Equipment ?? Equipment.Capture(),
            Random = result?.RandomState ?? Random.CurrentState
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Enemy_mp_drain_prevents_selection_or_downgrades_an_already_queued_spell(bool opening)
    {
        var scripts = Scripts(
            Command(1, 0x1C, "changeMp", new() { ["scope"] = 1, ["amount"] = -11 }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 3, magicCost: 10,
            enemy: new ClassicBattleEnemy(7, 0, 10000, 1, 1, 1000, 1)
                { TurnStartScript = opening ? 1 : 0, ReadyScript = opening ? 0 : 1 });
        setup = setup with { State = setup.State with
        {
            Roles = setup.State.Roles.Select(role => role with { Dexterity = 1 }).ToArray()
        } };
        var battle = BattleSession.StartHeadless(setup, data);
        if (opening)
        {
            Assert.Equal(9, battle.Current.Players[0].Mp);
            Assert.DoesNotContain(battle.QueryCommands(0).Options, o => o.Command.Kind == BattleCommandKind.Magic);
        }
        else
        {
            battle.SelectMagic(0, 40, 0);
            Assert.True(battle.Advance());
            Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
            Assert.Equal(9, battle.Current.Players[0].Mp);
            Assert.True(battle.Advance());
            Assert.Equal(1, battle.Current.Players[0].Counts.Attack);
            Assert.Null(battle.Current.LastAction!.MagicObjectId);
        }
        Assert.Equal(9, battle.State.Roles.Single(role => role.RoleId == 0).Mp);
        Assert.Equal(20, battle.State.Roles.Single(role => role.RoleId == 5).Mp);
    }

    [Fact]
    public void Opening_choice_resumes_before_selection_and_can_finish_without_an_action()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 1, ["to"] = "L0002" }),
            Command(2, 0x0A, "confirmNoJump", new() { ["to"] = "L0004" }),
            Command(3, 0x89, "setBattleResult", new() { ["result"] = 1 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, enemy: new ClassicBattleEnemy(7, 0, 100, 1, 1, 1, 1) { TurnStartScript = 1 });
        var battle = BattleSession.StartPresented(setup, data);

        var pause = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal("choice", pause.Kind);
        Assert.Null(battle.Current.SelectingPlayerIndex);
        Assert.False(battle.Advance());
        Assert.True(battle.SelectChoice(pause.Sequence, true));
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Lost, result.Outcome);
        Assert.Equal(21, result.BranchAddress);
        Assert.Equal(124u, result.State.Cash);
        Assert.Equal(0, battle.Current.Round);
        Assert.DoesNotContain(result.Events, e => e.Kind == "action");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Round_boundary_after_public_advance_finishes_statuses_and_action_before_next_turn_start(bool paralyzed)
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 1, ["to"] = "L0002" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x2D, "setStatusPlayer", new() { ["status"] = (int)BattleStatus.Paralyzed, ["rounds"] = 2 }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts,
            enemy: new ClassicBattleEnemy(7, 0, 1000, 1, 1000, paralyzed ? 1000 : 1, 1)
                { TurnStartScript = 1, ReadyScript = paralyzed ? 3 : 0 });
        var role = setup.State.Roles.Single(row => row.RoleId == 0) with
        {
            Hp = 1000, MaxHp = 1000, Attack = 1, Defense = 1000, Dexterity = paralyzed ? 1 : 1000
        };
        setup = setup with { State = setup.State with
        {
            Roles = [role, setup.State.Roles.Single(row => row.RoleId == 5)],
            Poisons = [new(0, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())]
        } };
        var battle = BattleSession.StartHeadless(setup, data);
        if (paralyzed) battle.SelectDefend(0);
        else battle.SelectAutoBattle();
        Assert.Equal(1, battle.Current.Round);
        for (int step = 0; step < 8 && battle.Current.Round == 1 && battle.PendingPause?.Kind != "roundBoundary"; step++)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.True(battle.PendingPause is { Kind: "roundBoundary" },
            "The completed Core round must be observable before any next-round turn-start effects.");
        Assert.Equal(1, battle.Current.Round);
        Assert.Equal(124u, battle.State.Cash); // Opening only; round two has not started.
        Assert.Contains(battle.Events, item => item.Kind == "action" && item.Combat.Round == 1
            && item.Combat.LastAction?.Attacker == ClassicBattleSide.Enemy);
        Assert.Equal(paralyzed ? 0 : 1, battle.Current.Players[0].Counts.Attack);
        Assert.Equal(paralyzed ? 1 : 0, battle.Current.Players[0].Statuses.ElementAtOrDefault((int)BattleStatus.Paralyzed));
        Assert.Equal(battle.Current.Players[0].Hp, battle.State.Roles.Single(row => row.RoleId == 0).Hp);
        Assert.Equal(battle.Current.Players[0].Statuses.ElementAtOrDefault((int)BattleStatus.Paralyzed),
            battle.State.Roles.Single(row => row.RoleId == 0).Statuses[(int)BattleStatus.Paralyzed]);
        Assert.False(battle.Advance());
    }

    [Fact]
    public void Round_boundary_after_last_action_role_hook_ack_keeps_the_complete_action_and_owned_state()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 1, ["to"] = "L0002" }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 3,
            enemy: new ClassicBattleEnemy(7, 0, 1000, 1000, 1000, 1, 1) { TurnStartScript = 1 });
        var first = setup.State.Roles.Single(row => row.RoleId == 0) with
            { Attack = 1, Defense = 0, Dexterity = 100, CoveredByRoleId = 5 };
        var second = setup.State.Roles.Single(row => row.RoleId == 5) with
            { Hp = 100, Attack = 1, Defense = 0, Dexterity = 100, CoveredByRoleId = 0 };
        setup = setup with { State = setup.State with
        {
            PartyRoleIds = [0, 5], Roles = [first, second],
            Poisons = [new(0, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()),
                new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())]
        } };
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectDefend(0);
        battle.SelectDefend(1);
        for (int step = 0; step < 8 && battle.PendingPause?.Kind != "roleHook"; step++) Assert.True(battle.Advance());
        Assert.Equal("roleHook", battle.PendingPause?.Kind);
        Assert.Equal(3, battle.Events.Count(item => item.Kind == "action"));
        Assert.Equal(ClassicBattleSide.Enemy, battle.Current.LastAction!.Attacker);
        Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
        Assert.True(battle.PendingPause is { Kind: "roundBoundary" },
            "The last-action role-hook acknowledgement must stop after the completed round and before next-turn effects.");
        Assert.Equal(1, battle.Current.Round);
        Assert.Equal(124u, battle.State.Cash); // Opening only; round two has not started.
        Assert.Equal(3, battle.Events.Count(item => item.Kind == "action"));
        Assert.Single(battle.Current.Players.Where(player => player.Hp == 0));
        foreach (var player in battle.Current.Players)
            Assert.Equal(player.Hp, battle.State.Roles.Single(row => row.RoleId == player.RoleId).Hp);
        Assert.False(battle.Advance());
    }

    [Fact]
    public void Round_boundary_last_allowed_victory_keeps_its_full_action_and_postbattle_receipts()
    {
        var scripts = Scripts(
            Command(3, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0004" }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 3);
        var battle = BattleSession.StartPresented(setup, data);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.Equal(1, battle.Current.Round);
        Assert.Equal("battleEnd", battle.PendingPause?.Kind);
        for (int step = 0; step < 16 && battle.Result is null; step++)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(130u, result.State.Cash);
        Assert.Equal(1, battle.Current.Round);
        Assert.Contains(result.Events, item => item.Kind == "action" && item.Combat.LastAction is { Damage: > 0 });
        Assert.DoesNotContain(result.Events, item => item.Pause?.Kind == "roundBoundary");
        Assert.True(battle.OwnsResult(result));
    }

    [Fact]
    public void Minimal_capture_excludes_unrelated_world_objects_and_scenes_and_keeps_only_referenced_conditions()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x94, "stateMatchJump", new() { ["eventObjectId"] = 42, ["state"] = 1, ["to"] = "L0005" }),
            Command(4, 0, "end", new() { ["mode"] = "keep" }),
            Command(5, 0x1E, "changeCash", new() { ["amount"] = 11, ["to"] = "L0006" }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var roles = new[] { Role(0), Role(5) };
        var sprite = new SceneSprite(17, Enumerable.Range(0, 12).Select(id => new SceneFrame(id, 20, 30)));
        var objects = Enumerable.Range(1, 500)
            .Select(id => new SceneObject((ushort)id, 144, 120, (short)(id == 42 ? 1 : 0), 0, 0, 0, 0, 0, 0))
            .ToArray();
        var rules = new StaticSceneRules(new SceneMap(101, new uint[16384], [new SceneFrame(0, 32, 16)]), [objects[0]]);
        var bundle = DynamicEventWorld.CreateNewGame(new(
            Enumerable.Range(1, 60).Select(id => new CampaignSceneDefinition(id, 100 + id, 0, id == 1 ? 10 : 0, 0, 1)).ToArray(),
            objects, roles, sprite, rules));
        var content = new TriggerBattleContent(roles,
            roles.Select(role => new ClassicBattlePlayer(role.RoleId, role.Hp, role.MaxHp, 1000, 1000, 1000)).ToArray(),
            roles.ToDictionary(role => role.RoleId, _ => Growth()),
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
            {
                [18] = [new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { BattleEndScript = 3 }]
            },
            allowFullRoster: true);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var trigger = TriggerScriptSession.ForSharedRoles(scripts, new DialogueLanguagePackage("zh-Hans", []),
            content, random, bundle.RoleLiveState, bundle.World,
            cashLiveState: new CashLiveState(100), inventoryLiveState: new InventoryLiveState([]),
            equipmentState: BattleEquipmentState.Initialize(content),
            partyPoisons: new PartyPoisonState([0], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>()));
        trigger.StartAtAddress(1, 1);
        var setup = Assert.IsType<TriggerBattleRequest>(trigger.PendingBattle).Setup;
        string json = BattleSetupJson.Serialize(setup);
        Assert.NotNull(setup.State.ExternalConditions);
        var capturedState = Assert.Single(setup.State.ExternalConditions!.ObjectStates);
        Assert.Equal(new BattleExternalObjectState(42, 1), capturedState);
        Assert.Empty(setup.State.ExternalConditions.SceneTeleports);
        Assert.Empty(setup.State.ExternalConditions.TriggerIdleCounts);
        Assert.True(json.Length < 20_000, $"Minimal BattleSetup JSON should be tiny, got {json.Length} bytes.");
    }

    [Fact]
    public void World_write_only_commands_continue_without_snapshot_and_preserve_read_after_write_and_world_replay()
    {
        var scripts = Scripts(
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(3, 0x49, "setState", new() { ["eventObjectId"] = 2, ["state"] = 5 }),
            Command(4, 0x94, "stateMatchJump", new() { ["eventObjectId"] = 2, ["state"] = 5, ["to"] = "L0006" }),
            Command(5, 0, "end", new() { ["mode"] = "keep" }),
            Command(6, 0x1E, "changeCash", new() { ["amount"] = 9, ["to"] = "L0007" }),
            Command(7, 0x59, "changeScene", new() { ["sceneId"] = 2 }),
            Command(8, 0, "end", new() { ["mode"] = "keep" }));
        var live = WorldCommitFixture.Create(scripts, battleEndScript: 3);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 1);
        var request = Assert.IsType<TriggerBattleRequest>(live.Trigger.PendingBattle);
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        while (request.Session.PendingPause is { } pause) Assert.True(request.Session.Acknowledge(pause.Sequence));
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(139u, result.State.Cash);
        Assert.Contains(result.State.WorldEffects, e => e.Op == "setState");
        Assert.Contains(result.State.WorldEffects, e => e.Op == "changeScene");
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
        Assert.Equal(5, live.World.AllObjects.Single(o => o.Id == 2).State);
        Assert.Equal(2, live.World.PendingSceneChange?.TargetSceneId);
    }

    [Fact]
    public void Headless_and_presentation_modes_produce_identical_event_hash_and_state()
    {
        var scripts = Scripts(
            Command(1, 0xFFFF, "showDialog", new() { ["messageId"] = 61, ["descriptionLineWord"] = 0 }),
            Command(2, 0x50, "fadeOut", new() { ["delay"] = 1 }),
            Command(3, 0x43, "setMusic", new() { ["musicId"] = 9, ["mode"] = 0 }),
            Command(4, 0x92, "showMagicCastAnimation", new() { ["playerOperand"] = 1 }),
            Command(5, 0x1E, "changeCash", new() { ["amount"] = 15, ["to"] = "L0006" }),
            Command(6, 0, "end", new() { ["mode"] = "keep" }));
        var language = new DialogueLanguagePackage("zh-Hans", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("Hi")])]);
        var (setup, data, _) = Input(scripts, magicScript: 1, language: language);

        var headless = BattleSession.StartHeadless(setup, data);
        headless.SelectMagic(0, 40, 0);
        Assert.True(headless.Advance());
        Assert.Null(headless.PendingPause);
        var headlessResult = Assert.IsType<BattleResult>(headless.Result);

        var presented = BattleSession.StartPresented(setup, data);
        presented.SelectMagic(0, 40, 0);
        Assert.True(presented.Advance());
        int pauses = 0;
        while (presented.PendingPause is { } pause)
        {
            pauses++;
            Assert.True(presented.Acknowledge(pause.Sequence));
        }
        Assert.True(pauses >= 3);
        var presentedResult = Assert.IsType<BattleResult>(presented.Result);

        Assert.Equal(headlessResult.EventHash, presentedResult.EventHash);
        Assert.Equal(headlessResult.Outcome, presentedResult.Outcome);
        Assert.Equal(headlessResult.RandomState, presentedResult.RandomState);
        Assert.Equal(headlessResult.State.Cash, presentedResult.State.Cash);
        Assert.Equal(headlessResult.State.WorldEffects, presentedResult.State.WorldEffects);
    }

    [Theory]
    [InlineData(true, 133u)]
    [InlineData(false, 123u)]
    public void In_battle_confirm_choice_suspends_in_headless_mode_and_branches_deterministically(bool confirm, uint expectedCash)
    {
        var scripts = Scripts(
            Command(1, 0x0A, "confirmNoJump", new() { ["to"] = "L0003" }),
            Command(2, 0x1E, "changeCash", new() { ["amount"] = 10, ["to"] = "L0003" }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        var pause = Assert.IsType<BattlePause>(battle.PendingPause);
        Assert.Equal("choice", pause.Kind);
        Assert.Equal(BattlePauseCategory.Choice, pause.Category);
        Assert.NotNull(pause.Choice);
        Assert.True(battle.SelectChoice(pause.Sequence, confirm));
        Assert.Null(battle.PendingPause);
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(expectedCash, result.State.Cash);
    }

    [Fact]
    public void Every_registered_world_effect_op_has_an_explicit_world_replay_handler()
    {
        var specs = new Dictionary<string, (int Opcode, Func<JsonObject> Fields)>(StringComparer.Ordinal)
        {
            ["setMusic"] = (0x43, () => new() { ["musicId"] = 1, ["mode"] = 0 }),
            ["stopMusic"] = (0x77, () => new() { ["fadeUnits"] = 0 }),
            ["playCdMusic"] = (0xA3, () => new() { ["track"] = 1, ["musicId"] = 1 }),
            ["setBattleMusic"] = (0x45, () => new() { ["battleMusicId"] = 2 }),
            ["playSound"] = (0x47, () => new() { ["soundId"] = 3 }),
            ["shakeScreen"] = (0x35, () => new() { ["times"] = 1, ["level"] = 1 }),
            ["waveScreen"] = (0x71, () => new() { ["level"] = 2, ["progression"] = 0 }),
            ["fadeToRed"] = (0x4F, () => new()),
            ["useDayPalette"] = (0x53, () => new()),
            ["useNightPalette"] = (0x54, () => new()),
            ["setPalette"] = (0x8B, () => new() { ["paletteId"] = 1 }),
            ["toggleDayNightPalette"] = (0x80, () => new() { ["paletteOnly"] = 0 }),
            ["fadeOut"] = (0x50, () => new() { ["delay"] = 1 }),
            ["fadeIn"] = (0x51, () => new() { ["delay"] = 1 }),
            ["sceneFade"] = (0x93, () => new() { ["step"] = 1 }),
            ["fadeScene"] = (0x73, () => new() { ["speed"] = 1 }),
            ["fadeToScene"] = (0x9B, () => new()),
            ["colorFade"] = (0x8C, () => new() { ["color"] = 1, ["delay"] = 1, ["fromColor"] = 0 }),
            ["redraw"] = (0x05, () => new() { ["delayUnits"] = 1, ["updateGestures"] = 0 }),
            ["setPlayingRng"] = (0x36, () => new() { ["rngId"] = 1 }),
            ["playRng"] = (0x37, () => new() { ["startFrame"] = 0, ["endFrame"] = 1, ["speed"] = 16 }),
            ["backupScreen"] = (0xA6, () => new()),
            ["restoreScreen"] = (0x8E, () => new()),
            ["showFbp"] = (0x76, () => new() { ["fbpId"] = 1, ["fade"] = 0 }),
            ["setDialog"] = (0x3D, () => new() { ["box"] = "lower", ["portraitId"] = 0, ["color"] = 42, ["rngWord"] = 0 }),
            ["setObjectScript"] = (0x90, () => new() { ["objectId"] = 40, ["value"] = 0, ["slotIndex"] = 1 }),
            ["setParty"] = (0x75, () => new() { ["roleId0"] = 1, ["roleId1"] = 6, ["roleId2"] = 0 }),
            ["setPlayerSprite"] = (0x65, () => new() { ["playerRole"] = 5, ["spriteNum"] = 17, ["reload"] = 0 }),
            ["setBattlefield"] = (0x4A, () => new() { ["battlefieldId"] = 2 }),
            ["syncState"] = (0x6F, () => new() { ["eventObjectId"] = 2, ["state"] = 1 }),
            ["setState"] = (0x49, () => new() { ["eventObjectId"] = 2, ["state"] = 5 }),
            ["setStateRange"] = (0x9A, () => new() { ["fromEventObjectId"] = 1, ["toEventObjectId"] = 2, ["state"] = 1 }),
            ["hide"] = (0x52, () => new() { ["frames"] = 1 }),
            ["setSceneScripts"] = (0x6D, () => new() { ["sceneId"] = 1, ["onEnter"] = 0, ["onTeleport"] = 0 }),
            ["changeScene"] = (0x59, () => new() { ["sceneId"] = 2 }),
            ["changeSceneMap"] = (0x99, () => new() { ["sceneId"] = 1, ["mapNum"] = 102 }),
            ["setAutoEntry"] = (0x24, () => new() { ["eventObjectId"] = 2, ["entry"] = 0 }),
            ["setTriggerEntry"] = (0x25, () => new() { ["eventObjectId"] = 2, ["entry"] = 0 }),
            ["setTriggerMode"] = (0x40, () => new() { ["eventObjectId"] = 2, ["mode"] = 1 }),
            ["setObjectPosition"] = (0x13, () => new() { ["eventObjectId"] = 2, ["x"] = 10, ["y"] = 10 }),
            ["setObjectPositionRelativeToParty"] = (0x12, () => new() { ["eventObjectId"] = 2, ["xOffset"] = 1, ["yOffset"] = 1 }),
            ["setObjectGesture"] = (0x14, () => new() { ["frame"] = 0 }),
            ["setObjectFacing"] = (0x16, () => new() { ["eventObjectId"] = 2, ["direction"] = 0, ["frame"] = 0 }),
            ["setObjectLayer"] = (0x7E, () => new() { ["eventObjectId"] = 2, ["layer"] = 0 }),
            ["moveObject"] = (0x7D, () => new() { ["eventObjectId"] = 2, ["xOffset"] = 0, ["yOffset"] = 0 }),
            ["nullifyObject"] = (0x4B, () => new()),
            ["walkStep"] = (0x0B, () => new() { ["direction"] = 0 }),
            ["face"] = (0x0F, () => new() { ["direction"] = 0, ["frame"] = 0 }),
            ["walkNpcStep"] = (0x6C, () => new() { ["eventObjectId"] = 2, ["xOffset"] = 0, ["yOffset"] = 0 }),
            ["animateObject"] = (0x87, () => new() { ["eventObjectId"] = 2 }),
            ["setPartyPos"] = (0x46, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["setPartyFacing"] = (0x15, () => new() { ["direction"] = 0, ["gesture"] = 0, ["memberIndex"] = 0 }),
            ["moveParty"] = (0x6E, () => new() { ["xOffset"] = 0, ["yOffset"] = 0, ["layerUnits"] = 0 }),
            ["gatherParty"] = (0xA1, () => new()),
            ["setFollower"] = (0x98, () => new() { ["spriteNum0"] = 17, ["spriteNum1"] = 0 }),
            ["moveViewport"] = (0x7F, () => new() { ["xOffset"] = 0, ["yOffset"] = 0, ["frames"] = 1 }),
            ["pauseEnemyChasing"] = (0x62, () => new() { ["cycles"] = 1 }),
            ["speedUpEnemyChasing"] = (0x63, () => new() { ["cycles"] = 1 }),
            ["waitUpdate"] = (0x09, () => new() { ["frames"] = 1, ["runTriggers"] = 0, ["updateGestures"] = 0 }),
            ["chasePlayer"] = (0x4C, () => new() { ["chaseRange"] = 8, ["speed"] = 2, ["floating"] = 0 }),
            ["walkTo"] = (0x10, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["walkToSlow"] = (0x11, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["walkToFast"] = (0x7C, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["walkToFastest"] = (0x82, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["partyWalkToSlow"] = (0x70, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["partyWalkTo"] = (0x7A, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["partyWalkToFast"] = (0x7B, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["rideEventObjectSlow"] = (0x3F, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["rideEventObject"] = (0x44, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 }),
            ["rideEventObjectFast"] = (0x97, () => new() { ["x"] = 10, ["y"] = 10, ["h"] = 0 })
        };
        Assert.Equal(BattleWorldEffects.SupportedOps.Order(), specs.Keys.Order());

        // Order syncState before setState, setPlayingRng before playRng, setDialog before restoreScreen.
        var orderedOps = new[] { "syncState", "setPlayingRng", "setDialog" }
            .Concat(specs.Keys.Where(k => k is not ("syncState" or "setPlayingRng" or "setDialog" or "nullifyObject")))
            .Append("nullifyObject")
            .ToArray();

        var commands = new List<JsonObject>
        {
            Command(1, 7, "startBattle", new() { ["enemyTeamId"] = 18, ["isBoss"] = true, ["lossTarget"] = null, ["fleeTarget"] = null }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }),
            Command(10, 4, "call", new() { ["to"] = "L000C", ["eventObjectId"] = 1 }),
            Command(11, 0, "end", new() { ["mode"] = "keep" })
        };
        int addr = 12;
        foreach (string op in orderedOps)
        {
            var (opcode, fields) = specs[op];
            commands.Add(Command(addr++, opcode, op, fields()));
        }
        commands.Add(Command(addr, 0, "end", new() { ["mode"] = "keep" }));

        var live = WorldCommitFixture.Create(Scripts(commands.ToArray()), battleEndScript: 10);
        using var random = live.Random;
        live.Trigger.StartAtAddress(1, 1);
        var request = Assert.IsType<TriggerBattleRequest>(live.Trigger.PendingBattle);
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        int guard = 128;
        while (request.Session.PendingPause is { } pause && guard-- > 0)
            Assert.True(request.Session.Acknowledge(pause.Sequence));
        Assert.True(guard > 0);
        var result = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Equal(BattleWorldEffects.SupportedOps.Order(),
            result.State.WorldEffects.Select(e => e.Op).Distinct(StringComparer.Ordinal).Order());
        Assert.True(live.Trigger.AcknowledgeBattle(request.Id, result));
    }

    private static (BattleSetup Setup, BattleDataRepository Data, BattleMagicRecord FixedMagic) Input(
        TriggerEventCollection? scripts = null, int battleEndScript = 0, int magicScript = 0,
        int friendDeathScript = 0, ClassicBattleEnemy? enemy = null, int poisonEnemyScript = 0,
        int enemyObjectScript = 0, IReadOnlyList<int>? storeZeroItems = null, DialogueLanguagePackage? language = null,
        bool includeShops = false, int magicCost = 0)
    {
        var active = Role(0) with { Magics = new[] { 40 }.Concat(new int[31]).ToArray() };
        var spectator = Role(5) with { Hp = 76, MagicPower = 321, Avatar = 987 };
        var fixedMagic = new BattleMagicRecord(10, 100, costMp: magicCost);
        var content = new TriggerBattleContent([active, spectator],
            [new ClassicBattlePlayer(0, active.Hp, active.MaxHp, 1000, 1000, 1000) { FriendDeathScript = friendDeathScript },
                new ClassicBattlePlayer(5, spectator.Hp, spectator.MaxHp, 30, 20, 10) { FriendDeathScript = friendDeathScript }],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = Growth(), [5] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
                { [18] = [(enemy ?? new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1)) with { BattleEndScript = battleEndScript }] },
            magics: [fixedMagic],
            shopObjects: includeShops ? [new(30, 2, true, 0)] : null,
            stores: includeShops ? [new(1, new[] { 30 })] : null,
            allowFullRoster: true);
        var equipment = BattleEquipmentState.CreateEmpty();
        equipment.SetEffectRegisterField(5, 6, 74, 555);
        equipment.SetEffectRegisterField(5, 6, 23, 17);
        equipment.SetEffectRegisterField(5, 6, 4, 0);
        var poison = Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray();
        poison[15] = new(44, 9);
        var state = new BattleStateSnapshot([0], 0, [active, spectator],
            equipment.Capture() with { LastUnequippedItem = 89 }, [new(0, poison)],
            [new(30, 4, 2)], 123, [new(40, 1, 0)], [new(10, 543)],
            new(6, 12, false, 23, 19))
        {
            ExternalConditions = new BattleExternalConditions { ObjectStates = [new(23, 1)] }
        };
        var objects = new RuntimeObjectUnionTable(Enumerable.Range(0, 45)
            .Select(id => id == 40 && magicScript != 0
                ? new ObjectUnionRecord(id, ObjectUnionKind.Magic, Magic: new(10, magicScript, 99, 0, 10))
                : (id is 7 or 43) && enemyObjectScript != 0
                    ? new ObjectUnionRecord(id, ObjectUnionKind.Enemy, Enemy: new(7, 0, enemyObjectScript, enemyObjectScript, enemyObjectScript))
                : id == 44 ? new ObjectUnionRecord(id, ObjectUnionKind.Poison, Poison: new(1, 0, 0, poisonEnemyScript))
                : new ObjectUnionRecord(id, ObjectUnionKind.Undetermined)).ToArray());
        var repository = new BattleDataRepository(content, scripts, language ?? new DialogueLanguagePackage("zh-Hans", []), objects,
            storeZeroItems: storeZeroItems);
        return (new(1, repository.DataVersion, new(18, false, 3, 20, 21, 22, BattleSource.Story, BattleGoal.Win),
            0x12345678, state), repository, fixedMagic);
    }

    private static BattleRoleSnapshot Role(int id) => new(id, 2, 100, 150, 20, 50, new(5, 2, 17),
        new Dictionary<string, BattleExperienceSnapshot>
        {
            ["health"] = new(7, 3, 55), ["magic"] = new(7, 3, 55), ["attack"] = new(7, 3, 55),
            ["magicPower"] = new(7, 3, 55), ["defense"] = new(7, 3, 55),
            ["dexterity"] = new(7, 3, 55), ["flee"] = new(7, 3, 55)
        }, new int[6], new int[32], new int[9], 0, 1000, 0, 1000, 1000);

    private static ClassicBattleGrowthData Growth() => new(Enumerable.Repeat(100, 100).ToArray(), []);

    private static JsonObject Command(int address, int opcode, string op, JsonObject fields)
    {
        fields["label"] = $"L{address:X4}";
        fields["op"] = op;
        fields["next"] = $"L{address + 1:X4}";
        fields["source"] = new JsonObject { ["index"] = address, ["opcode"] = opcode, ["operands"] = new JsonArray(0, 0, 0) };
        return fields;
    }

    private static TriggerEventCollection Scripts(params JsonObject[] commands)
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
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = count, ["byteLength"] = count * 8, ["sha256"] = new string('a', 64)
            },
            ["files"] = new JsonArray("shared")
        };
        var file = new JsonObject
        {
            ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "shared",
            ["entries"] = new JsonArray(), ["commands"] = all
        };
        return TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["shared"] = file.ToJsonString() });
    }
}
