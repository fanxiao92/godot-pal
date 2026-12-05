using Pal.Core.Battle;
using Pal.Core.State;
using Pal.Core.Events;
using Pal.Core.Dialogue;
using Pal.Core.Exploration;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleSetupEntryTests
{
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
        Assert.Equal(100, trigger.PendingBattle!.Lifecycle.Current.Combat.Players[0].Hp);
        Assert.Equal(100, trigger.PendingBattle.Lifecycle.Current.Combat.Enemies[0].Hp);
        Assert.Equal(ClassicBattlePhase.Selecting, trigger.PendingBattle.Lifecycle.Current.Combat.Phase);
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
        Assert.Equal((6, 12, true, 23, 23, 320, 336, 2, 7, 3), (copy.State.Script.EffectiveSceneId,
            copy.State.Script.CollectValue, copy.State.Script.AutoBattle, copy.State.Script.Caller, copy.State.Script.LastCaller,
            copy.State.Script.LeaderX, copy.State.Script.LeaderY, copy.State.Script.LeaderDirection,
            copy.State.Script.LeaderLayer, copy.State.Script.LeaderStepPhase));
        Assert.Equal(new BattleSceneScript(6, 10, 11), Assert.Single(copy.State.Script.SceneScripts));
        Assert.Equal(new BattleEventObject(23, 300, 320, 0, 0, 0, 1, 9, 2, 4, 5, 0, 0), Assert.Single(copy.State.Script.Objects));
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
        Assert.False(BattleSession.Start(copy, data).Current.AutoBattle);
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
        var original = Play(BattleSession.Start(setup, data));
        var offline = Play(BattleSession.FromJson(BattleSetupJson.Serialize(setup), data.ExportJson()));
        Assert.Equal(original.EventHash, offline.EventHash);
    }

    [Theory]
    [InlineData(3, ClassicBattlePhase.Won, 20)]
    [InlineData(1, ClassicBattlePhase.Lost, 21)]
    [InlineData(65535, ClassicBattlePhase.Escaped, 22)]
    public void Script_forced_outcomes_in_role_hooks_settle_after_the_owned_receipt(int resultWord, ClassicBattlePhase outcome, int branch)
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            Command(2, 0x89, "setBattleResult", new() { ["result"] = resultWord }),
            Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, friendDeathScript: 1, enemy: new(7, 0, 1000, 1000, 0, 1000, 1));
        setup = setup with { State = setup.State with { PartyRoleIds = [0, 5],
            Roles = setup.State.Roles.Select(r => r with { Hp = 100, Attack = 1, Defense = 0, Dexterity = 1,
                CoveredByRoleId = r.RoleId == 0 ? 5 : 0 }).ToArray(),
            Poisons = [setup.State.Poisons[0], new(5, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())] } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectDefend(0);
        battle.SelectDefend(1);
        Assert.True(battle.Advance());
        Assert.Equal("roleHook", battle.PendingPause!.Kind);
        int receipt = battle.PendingPause.Sequence;
        Exception? rejected = Record.Exception(() => { battle.Acknowledge(receipt); });
        Assert.True(rejected is null, "Script-forced outcomes at role hooks must settle after their owned receipt.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(outcome, result.Outcome);
        Assert.Equal(resultWord, result.ScriptResultWord);
        Assert.Equal(branch, result.BranchAddress);
        Assert.Equal(130u, result.State.Cash);
        Assert.Equal(outcome == ClassicBattlePhase.Won ? new[] { 75, 125 } : new[] { 0, 100 },
            result.State.Roles.Select(r => r.Hp).Order().ToArray());
        Assert.Equal(1000, result.Events.Last().Combat.Enemies[0].Hp);
        Assert.False(battle.Acknowledge(receipt));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(65535)]
    public void Viewport_reset_keeps_its_zero_transition_parameter_and_sentinel_no_wait(int frames)
    {
        var scripts = Scripts(
            Command(1, 0x7F, "moveViewport", new() { ["xOffset"] = 0, ["yOffset"] = 0, ["frames"] = frames }),
            Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, magicScript: 1);
        setup = setup with { State = setup.State with { Script = setup.State.Script with { PartyOffsetX = 111, PartyOffsetY = 222 } } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        if (frames != 65535)
        {
            Assert.True(battle.PendingPause?.Transition?.Parameter == 0, "Viewport reset must preserve the zero transition parameter.");
            Assert.Equal("moveViewport", battle.PendingPause!.Kind);
            Assert.True(battle.Acknowledge(battle.PendingPause.Sequence));
        }
        else Assert.Null(battle.PendingPause);
        Assert.Equal(ClassicBattlePhase.Won, battle.Result!.Outcome);
        Assert.Equal(160, battle.Result.State.Script.PartyOffsetX);
        Assert.Equal(112, battle.Result.State.Script.PartyOffsetY);
        Assert.Equal(111, setup.State.Script.PartyOffsetX);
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
        var battle = BattleSession.Start(setup, data);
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
        var battle = BattleSession.Start(setup, data);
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
        var battle = BattleSession.Start(setup, data);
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
        var delayed = Play(BattleSession.Start(setup, data), true);
        var immediate = Play(BattleSession.FromJson(BattleSetupJson.Serialize(setup), data.ExportJson()), false);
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
        setup = setup with { State = setup.State with { Script = setup.State.Script with { LeaderLayer = 5 } } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => { battle.Advance(); });
        Assert.True(rejected is null, "Zero-facing and inactive-target branches must not require a caller object.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.True(result.State.Cash == 123, "Ignored scene changes must preserve later scene branches.");
        Assert.Equal(target == 7 ? 7 : 6, result.State.Script.EffectiveSceneId);
        Assert.True(result.State.Script.LeaderLayer == (target == 7 ? 0 : 5), "Only legal scene changes clear the party layer.");
        Assert.Equal(0, result.State.Script.Objects.Single().Direction);
        Assert.Equal(0, result.State.Script.Objects.Single().CurrentFrame);
        Assert.Equal(5, setup.State.Script.LeaderLayer);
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
        var battle = BattleSession.Start(setup, data);
        battle.SelectMagic(0, 40, 0);
        Exception? rejected = Record.Exception(() => { battle.Advance(); });
        Assert.True(rejected is null, "Captured collect value and versioned store zero must execute without a world.");
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.Equal(123u, result.State.Cash);
        Assert.Equal(4, result.State.Script.CollectValue);
        Assert.Contains(new InventorySlot(107, 1, 0), result.State.Inventory!);
        Assert.Equal(12, setup.State.Script.CollectValue);
        var offline = BattleSession.FromJson(BattleSetupJson.Serialize(setup), data.ExportJson());
        offline.SelectMagic(0, 40, 0);
        Assert.True(offline.Advance());
        Assert.Equal(result.EventHash, offline.Result!.EventHash);
    }

    [Fact]
    public void Transformed_enemy_uses_the_current_end_entry_before_recovery()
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
            ObjectScripts = [new(40, 1, 0), new(7, 0, 0), new(7, 1, 0), new(7, 2, 0),
                new(43, 0, 0), new(43, 1, 6), new(43, 2, 0)] } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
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
                new(43, 0, 0), new(43, 1, 0), new(43, 2, 0)]
        } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectMagic(0, 40, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.Advance());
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
        var battle = BattleSession.Start(setup, data);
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
        var original = BattleSession.Start(setup, data);
        var offline = BattleSession.FromJson(BattleSetupJson.Serialize(setup), package);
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
            BattleSession.FromJson(BattleSetupJson.Serialize(setup), changed));
        Assert.Contains("content hash mismatch", hashError.Message);
        var missing = setup with { DataVersion = setup.DataVersion + "-missing" };
        Assert.Contains("Unknown battle data version", Assert.Throws<InvalidDataException>(() =>
            BattleSession.FromJson(BattleSetupJson.Serialize(missing), package)).Message);
        Assert.Contains("Battle data package", Assert.Throws<InvalidDataException>(() =>
            BattleSession.FromJson(BattleSetupJson.Serialize(setup), "{}")).Message);
    }

    [Fact]
    public void Friend_death_hook_waits_then_applies_the_same_script_and_settlement_after_delayed_receipt()
    {
        var scripts = Scripts(
            Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            Command(2, 0x21, "inflictDamageToEnemy", new() { ["scope"] = 1, ["damage"] = 65535 }),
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
            var session = BattleSession.Start(setup, data);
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
    public void World_effects_update_values_before_later_facing_conditions()
    {
        var scripts = Scripts(
            Command(1, 0x46, "setPartyPos", new() { ["x"] = 10, ["y"] = 20, ["h"] = 1 }),
            Command(2, 0x81, "notFacingObjectJump", new() { ["eventObjectId"] = 23, ["zoneUnits"] = 1, ["to"] = "L0004" }),
            Command(3, 0x1E, "changeCash", new() { ["amount"] = 20, ["to"] = "L0004" }),
            Command(4, 0x13, "setObjectPosition", new() { ["eventObjectId"] = 23, ["x"] = 320, ["y"] = 336 }),
            Command(5, 0x81, "notFacingObjectJump", new() { ["eventObjectId"] = 23, ["zoneUnits"] = 1, ["to"] = "L0007" }),
            Command(6, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0007" }),
            Command(7, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data, _) = Input(scripts, battleEndScript: 1);
        setup = setup with { State = setup.State with { Script = setup.State.Script with { ActiveObjectIds = [23] } } };
        var battle = BattleSession.Start(setup, data);
        battle.SelectAttack(0, 0);
        Assert.True(battle.Advance());
        Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
        var result = Assert.IsType<BattleResult>(battle.Result);
        Assert.Equal(130u, result.State.Cash);
        Assert.Equal(336, result.State.Script.LeaderX);
        Assert.Equal(328, result.State.Script.LeaderY);
        var obj = Assert.Single(result.State.Script.Objects);
        Assert.Equal(320, obj.X);
        Assert.Equal(336, obj.Y);
        Assert.Equal(6, obj.TriggerMode);
        Assert.Contains(result.State.ScriptEffects, effect => effect.Op == "setPartyPos");
        Assert.Contains(result.State.ScriptEffects, effect => effect.Op == "setObjectPosition");
        Assert.Equal(0, setup.State.Script.LeaderX);
        Assert.Equal(1, setup.State.Script.Objects[0].X);
    }

    [Fact]
    public void Mutable_panels_come_from_setup_and_later_source_edits_cannot_change_the_session()
    {
        var (setup, data, _) = Input();
        var role = setup.State.Roles.Single(r => r.RoleId == 0) with
            { Attack = 13, Defense = 14, Dexterity = 15, MagicPower = 16, FleeRate = 17 };
        setup = setup with { State = setup.State with { Roles = [role, setup.State.Roles.Single(r => r.RoleId == 5)] } };
        var session = BattleSession.Start(setup, data);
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
            var session = BattleSession.Start(input, data);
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
        var session = BattleSession.Start(setup, data);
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

    [Fact]
    public void Setup_only_entry_finishes_battle_and_keeps_full_private_state()
    {
        var (setup, data, fixedMagic) = Input();
        string inputBefore = BattleSetupJson.Serialize(setup);
        var session = BattleSession.Start(setup, data);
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
        Assert.Equal(new PoisonSlot(44, 9), result.State.Poisons[0].Slots[15]);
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
            Assert.True(session.Acknowledge(session.PendingPause!.Sequence));
            var result = Assert.IsType<BattleResult>(session.Result);
            Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
            Assert.Equal(currentLevel == 1 ? 0 : 44, result.State.Poisons[0].Slots[0].PoisonId);
            return result;
        }
        var original = Play(BattleSession.Start(setup, data));
        var offline = Play(BattleSession.FromJson(BattleSetupJson.Serialize(setup), data.ExportJson()));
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
    [InlineData("state.script.objects")]
    [InlineData("state.script.sceneScripts")]
    [InlineData("state.poisonLevels")]
    public void Incomplete_setup_fields_have_located_input_diagnostics(string path)
    {
        var (setup, data, _) = Input();
        var root = JsonNode.Parse(BattleSetupJson.Serialize(setup))!;
        var parent = root;
        string[] parts = path.Split('.');
        foreach (string part in parts.SkipLast(1)) parent = parent[part]!;
        parent[parts[^1]] = null;
        Exception? rejected = Record.Exception(() => BattleSession.FromJson(root.ToJsonString(), data.ExportJson()));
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
        var session = BattleSession.Start(setup, data);
        Assert.False(session.Current.AutoBattle);
        session.SelectAutoBattle();
        Assert.True(session.Current.AutoBattle);
        Assert.True(session.State.Script.AutoBattle == globalAuto,
            "Combat auto controls must preserve the captured script-global auto flag.");
        session.DisableAutoBattle();
        Assert.False(session.Current.AutoBattle);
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
        var session = BattleSession.Start(setup, data);
        Assert.False(session.State.Script.AutoBattle);
        Assert.False(session.Current.AutoBattle);
        session.SelectMagic(0, 40, 0);
        Assert.True(session.Advance());
        var result = Assert.IsType<BattleResult>(session.Result);
        Assert.Equal(ClassicBattlePhase.Won, result.Outcome);
        Assert.True(result.State.Script.AutoBattle);
        Assert.True(result.Events.Last().Combat.AutoBattle);
    }

    private static (BattleSetup Setup, BattleDataRepository Data, BattleMagicRecord FixedMagic) Input(
        TriggerEventCollection? scripts = null, int battleEndScript = 0, int magicScript = 0,
        int friendDeathScript = 0, ClassicBattleEnemy? enemy = null, int poisonEnemyScript = 0,
        int enemyObjectScript = 0, IReadOnlyList<int>? storeZeroItems = null, DialogueLanguagePackage? language = null)
    {
        var active = Role(0) with { Magics = new[] { 40 }.Concat(new int[31]).ToArray() };
        var spectator = Role(5) with { Hp = 76, MagicPower = 321, Avatar = 987 };
        var fixedMagic = new BattleMagicRecord(10, 100);
        var content = new TriggerBattleContent([active, spectator],
            [new ClassicBattlePlayer(0, active.Hp, active.MaxHp, 1000, 1000, 1000) { FriendDeathScript = friendDeathScript },
                new ClassicBattlePlayer(5, spectator.Hp, spectator.MaxHp, 30, 20, 10) { FriendDeathScript = friendDeathScript }],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = Growth(), [5] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>>
                { [18] = [(enemy ?? new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1)) with { BattleEndScript = battleEndScript }] },
            magics: [fixedMagic], allowFullRoster: true);
        var equipment = BattleEquipmentState.CreateEmpty();
        equipment.SetEffectRegisterField(5, 6, 74, 555);
        equipment.SetEffectRegisterField(5, 6, 23, 17);
        equipment.SetEffectRegisterField(5, 6, 4, 0);
        var poison = Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray();
        poison[15] = new(44, 9);
        var state = new BattleStateSnapshot([0], 0, [active, spectator],
            equipment.Capture() with { LastUnequippedItem = 89 }, [new(0, poison)],
            [new(30, 4, 2)], 123, [new(40, 1, 0)], [new(10, 543)],
            new(6, 12, false, 23, 19, [new(23, 1, 2, 0, 0, 0, 1, 0, 1, 4, 5, 7, 8)],
                [new(6, 10, 11)]));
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
