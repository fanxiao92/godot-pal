using Pal.Core.Battle;
using Xunit;

namespace Pal.BattleSolver.Tests;

public sealed class BattleSolverTests
{
    [Fact]
    public void Equipment_plan_preserves_declared_mode_without_activating_unrelated_effect_registers()
    {
        var (setup, data) = SolverBattleFixture.UndeclaredEquipment();
        string original = BattleSetupJson.Serialize(setup);
        Assert.Equal(20, BattleSession.StartHeadless(setup, data).Current.Players[0].Attack);
        var changed = data.ApplyEquipmentPlan(setup, [new(0, 0, 0)]);
        Assert.True(!changed.State.Equipment.Declared,
            "Equipment plans must preserve the declared-effect mode instead of enabling unrelated registers.");
        Assert.Equal(77, Assert.Single(changed.State.Equipment.Registers, r => r.RoleId == 0 && r.RegisterIndex == 6).Fields[17]);
        Assert.Equal(20, BattleSession.StartHeadless(changed, data).Current.Players[0].Attack);
        Assert.Equal(setup.RandomState, changed.RandomState);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void A_nonempty_plan_in_undeclared_mode_is_rejected_by_the_existing_battle_input_domain()
    {
        var (setup, data) = SolverBattleFixture.UndeclaredEquipment();
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 0), EquipmentPlan: [new(0, 3, 100)]), new FixedClock());
        Assert.True(report.Conclusion == "invalid_input",
            "Undeclared equipment mode must not be silently expanded by an equipment plan.");
        Assert.Equal("equipment_plan", report.FailureStage);
        Assert.Equal("unsupported_effective_battle_setup", report.FailureReason);
        Assert.Equal(0, report.Scope.NodesEvaluated);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Nested_poison_scripts_cannot_reset_the_equipment_plans_shared_instruction_allowance()
    {
        var commands = new List<System.Text.Json.Nodes.JsonObject>
        {
            SolverBattleFixture.Command(1, 0x18, "equipItem", new() { ["equipPartWord"] = 14, ["itemId"] = 100 })
        };
        for (int address = 2; address < 2102; address++) commands.Add(SolverBattleFixture.Command(address, 0x90,
            "setObjectScript", new() { ["objectId"] = 99, ["slotIndex"] = 1, ["value"] = 0 }));
        commands.Add(SolverBattleFixture.Command(2102, 0x29, "applyPoisonToPlayer", new() { ["scope"] = 0, ["objectId"] = 44 }));
        commands.Add(SolverBattleFixture.Command(2103, 0, "end", new() { ["mode"] = "keep" }));
        for (int address = 2104; address < 4204; address++) commands.Add(SolverBattleFixture.Command(address, 0x90,
            "setObjectScript", new() { ["objectId"] = 99, ["slotIndex"] = 1, ["value"] = 0 }));
        commands.Add(SolverBattleFixture.Command(4204, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Equipment(SolverBattleFixture.Scripts(commands.ToArray()), poisonScript: 2104);
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data, EquipmentPlan: [new(0, 3, 100)]), new FixedClock());
        Assert.Equal("invalid_input", report.Conclusion);
        Assert.Equal("replay_step_limit", report.FailureReason);
        Assert.Equal(0, report.Scope.NodesEvaluated);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Nested_poison_scripts_share_the_equipment_plans_private_owners_and_entropy()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x18, "equipItem", new() { ["equipPartWord"] = 14, ["itemId"] = 100 }),
            SolverBattleFixture.Command(2, 0x29, "applyPoisonToPlayer", new() { ["scope"] = 0, ["objectId"] = 44 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }),
            SolverBattleFixture.Command(4, 0x90, "setObjectScript", new() { ["objectId"] = 99, ["slotIndex"] = 1, ["value"] = 0 }),
            SolverBattleFixture.Command(5, 1, "end", new() { ["mode"] = "advance" }));
        var (setup, data) = SolverBattleFixture.Equipment(scripts, poisonScript: 4);
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 0), EquipmentPlan: [new(0, 3, 100)]), new FixedClock());
        Assert.True(report.Conclusion == "not_found_within_scope",
            "Nested poison scripts must use the plan's private owners and execution scope.");
        var changed = data.ApplyEquipmentPlan(setup, [new(0, 3, 100)]);
        Assert.Equal(0x75432777u, changed.RandomState);
        Assert.Contains(changed.State.ObjectScripts, s => s.ObjectId == 99 && s.SlotIndex == 1 && s.Entry == 0);
        var poison = Assert.Single(changed.State.Poisons[0].Slots.Where(s => s.PoisonId == 44));
        Assert.Equal(6, poison.ScriptEntry);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Enemy_equip_exchange_reports_disappearing_inventory_stock_as_exhausted()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x18, "equipItem", new() { ["equipPartWord"] = 14, ["itemId"] = 100 }),
            SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Equipment(scripts, readyScript: 1);
        var battle = BattleSession.StartHeadless(setup, data);
        Assert.Equal(1, new Pal.Core.State.InventoryLiveState(battle.State.Inventory!).GetAmount(100));
        battle.SelectAttack(0, 0);
        int remaining = 100;
        while (battle.Result is null && battle.PendingPause?.Kind != "roundBoundary" && --remaining > 0)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.True(remaining > 0);
        Assert.Equal("roundBoundary", battle.PendingPause?.Kind);
        var inventory = new Pal.Core.State.InventoryLiveState(battle.State.Inventory!);
        Assert.Equal(0, inventory.GetAmount(100));
        Assert.Equal(1, inventory.GetAmount(99));
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1, CandidatesPerMember: 1)), new FixedClock());
        var trace = Assert.Single(report.NearMisses);
        Assert.Equal(battle.EventHash, trace.EventHash);
        Assert.True(trace.Diagnosis.ExhaustedResources.Any(r => r.Kind == "item" && r.Id == 100 && r.Round == 1),
            "An observed inventory exchange must report the incoming stock reaching zero.");
    }

    [Fact]
    public void Near_miss_reports_observed_knockout_mana_exhaustion_and_fatal_state_without_claiming_causation()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x1C, "changeMp", new() { ["scope"] = 0, ["amount"] = -20 }),
            SolverBattleFixture.Command(2, 0x2D, "setStatusPlayer", new() { ["status"] = 3, ["rounds"] = 4 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, enemyAttack: 1000, playerAttack: 1, scripts: scripts, magicScript: 1);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.Equal("not_found_within_scope", report.Conclusion);
        var trace = Assert.Single(report.NearMisses.Where(n => n.Rounds.SelectMany(r => r.Commands).Any(c => c.Kind == BattleCommandKind.Magic)));
        Assert.Equal(1, trace.Diagnosis.FirstDeathRound);
        Assert.Equal(938, trace.Diagnosis.SurvivalShortfallHpLowerBound);
        Assert.Equal(1, trace.Diagnosis.ResourceExhaustionRound);
        Assert.Contains(trace.Diagnosis.ExhaustedResources, resource => resource.Kind == "mp" && resource.Id == 0 && resource.Round == 1);
        Assert.Contains(BattleStatus.Silence, Assert.Single(trace.Diagnosis.FatalStates).Statuses);
        Assert.Contains("causation is unproven", trace.Diagnosis.Meaning);
        Assert.InRange(trace.Diagnosis.DamageShortfallHp, 1, 30000);
    }

    [Fact]
    public void What_if_preserves_all_six_roles_raw_words_poison_and_real_random_continuation()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x18, "equipItem", new() { ["equipPartWord"] = 14, ["itemId"] = 100 }),
            SolverBattleFixture.Command(2, 6, "randomJump", new() { ["rate"] = 50, ["to"] = "L0003" }),
            SolverBattleFixture.Command(3, 0x1A, "setPlayerStat", new() { ["field"] = 17, ["value"] = 35, ["roleOperand"] = 0 }),
            SolverBattleFixture.Command(4, 0x90, "setObjectScript", new() { ["objectId"] = 99, ["slotIndex"] = 1, ["value"] = 0 }),
            SolverBattleFixture.Command(5, 1, "end", new() { ["mode"] = "advance" }));
        var (setup, data) = SolverBattleFixture.Equipment(scripts, fullRoster: true);
        int?[] attackAll = [null, 0, 1, 65535, 42, null];
        int?[] cooperative = [65535, null, 0, 1, null, 99];
        var equipment = BattleEquipmentState.FromSnapshot(setup.State.Equipment);
        for (int role = 0; role < 6; role++)
        {
            if (attackAll[role] is int word) equipment.SetEffectRegisterField(role, 6, 4, word);
            if (cooperative[role] is int magic) equipment.SetEffectRegisterField(role, 6, 65, magic);
        }
        var poisonSlots = setup.State.Poisons[0].Slots.ToArray();
        poisonSlots[0] = new(5, 0);
        setup = setup with { UseCurrentEquipment = false, CombatRoleIds = [0], State = setup.State with
            { Equipment = equipment.Capture(), Poisons = [new(0, poisonSlots)], PoisonLevels = [new(5, 99)] } };
        string original = BattleSetupJson.Serialize(setup);
        var changed = data.ApplyEquipmentPlan(setup, [new(0, 3, 100)]);
        Assert.Equal(0x75432777u, changed.RandomState);
        Assert.Equal(6, changed.State.Roles.Count);
        Assert.False(changed.UseCurrentEquipment);
        Assert.Equal(new[] { 0 }, changed.CombatRoleIds);
        var restored = BattleEquipmentState.FromSnapshot(changed.State.Equipment);
        for (int role = 0; role < 6; role++)
        {
            Assert.Equal(attackAll[role], restored.AttackAllWord(role, 6));
            Assert.Equal(cooperative[role], restored.CooperativeMagicWord(role, 6));
        }
        Assert.Equal(5, changed.State.Poisons[0].Slots[0].PoisonId);
        Assert.Contains(changed.State.ObjectScripts, row => row.ObjectId == 99 && row.SlotIndex == 1 && row.Entry == 0);
        Assert.Contains(changed.State.ObjectScripts, row => row.ObjectId == 100 && row.SlotIndex == 1 && row.Entry == 6);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Theory]
    [InlineData("purchase", "not_found_within_scope")]
    [InlineData("missing_stock", "invalid_input")]
    [InlineData("unknown_inventory", "invalid_input")]
    [InlineData("unknown_cash", "invalid_input")]
    [InlineData("unquoted_store", "invalid_input")]
    [InlineData("fake_item", "invalid_input")]
    [InlineData("ineligible", "invalid_input")]
    [InlineData("active_zero_entry", "invalid_input")]
    public void Equipment_transactions_require_real_stock_or_an_explicit_store_quote_and_known_cash(string scenario, string conclusion)
    {
        var (setup, data) = SolverBattleFixture.Equipment();
        setup = setup with { State = setup.State with { Inventory = [] } };
        int item = scenario == "fake_item" ? 101 : scenario == "ineligible" ? 102 : 100;
        int? store = scenario == "missing_stock" ? null : scenario == "unquoted_store" ? 3 : 2;
        if (scenario == "unknown_inventory") setup = setup with { State = setup.State with { Inventory = null } };
        if (scenario == "unknown_cash") setup = setup with { State = setup.State with { Cash = null } };
        if (scenario == "active_zero_entry") setup = setup with { State = setup.State with { ObjectScripts = [new(100, 1, 0)] } };
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 0),
            EquipmentPlan: [new(0, 3, item, store)]), new FixedClock());
        Assert.Equal(conclusion, report.Conclusion);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
        if (scenario == "purchase")
        {
            Assert.Equal(123u, report.OriginalEquipment!.Cash);
            Assert.Equal(90u, report.Equipment!.Cash); // real price40, then actual equip script cash+7
            Assert.Equal(2, Assert.Single(report.EquipmentPlan).StoreId);
            Assert.False(report.Equipment.Candidates[0].ProgressReachabilityVerified);
        }
        else
        {
            Assert.Equal("equipment_plan", report.FailureStage);
            Assert.Equal("invalid_plan", report.FailureReason);
            Assert.Equal(0, report.Scope.NodesEvaluated);
        }
    }

    [Fact]
    public void Same_item_replay_and_unload_preserve_real_inventory_and_hand_cleanup()
    {
        var (setup, data) = SolverBattleFixture.Equipment();
        var first = data.ApplyEquipmentPlan(setup, [new(0, 3, 100)]);
        var status = first.State.Roles[0].Statuses.ToArray();
        status[8] = 1000;
        first = first with { State = first.State with { Roles = [first.State.Roles[0] with { Statuses = status }] } };
        var same = data.ApplyEquipmentPlan(first, [new(0, 3, 100)]);
        Assert.Equal(35, BattleEquipmentState.FromSnapshot(same.State.Equipment).AttackBonus(0));
        Assert.Equal(0, same.State.Roles[0].Statuses[8]);
        Assert.Equal(137u, same.State.Cash);
        var removed = data.ApplyEquipmentPlan(same, [new(0, 3, 0)]);
        Assert.Equal(0, removed.State.Roles[0].Equipment[3]);
        Assert.Equal(0, BattleEquipmentState.FromSnapshot(removed.State.Equipment).AttackBonus(0));
        Assert.Equal(1, new Pal.Core.State.InventoryLiveState(removed.State.Inventory!).GetAmount(100));
        Assert.Equal(1, new Pal.Core.State.InventoryLiveState(removed.State.Inventory!).GetAmount(99));
    }

    [Theory]
    [InlineData(false, "replay_step_limit")]
    [InlineData(true, "interactive_decision_outside_replay_scope")]
    public void Equipment_replay_rejects_unsupported_scope_without_entering_search(bool interactive, string reason)
    {
        var scripts = SolverBattleFixture.Scripts(interactive
            ? SolverBattleFixture.Command(1, 0xA, "confirmNoJump", new() { ["to"] = "L0002" })
            : SolverBattleFixture.Command(1, 3, "goto", new() { ["to"] = "L0001", ["limit"] = 0 }));
        var (setup, data) = SolverBattleFixture.Equipment(scripts);
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data, EquipmentPlan: [new(0, 3, 100)]), new FixedClock());
        Assert.Equal("invalid_input", report.Conclusion);
        Assert.Equal("equipment_plan", report.FailureStage);
        Assert.Equal(reason, report.FailureReason);
        Assert.Equal(0, report.Scope.NodesEvaluated);
        Assert.Empty(report.NearMisses);
        Assert.Contains("4096", report.EquipmentExecutionScope);
        Assert.Contains("16", report.EquipmentExecutionScope);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Batch_keeps_every_independent_report_and_separates_invalid_input_from_bottlenecks()
    {
        var (setup, data) = SolverBattleFixture.Create();
        SolveRequest[] requests = [new(setup, data), new(setup, data, Budget: new(RoundLimit: 0)),
            new(setup with { DataVersion = "C:\\synthetic-private\\input.json" }, data)];
        var batch = new BattleSolver().SolveBatch(requests, () => new FixedClock());
        Assert.True(batch.Summary.Found == 1 && batch.Summary.NotFound == 1 && batch.Summary.InvalidInput == 1,
            "A batch must keep separate found, not-found and invalid-input counts.");
        Assert.Equal(new[] { 1, 2, 3 }, batch.Items.Select(i => i.Index));
        Assert.Equal(new[] { "found", "not_found_within_scope", "invalid_input" }, batch.Items.Select(i => i.Report.Conclusion));
        Assert.Equal(SolveReportJson.Serialize(new BattleSolver().Solve(requests[0], new FixedClock())),
            SolveReportJson.Serialize(batch.Items[0].Report));
        Assert.Equal(2, Assert.Single(batch.Summary.Bottlenecks).Index);
        Assert.Equal("round_limit", batch.Summary.Bottlenecks[0].StopCondition);
        Assert.DoesNotContain("synthetic-private", System.Text.Json.JsonSerializer.Serialize(batch));
        var changed = requests.ToArray();
        changed[0] = changed[0] with { Goal = BattleGoal.Lose, Budget = new(RoundLimit: 1) };
        var second = new BattleSolver().SolveBatch(changed, () => new FixedClock());
        Assert.Equal(SolveReportJson.Serialize(batch.Items[1].Report), SolveReportJson.Serialize(second.Items[1].Report));
    }

    [Fact]
    public void Explicit_equipment_plan_replays_real_scripts_and_solves_an_independent_complete_setup()
    {
        var (setup, data) = SolverBattleFixture.Equipment();
        setup = setup with { CombatRoleIds = [0], State = setup.State with
        {
            Script = setup.State.Script with { EffectiveSceneId = 7, CollectValue = 12 },
            ObjectScripts = [new(100, 1, 1), new(99, 1, 0)],
            ScriptEffects = [new(1, 0, "synthetic-existing-effect", "{}")]
        } };
        string original = BattleSetupJson.Serialize(setup);
        string fixedData = data.ExportJson();
        BattleEquipmentReplacement[] plan = [new(0, 3, 100)];
        var changed = data.ApplyEquipmentPlan(setup, plan);
        Assert.True(changed.State.Roles[0].Equipment[3] == 100,
            "An explicit replacement must execute the real equipment script on an independent setup.");
        Assert.Equal(20, changed.State.Roles[0].Attack);
        var register = BattleEquipmentState.FromSnapshot(changed.State.Equipment);
        Assert.Equal(35, register.AttackBonus(0));
        Assert.Equal(10, register.DefenseBonus(0));
        Assert.Equal(99, register.LastUnequippedItem);
        var inventory = new Pal.Core.State.InventoryLiveState(changed.State.Inventory!);
        Assert.Equal(0, inventory.GetAmount(100));
        Assert.Equal(1, inventory.GetAmount(99));
        Assert.Equal(130u, changed.State.Cash);
        Assert.Equal(setup.RandomState, changed.RandomState);
        Assert.Equal(7, changed.State.Script.EffectiveSceneId);
        Assert.Equal(12, changed.State.Script.CollectValue);
        Assert.Equal(setup.CombatRoleIds, changed.CombatRoleIds);
        Assert.Equal(setup.UseCurrentEquipment, changed.UseCurrentEquipment);
        Assert.Contains(changed.State.ObjectScripts, s => s.ObjectId == 99 && s.SlotIndex == 1 && s.Entry == 0);
        Assert.Contains(changed.State.ScriptEffects, e => e.Op == "synthetic-existing-effect");
        var battle = BattleSession.StartHeadless(changed, data);
        Assert.Equal(55, battle.Current.Players[0].Attack);
        Assert.Equal(10, battle.Current.Players[0].Defense);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 0), EquipmentPlan: plan), new FixedClock());
        Assert.Equal(130u, report.Equipment!.Cash);
        Assert.Equal(123u, report.OriginalEquipment!.Cash);
        using var json = System.Text.Json.JsonDocument.Parse(SolveReportJson.Serialize(report));
        Assert.Equal(100, json.RootElement.GetProperty("equipmentPlan")[0].GetProperty("itemId").GetInt32());
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
        Assert.Equal(fixedData, data.ExportJson());
    }

    [Fact]
    public void Equipment_facts_distinguish_owned_items_real_store_quotes_and_unknown_cash()
    {
        var (setup, data) = SolverBattleFixture.Equipment();
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 0)), new FixedClock());
        using var json = System.Text.Json.JsonDocument.Parse(SolveReportJson.Serialize(report));
        Assert.True(json.RootElement.TryGetProperty("equipment", out var equipment),
            "The report must attach real equipment facts and the setup wallet.");
        Assert.Equal(123u, equipment.GetProperty("cash").GetUInt32());
        var rows = equipment.GetProperty("candidates").EnumerateArray().ToArray();
        Assert.Equal(new[] { 99, 100 }, rows.Select(r => r.GetProperty("objectId").GetInt32()));
        var candidate = rows[1];
        Assert.Equal(40, candidate.GetProperty("price").GetInt32());
        Assert.Equal(1, candidate.GetProperty("bagCount").GetInt32());
        Assert.Equal(2, Assert.Single(candidate.GetProperty("storeIds").EnumerateArray()).GetInt32());
        Assert.False(candidate.GetProperty("progressReachabilityVerified").GetBoolean());
        Assert.Equal(35, candidate.GetProperty("numericSummary")[0].GetProperty("attack").GetInt32());
        var unknown = new BattleSolver().Solve(new(setup with { State = setup.State with { Cash = null } }, data,
            Budget: new(RoundLimit: 0)), new FixedClock());
        using var unknownJson = System.Text.Json.JsonDocument.Parse(SolveReportJson.Serialize(unknown));
        Assert.Equal(System.Text.Json.JsonValueKind.Null, unknownJson.RootElement.GetProperty("equipment").GetProperty("cash").ValueKind);
    }

    [Fact]
    public void Bounded_search_reports_three_distinct_complete_traces_with_observed_diagnoses()
    {
        var (setup, data) = SolverBattleFixture.Create(30000, playerAttack: 1, boss: true);
        setup = setup with { State = setup.State with { Roles = setup.State.Roles.Select(r => r with { Hp = 30000, MaxHp = 30000 }).ToArray() } };
        var request = new SolveRequest(setup, data, Budget: new(RoundLimit: 3));
        var report = new BattleSolver().Solve(request, new FixedClock());
        Assert.Equal("not_found_within_scope", report.Conclusion);
        Assert.True(report.NearMisses.Count == 3,
            "A bounded search must report its three highest-ranked distinct completed traces.");
        Assert.Equal(3, report.NearMisses.Select(n => string.Join(";", n.Rounds.SelectMany(r => r.Commands))).Distinct().Count());
        Assert.Equal(report.NearMisses.Select(n => n.Score).OrderByDescending(s => s), report.NearMisses.Select(n => n.Score));
        Assert.All(report.NearMisses, trace =>
        {
            Assert.InRange(trace.Rounds.Count, 1, 3);
            Assert.NotEmpty(trace.EventHash);
            Assert.InRange(trace.Diagnosis.DamageShortfallHp, 1, 30000);
            Assert.Equal(0, trace.Diagnosis.SurvivalShortfallHpLowerBound);
            Assert.Null(trace.Diagnosis.FirstDeathRound);
            Assert.Null(trace.Diagnosis.ResourceExhaustionRound);
            Assert.Empty(trace.Diagnosis.FatalStates);
            var battle = BattleSession.StartHeadless(setup, data);
            for (int index = 0; index < trace.Rounds.Count; index++)
            {
                foreach (var command in trace.Rounds[index].Commands) battle.Select(command);
                int remaining = 100;
                while (battle.Result is null && battle.PendingPause?.Kind != "roundBoundary" && --remaining > 0)
                {
                    if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
                    else Assert.True(battle.Advance());
                }
                Assert.True(remaining > 0, "Independent near-miss replay must reach a completed-round receipt.");
                if (index + 1 < trace.Rounds.Count) Assert.True(battle.Acknowledge(battle.PendingPause!.Sequence));
            }
            Assert.Equal(trace.EventHash, battle.EventHash);
            Assert.Equal(trace.RandomState, battle.RandomState);
            Assert.Equal(trace.EventCount, battle.Events.Count);
            Assert.InRange(battle.Current.Round, 1, 3);
        });
        var again = new BattleSolver().Solve(request, new FixedClock());
        Assert.Equal(SolveReportJson.Serialize(report), SolveReportJson.Serialize(again));
    }

    [Fact]
    public void Unmet_goal_keeps_the_actual_terminal_trace_and_replay_hash()
    {
        var (setup, data) = SolverBattleFixture.Create();
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.Lose,
            new(RoundLimit: 1, CandidatesPerMember: 1)), new FixedClock());
        Assert.Equal("not_found_within_scope", report.Conclusion);
        using var json = System.Text.Json.JsonDocument.Parse(SolveReportJson.Serialize(report));
        Assert.True(json.RootElement.TryGetProperty("nearMisses", out var traces),
            "An unmet goal must retain the actual completed trace in nearMisses.");
        var trace = Assert.Single(traces.EnumerateArray());
        Assert.Equal(0, trace.GetProperty("diagnosis").GetProperty("enemyRemainingHp").GetInt64());
        Assert.Equal("Won", trace.GetProperty("outcome").GetString());
        Assert.Single(trace.GetProperty("rounds").EnumerateArray());
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectAttack(0, 0);
        while (battle.Result is null)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.Equal(battle.Result.EventHash, trace.GetProperty("eventHash").GetString());
        Assert.Equal(battle.Result.RandomState, trace.GetProperty("randomState").GetUInt32());
    }

    [Theory]
    [InlineData(1, "not_found_within_scope")]
    [InlineData(2, "found")]
    public void Round_limit_does_not_acknowledge_a_checkpoint_into_the_next_turn_start(int roundLimit, string conclusion)
    {
        // The opening hook advances the cursor; only starting round two can win.
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 1, "end", new() { ["mode"] = "advance" }),
            SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, playerAttack: 1,
            scripts: scripts, turnStartScript: 1);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.Win, new(RoundLimit: roundLimit)), new FixedClock());
        Assert.True(report.Conclusion == conclusion,
            "The solver must not acknowledge a completed-round checkpoint past its declared round limit.");
        Assert.Equal(roundLimit, report.Scope.Budget.RoundLimit);
        if (roundLimit == 1)
        {
            Assert.Equal("round_limit", report.Scope.StopCondition);
            Assert.Empty(report.Rounds);
            Assert.Null(report.Replay);
        }
        else
        {
            Assert.True(report.Replay!.Passed);
            Assert.Equal(ClassicBattlePhase.Won, report.Replay.Outcome);
            Assert.Single(report.Rounds);
        }
    }

    [Fact]
    public void Role_hook_writing_three_without_clearing_the_enemy_cannot_win_in_one_round()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, enemyAttack: 1000, playerAttack: 1,
            scripts: scripts, roleHookScript: 1);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.Win, new(RoundLimit: 1)), new FixedClock());
        Assert.Equal("not_found_within_scope", report.Conclusion);
        Assert.Equal(1, report.Scope.Budget.RoundLimit);
        Assert.Null(report.Replay);
    }

    [Theory]
    [InlineData("showMagicCastAnimation")]
    [InlineData("roleHook")]
    [InlineData("battleEnd")]
    public void Solver_acknowledges_real_script_presentations_and_independent_replay_preserves_effects(string presentation)
    {
        var scripts = SolverBattleFixture.Scripts(
            presentation == "showMagicCastAnimation"
                ? SolverBattleFixture.Command(1, 0x92, "showMagicCastAnimation", new() { ["playerOperand"] = 1 })
                : SolverBattleFixture.Command(1, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0002" }),
            presentation == "showMagicCastAnimation"
                ? SolverBattleFixture.Command(2, 0x1E, "changeCash", new() { ["amount"] = 7, ["to"] = "L0003" })
                : presentation == "roleHook"
                    ? SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 3 })
                    : SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }),
            presentation == "roleHook"
                ? SolverBattleFixture.Command(3, 0x21, "inflictDamageToEnemy", new() { ["scope"] = 1, ["damage"] = 30000 })
                : SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(presentation == "roleHook" ? 30000 : presentation == "battleEnd" ? 1 : 100,
            enemyAttack: presentation == "roleHook" ? 1000 : 0, playerAttack: presentation == "battleEnd" ? 1000 : 1,
            scripts: scripts, roleHookScript: presentation == "roleHook" ? 1 : 0,
            magicScript: presentation == "showMagicCastAnimation" ? 1 : 0, battleEndScript: presentation == "battleEnd" ? 1 : 0);
        string original = BattleSetupJson.Serialize(setup);
        if (presentation == "showMagicCastAnimation")
        {
            var casting = BattleSession.StartPresented(setup, data);
            casting.SelectMagic(0, 40, 0);
            Assert.True(casting.Advance());
            Assert.Equal(presentation, casting.PendingPause?.Kind);
        }
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "Solver must execute scripted battle effects and verify the result.");
        var battle = BattleSession.FromJsonPresented(original, data.ExportJson());
        var commands = new Queue<BattleCommand>(report.Rounds.SelectMany(round => round.Commands));
        for (int transitions = 0; transitions < 100 && battle.Result is null; transitions++)
        {
            if (battle.PendingPause is { Kind: "roleHook" } hook)
            {
                Assert.Null(battle.Result);
                Assert.Null(battle.Settlement);
                Assert.True(battle.Current.Enemies[0].Hp > 0);
                Assert.NotEqual(0, battle.Current.Enemies[0].ObjectId);
                Assert.True(battle.Acknowledge(hook.Sequence));
                Assert.False(battle.Acknowledge(hook.Sequence));
                var write = Assert.Single(battle.Events, e => e.Script?.Op == "setBattleResult");
                var hit = Assert.Single(battle.Events, e => e.Script?.Op == "inflictDamageToEnemy");
                Assert.True(write.Sequence < hit.Sequence);
                Assert.Equal(3, battle.Current.ScriptBattleResult);
                Assert.True(hit.Combat.EnemyHp > 0);
                Assert.Equal((0, 0), (battle.Current.Enemies[0].Hp, battle.Current.Enemies[0].ObjectId));
            }
            else if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else if (battle.Current.SelectingPlayerIndex is int selecting)
            {
                var command = commands.Dequeue();
                Assert.Equal(selecting, command.PartyIndex);
                Assert.Contains(battle.QueryCommands(selecting).Options, option => option.Command == command);
                battle.Select(command);
            }
            else Assert.True(battle.Advance());
        }
        Assert.Empty(commands);
        Assert.NotNull(battle.Result);
        Assert.Equal(ClassicBattlePhase.Won, battle.Result.Outcome);
        Assert.Equal(20, battle.Result.BranchAddress);
        Assert.Equal(130u, battle.Result.State.Cash);
        Assert.Contains(battle.Result.Events, e => e.Pause?.Kind == presentation);
        if (presentation == "roleHook") Assert.Equal(3, battle.Result.ScriptResultWord);
        Assert.Equal(battle.Result.EventHash, report.Replay!.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.True(report.Replay.Passed);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void Solver_branches_on_in_battle_choice_and_finds_winning_decision()
    {
        // confirmNoJump: Yes -> Lose (setBattleResult 1), No -> Win (setBattleResult 3).
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x0A, "confirmNoJump", new() { ["to"] = "L0004" }),
            SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 1 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }),
            SolverBattleFixture.Command(4, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, playerAttack: 1, scripts: scripts, readyScript: 1);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.Equal("found", report.Conclusion);
        Assert.Equal(ClassicBattlePhase.Won, report.Replay!.Outcome);
        Assert.True(report.Replay.Passed);
        var round = Assert.Single(report.Rounds);
        Assert.Equal(new[] { false }, round.Choices);
    }

    [Fact]
    public void Win_or_escape_accepts_a_scripted_win_reached_during_the_escape_phase()
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x64, "enemyHpAboveJump", new() { ["percent"] = 99, ["to"] = "L0004" }),
            SolverBattleFixture.Command(2, 0x89, "setBattleResult", new() { ["result"] = 1 }),
            SolverBattleFixture.Command(3, 0, "end", new() { ["mode"] = "keep" }),
            SolverBattleFixture.Command(4, 0x89, "setBattleResult", new() { ["result"] = 3 }),
            SolverBattleFixture.Command(5, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, boss: true, scripts: scripts, readyScript: 1);
        BattleResult Play(BattleCommand command)
        {
            var battle = BattleSession.StartHeadless(setup, data);
            Assert.Contains(battle.QueryCommands(0).Options, option => option.Command == command);
            battle.Select(command);
            while (battle.Result is null)
            {
                if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
                else Assert.True(battle.Advance());
            }
            return battle.Result;
        }
        Assert.Equal(ClassicBattlePhase.Lost, Play(new(BattleCommandKind.Attack, 0, 0)).Outcome);
        var escapedPhaseWin = Play(new(BattleCommandKind.Flee, 0));
        Assert.Equal(ClassicBattlePhase.Won, escapedPhaseWin.Outcome);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.WinOrEscape,
            new(RoundLimit: 1, CandidatesPerMember: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "A real scripted win in the escape phase must satisfy WinOrEscape.");
        Assert.Equal(ClassicBattlePhase.Won, report.Replay!.Outcome);
        Assert.True(report.Replay.Passed);
        Assert.Equal(20, report.Replay.BranchAddress);
        Assert.Equal(escapedPhaseWin.EventHash, report.Replay.EventHash);
        Assert.Equal(escapedPhaseWin.RandomState, report.Replay.RandomState);
        Assert.Equal(BattleCommandKind.Flee, Assert.Single(Assert.Single(report.Rounds).Commands).Kind);
        Assert.Equal(new[] { "Win", "escape" }, report.Scope.Phases.Select(phase => phase.Phase));
        Assert.Equal("frontier_exhausted", report.Scope.Phases[0].StopCondition);
        Assert.Equal("goal_found", report.Scope.Phases[1].StopCondition);
        Assert.True(report.Scope.Phases[1].NodesEvaluated > report.Scope.Phases[0].NodesEvaluated);
        Assert.Equal(report.Scope.NodesEvaluated, report.Scope.Phases[1].NodesEvaluated);
    }

    [Theory]
    [InlineData(22, 22)]
    [InlineData(null, 20)]
    public void Continue_game_accepts_script_forced_escape_and_replays_its_continuation(int? fleeAddress, int branch)
    {
        var scripts = SolverBattleFixture.Scripts(
            SolverBattleFixture.Command(1, 0x89, "setBattleResult", new() { ["result"] = 65535 }),
            SolverBattleFixture.Command(2, 0, "end", new() { ["mode"] = "keep" }));
        var (setup, data) = SolverBattleFixture.Create(30000, scripts: scripts, readyScript: 1);
        setup = setup with { Configuration = setup.Configuration with { FleeAddress = fleeAddress } };
        string original = BattleSetupJson.Serialize(setup);
        var battle = BattleSession.StartHeadless(setup, data);
        battle.SelectAttack(0, 0);
        while (battle.Result is null)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.Equal(ClassicBattlePhase.Escaped, battle.Result.Outcome);
        Assert.Equal(65535, battle.Result.ScriptResultWord);
        Assert.Equal(branch, battle.Result.BranchAddress);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.ContinueGame, new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Conclusion == "found", "A script-forced escape must satisfy ContinueGame and preserve its continuation branch.");
        Assert.Equal(BattleGoal.ContinueGame, report.Goal);
        Assert.Equal("single_legal_playthrough", report.Scope.Strategy);
        Assert.All(report.Rounds.SelectMany(r => r.Commands), command => Assert.Equal(BattleCommandKind.Attack, command.Kind));
        Assert.True(report.Replay!.Passed);
        Assert.Equal(ClassicBattlePhase.Escaped, report.Replay.Outcome);
        Assert.Equal(branch, report.Replay.BranchAddress);
        Assert.Equal(battle.Result.EventHash, report.Replay.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
    }

    [Fact]
    public void One_hit_win_is_replayed_from_setup_with_catalog_commands_and_matching_event_hash()
    {
        var (setup, data) = SolverBattleFixture.Create();
        string original = BattleSetupJson.Serialize(setup);
        var report = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.True(report.Conclusion == "found", "A one-hit legal attack must produce a replay-verified win.");
        Assert.Equal(BattleGoal.Win, report.Goal);
        Assert.Equal("goal_found", report.Scope.StopCondition);
        var round = Assert.Single(report.Rounds);
        Assert.Equal(1, round.Round);
        var command = Assert.Single(round.Commands);
        Assert.Equal(new BattleCommand(BattleCommandKind.Attack, 0, 0), command);
        var battle = BattleSession.StartHeadless(setup, data);
        Assert.Contains(battle.QueryCommands(command.PartyIndex).Options, option => option.Command == command);
        battle.Select(command);
        while (battle.Result is null)
        {
            if (battle.PendingPause is { } pause) Assert.True(battle.Acknowledge(pause.Sequence));
            else Assert.True(battle.Advance());
        }
        Assert.Equal(ClassicBattlePhase.Won, battle.Result.Outcome);
        Assert.True(report.Replay!.Passed);
        Assert.Equal(battle.Result.EventHash, report.Replay.EventHash);
        Assert.Equal(battle.Result.RandomState, report.Replay.RandomState);
        Assert.Equal(original, BattleSetupJson.Serialize(setup));
        var again = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.Equal(report.Replay, again.Replay);
    }

    [Theory]
    [InlineData(BattleGoal.Lose, BattleSource.Story, true, 30000, 1000, ClassicBattlePhase.Lost)]
    [InlineData(BattleGoal.ContinueGame, BattleSource.Story, true, 30000, 1000, ClassicBattlePhase.Lost)]
    [InlineData(BattleGoal.WinOrEscape, BattleSource.Encounter, false, 30000, 0, ClassicBattlePhase.Escaped)]
    [InlineData(BattleGoal.WinOrEscape, BattleSource.Encounter, false, 1, 0, ClassicBattlePhase.Won)]
    public void Requested_goals_use_the_real_outcome_and_continuation_branch(BattleGoal goal,
        BattleSource source, bool lossBranch, int enemyHp, int enemyAttack, ClassicBattlePhase outcome)
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp, enemyAttack, playerAttack: 1000);
        setup = setup with { Configuration = setup.Configuration with { Source = source, LossAddress = lossBranch ? 21 : null } };
        var report = new BattleSolver().Solve(new(setup, data, goal, new(RoundLimit: 1)), new FixedClock());
        Assert.True(report.Goal == goal && report.Conclusion == "found", "Requested goal must be met by a verified real terminal outcome.");
        Assert.Equal(outcome, report.Replay!.Outcome);
        Assert.Equal(outcome == ClassicBattlePhase.Lost ? 21 : outcome == ClassicBattlePhase.Escaped ? 22 : 20, report.Replay.BranchAddress);
        Assert.True(report.Replay.Passed);
        if (goal == BattleGoal.WinOrEscape && outcome == ClassicBattlePhase.Won)
            Assert.DoesNotContain(report.Rounds.SelectMany(round => round.Commands), command => command.Kind == BattleCommandKind.Flee);
        if (goal == BattleGoal.ContinueGame)
            Assert.All(report.Rounds.SelectMany(round => round.Commands), command => Assert.Equal(BattleCommandKind.Attack, command.Kind));
    }

    [Theory]
    [InlineData(BattleSource.Story, false, BattleGoal.Win)]
    [InlineData(BattleSource.Story, true, BattleGoal.ContinueGame)]
    [InlineData(BattleSource.Encounter, false, BattleGoal.WinOrEscape)]
    public void Defaults_follow_source_and_loss_branch_and_request_can_override(BattleSource source, bool lossBranch, BattleGoal expected)
    {
        var (setup, data) = SolverBattleFixture.Create();
        setup = setup with { Configuration = new(18, false, 0, 20, lossBranch ? 21 : null, 22, source) };
        var report = new BattleSolver().Solve(new(setup, data), new FixedClock());
        Assert.True(report.Goal == expected, "Default goal must follow the declared source and loss branch.");
        Assert.Equal("found", report.Conclusion);
        var forced = new BattleSolver().Solve(new(setup, data, BattleGoal.Lose, new(RoundLimit: 1)), new FixedClock());
        Assert.Equal(BattleGoal.Lose, forced.Goal);
        Assert.Equal("not_found_within_scope", forced.Conclusion);
        Assert.Null(forced.Replay);
        var storedLose = BattleSetupJson.Deserialize(BattleSetupJson.Serialize(setup with
            { Configuration = setup.Configuration with { Goal = BattleGoal.Lose } }));
        var saved = new BattleSolver().Solve(new(storedLose, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.Equal(BattleGoal.Lose, saved.Goal);
        Assert.Equal("not_found_within_scope", saved.Conclusion);
        Assert.Equal("found", new BattleSolver().Solve(new(storedLose, data, BattleGoal.Win), new FixedClock()).Conclusion);
    }

    [Theory]
    [InlineData(0, 1, 30, "node_limit", 1)]
    [InlineData(0, 100, 0, "round_limit", 0)]
    [InlineData(10, 100, 30, "time_limit", 0)]
    [InlineData(11, 100, 30, "time_limit", 0)]
    public void First_reached_budget_is_reported_with_the_declared_search_scope(long elapsed, int nodes,
        int rounds, string stop, int evaluated)
    {
        var (setup, data) = SolverBattleFixture.Create(30000);
        var budget = new SearchBudget(BeamWidth: 3, NodeLimit: nodes, TimeLimitMilliseconds: 10, RoundLimit: rounds);
        var report = new BattleSolver().Solve(new(setup, data, Budget: budget), new ConstantClock(elapsed));
        Assert.True(report.Scope.StopCondition == stop, "The first reached search budget must determine the stop condition.");
        Assert.Equal("not_found_within_scope", report.Conclusion);
        Assert.Equal(budget, report.Scope.Budget);
        Assert.Equal(evaluated, report.Scope.NodesEvaluated);
        Assert.Equal(elapsed, report.Scope.ElapsedMilliseconds);
        Assert.Contains("beam_width", report.Scope.PruningRules);
        Assert.Null(report.Replay);
        Assert.Empty(report.Rounds);
    }

    [Fact]
    public void Deadline_is_checked_during_rule_advancement_and_cap_is_explicit_and_real()
    {
        var (setup, data) = SolverBattleFixture.Create();
        var cap = new SearchBudget(CandidatesPerMember: 1, TimeLimitMilliseconds: 10);
        var found = new BattleSolver().Solve(new(setup, data, Budget: cap), new ConstantClock(9));
        Assert.True(found.Scope.PruningRules.Contains("candidates_per_member"), "Enabled member candidate pruning must be declared.");
        Assert.Equal("found", found.Conclusion);
        Assert.Equal(2, found.Scope.NodesEvaluated);
        var stopped = new BattleSolver().Solve(new(setup, data, Budget: cap), new DeadlineClock());
        Assert.Equal("time_limit", stopped.Scope.StopCondition);
        Assert.Equal("not_found_within_scope", stopped.Conclusion);
        Assert.Null(stopped.Replay);
        var noEscapeBudget = new BattleSolver().Solve(new(setup, data, BattleGoal.WinOrEscape,
            new(NodeLimit: 1)), new FixedClock());
        Assert.Equal("node_limit", noEscapeBudget.Scope.StopCondition);
        Assert.Single(noEscapeBudget.Scope.Phases);
        Assert.Equal("not_found_within_scope", noEscapeBudget.Conclusion);
    }

    [Theory]
    [InlineData("version")]
    [InlineData("budget")]
    [InlineData("goal")]
    public void Invalid_input_is_a_safe_report_including_untrusted_version_text(string invalid)
    {
        var (setup, data) = SolverBattleFixture.Create();
        const string privatePath = "C:\\秘密目录\\战斗 input.json";
        if (invalid == "version") setup = setup with { DataVersion = privatePath };
        SolveReport? report = null;
        var error = Record.Exception(() => report = new BattleSolver().Solve(new(setup, data,
            invalid == "goal" ? (BattleGoal)99 : null, invalid == "budget" ? new(BeamWidth: 0) : null), new FixedClock()));
        Assert.True(error is null && report?.Conclusion == "invalid_input", "Invalid public input must return a sanitized invalid_input report.");
        Assert.NotNull(report!.Diagnostic);
        Assert.Null(report.Replay);
        Assert.Empty(report.Rounds);
        Assert.DoesNotContain(privatePath, System.Text.Json.JsonSerializer.Serialize(report));
    }

    [Fact]
    public void WinOrEscape_reserves_budget_for_escape_when_win_phase_hits_node_limit()
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp: 30000, enemyAttack: 1, playerAttack: 1);
        setup = setup with
        {
            Configuration = setup.Configuration with { Source = BattleSource.Encounter, Goal = BattleGoal.WinOrEscape }
        };
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.WinOrEscape,
            new(BeamWidth: 4, NodeLimit: 8, TimeLimitMilliseconds: 5000, RoundLimit: 5)), new FixedClock());
        Assert.Equal("found", report.Conclusion);
        Assert.Equal(ClassicBattlePhase.Escaped, report.Replay!.Outcome);
        Assert.Equal(2, report.Scope.Phases.Count);
        Assert.Equal("Win", report.Scope.Phases[0].Phase);
        Assert.Equal("node_limit", report.Scope.Phases[0].StopCondition);
        Assert.Equal("escape", report.Scope.Phases[1].Phase);
        Assert.Equal("goal_found", report.Scope.Phases[1].StopCondition);
        Assert.True(report.Scope.NodesEvaluated <= 8);
    }

    [Fact]
    public void Pruning_rules_declare_equivalent_target_dedup_and_dominated_consumable_pruning()
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp: 30000, enemyAttack: 1, playerAttack: 1);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1)), new FixedClock());
        Assert.Contains("equivalent_target_dedup", report.Scope.PruningRules);
        Assert.Contains("dominated_consumable_pruning", report.Scope.PruningRules);
    }

    [Fact]
    public void Survival_shortfall_measures_observed_lethal_overkill_plus_one()
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp: 30000, enemyAttack: 1000, playerAttack: 1);
        var report = new BattleSolver().Solve(new(setup, data, Budget: new(RoundLimit: 1, CandidatesPerMember: 1)), new FixedClock());
        Assert.Equal("not_found_within_scope", report.Conclusion);
        var trace = Assert.Single(report.NearMisses);
        Assert.True(trace.Diagnosis.SurvivalShortfallHpLowerBound > 1,
            $"Expected lethal overkill shortfall > 1 HP, got {trace.Diagnosis.SurvivalShortfallHpLowerBound}.");
    }

    [Fact]
    public void Negative_signed_16bit_base_damage_magic_is_not_classified_as_damaging()
    {
        // In DATA.MKF, BaseDamage is an unsigned 16-bit WORD where values >= 32768 (e.g. 64537 == (short)-999)
        // represent negative/non-damaging effects rather than high-damage offensive spells.
        var (setup, _) = SolverBattleFixture.Create();
        var content = new TriggerBattleContent(
            [setup.State.Roles[0]],
            [new ClassicBattlePlayer(0, 100, 100, 20, 10, 20)],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, 100, 10, 10, 10, 1)] },
            magics:
            [
                new BattleMagicRecord(1, 64537), // unchecked((short)64537) == -999
                new BattleMagicRecord(2, 120)    // +120
            ]);
        const int usableToEnemyInBattle = (1 << 1) | (1 << 3);
        var objects = new Pal.Core.State.RuntimeObjectUnionTable([
            new Pal.Core.State.ObjectUnionRecord(0, Pal.Core.State.ObjectUnionKind.Undetermined),
            new Pal.Core.State.ObjectUnionRecord(1, Pal.Core.State.ObjectUnionKind.Magic,
                Magic: new(1, 0, 0, 0, usableToEnemyInBattle)),
            new Pal.Core.State.ObjectUnionRecord(2, Pal.Core.State.ObjectUnionKind.Magic,
                Magic: new(2, 0, 0, 0, usableToEnemyInBattle))
        ]);
        var repo = new BattleDataRepository(content, objects: objects);
        var summaries = repo.GetMagicSummaries();
        Assert.Equal(0, summaries[1].BaseDamage);
        Assert.Equal(120, summaries[2].BaseDamage);
    }

    [Fact]
    public void Restart_without_event_states_matches_full_start_outcome_and_final_hp()
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp: 60, enemyAttack: 10, playerAttack: 35);
        var full = BattleSession.StartHeadless(setup, data);
        var fast = BattleSession.StartHeadless(setup, data).Restart(captureEventStates: false);

        static void PlayToEnd(BattleSession session)
        {
            int guard = 200;
            while (session.Result is null && --guard > 0)
            {
                if (session.PendingPause is { } pause)
                {
                    Assert.True(session.Acknowledge(pause.Sequence));
                    continue;
                }
                if (session.Current.Phase == ClassicBattlePhase.Selecting)
                {
                    for (int i = 0; i < session.Current.Players.Count; i++)
                        if (session.Current.Players[i].Hp > 0)
                            session.SelectAttack(i, 0);
                    continue;
                }
                Assert.True(session.Advance());
            }
            Assert.True(guard > 0);
        }

        PlayToEnd(full);
        PlayToEnd(fast);

        Assert.Equal(full.Result!.Outcome, fast.Result!.Outcome);
        Assert.Equal(full.RandomState, fast.RandomState);
        Assert.Equal(full.Current.Players.Select(p => (p.Hp, p.Mp)), fast.Current.Players.Select(p => (p.Hp, p.Mp)));
        Assert.Equal(full.Current.Enemies.Select(e => e.Hp), fast.Current.Enemies.Select(e => e.Hp));
    }

    [Fact]
    public void Lose_goal_finds_loss_using_only_attack_or_defend_commands()
    {
        var (setup, data) = SolverBattleFixture.Create(enemyHp: 5000, enemyAttack: 500, playerAttack: 1);
        var report = new BattleSolver().Solve(new(setup, data, BattleGoal.Lose, new(BeamWidth: 4, NodeLimit: 500, TimeLimitMilliseconds: 5000, RoundLimit: 10, CandidatesPerMember: 4)), new FixedClock());
        Assert.Equal("found", report.Conclusion);
        Assert.NotEmpty(report.Rounds);
        Assert.All(report.Rounds.SelectMany(r => r.Commands), c =>
            Assert.True(c.Kind is BattleCommandKind.Attack or BattleCommandKind.Defend,
                $"Expected Attack/Defend under BattleGoal.Lose, got {c.Kind}."));
    }

    [Fact]
    public void BattleDataRepository_classifies_revive_hiding_and_required_reagent_items_from_scripts()
    {
        var (setup, _) = SolverBattleFixture.Create();
        var content = new TriggerBattleContent(
            [setup.State.Roles[0]],
            [new ClassicBattlePlayer(0, 100, 100, 20, 10, 20)],
            new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = [new(7, 0, 100, 10, 10, 10, 1)] },
            magics: [new BattleMagicRecord(1, 3)]);
        const int usableConsuming = (1 << 0) | (1 << 3) | (1 << 5);
        const int usableMagic = (1 << 1) | (1 << 3);
        var objects = new Pal.Core.State.RuntimeObjectUnionTable([
            new Pal.Core.State.ObjectUnionRecord(0, Pal.Core.State.ObjectUnionKind.Undetermined),
            new Pal.Core.State.ObjectUnionRecord(1, Pal.Core.State.ObjectUnionKind.Item,
                Item: new(0, 0, 1, 0, 0, 0, usableConsuming)), // revive
            new Pal.Core.State.ObjectUnionRecord(2, Pal.Core.State.ObjectUnionKind.Item,
                Item: new(0, 0, 3, 0, 0, 0, usableConsuming)), // hiding
            new Pal.Core.State.ObjectUnionRecord(3, Pal.Core.State.ObjectUnionKind.Item,
                Item: new(0, 0, 0, 0, 0, 0, usableConsuming)), // reagent (wine)
            new Pal.Core.State.ObjectUnionRecord(4, Pal.Core.State.ObjectUnionKind.Magic,
                Magic: new(1, 0, 5, 0, usableMagic))           // magic consuming item 3
        ]);
        const string indexJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "files": ["shared"],
              "source": { "archive": "SSS.MKF", "chunk": 4, "byteLength": 56, "instructionCount": 7, "byteOrder": "little", "sha256": "0000000000000000000000000000000000000000000000000000000000000000" }
            }
            """;
        const string sharedJson = """
            {
              "formatVersion": 1,
              "profile": "faithful",
              "fileId": "shared",
              "entries": [],
              "commands": [
                { "label": "L0000", "next": "L0001", "op": "end", "mode": "keep", "source": { "index": 0, "opcode": 0, "operands": [0, 0, 0] } },
                { "label": "L0001", "next": "L0002", "op": "revivePlayer", "scope": 0, "healthTenths": 10, "source": { "index": 1, "opcode": 34, "operands": [0, 10, 0] } },
                { "label": "L0002", "next": "L0003", "op": "end", "mode": "keep", "source": { "index": 2, "opcode": 0, "operands": [0, 0, 0] } },
                { "label": "L0003", "next": "L0004", "op": "setBattleHidingTime", "units": 3, "source": { "index": 3, "opcode": 92, "operands": [3, 0, 0] } },
                { "label": "L0004", "next": "L0005", "op": "end", "mode": "keep", "source": { "index": 4, "opcode": 0, "operands": [0, 0, 0] } },
                { "label": "L0005", "next": "L0006", "op": "removeItem", "itemId": 3, "count": 1, "shortageTarget": null, "source": { "index": 5, "opcode": 32, "operands": [3, 1, 0] } },
                { "label": "L0006", "next": null, "op": "end", "mode": "keep", "source": { "index": 6, "opcode": 0, "operands": [0, 0, 0] } }
              ]
            }
            """;
        var scripts = Pal.Core.Events.TriggerEventCollection.Parse(indexJson, new Dictionary<string, string> { ["shared"] = sharedJson });
        var repo = new BattleDataRepository(content, objects: objects, scripts: scripts);

        Assert.Contains(1, repo.GetReviveConsumables());
        Assert.DoesNotContain(2, repo.GetReviveConsumables());
        Assert.Contains(2, repo.GetHidingConsumables());
        Assert.DoesNotContain(1, repo.GetHidingConsumables());
        Assert.Equal(3, repo.GetMagicRequiredBattleItems()[4]);
    }

    private sealed class DeadlineClock : ISolverClock
    {
        private int reads;
        public long ElapsedMilliseconds => ++reads < 3 ? 0 : 10;
    }
    private sealed class ConstantClock(long elapsed) : ISolverClock { public long ElapsedMilliseconds => elapsed; }
    private sealed class FixedClock : ISolverClock { public long ElapsedMilliseconds => 0; }
}
