using System.Text.Json.Nodes;
using Xunit;
using Pal.Core.State;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;

namespace Pal.Core.Tests;

public sealed class TriggerScriptBattleBindingTests
{
    [Fact]
    public void Explicit_current_equipment_flows_into_next_trigger_battles_without_author_reseeding()
    {
        // global.c PAL_UpdateEquipments / battle.c:1754 consume current gear, not an old author seed.
        foreach (bool withWorld in new[] { false, true })
        foreach (bool declaredPanels in new[] { false, true })
        {
            var content = EquippedContent(declaredPanels);
            var equipment = BattleEquipmentState.Initialize(content);
            var owner = new RoleLiveState([content.InitialRole, Role() with { RoleId = 5, Equipment = [0, 0, 0, 171, 0, 0] }]);
            var historical = owner.Roles[1];
            var spectator = owner.Roles[5];
            var stock = new InventoryLiveState([new(171, 2, 9)]);
            var poisons = new PartyPoisonState([1], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()],
                new Dictionary<int, int>());
            Assert.True(equipment.TryRemoveItem(171, 3, false, stock, owner, poisons));
            Assert.Equal(new[] { 170, 0, 0, 0, 0, 0 }, owner.Roles[1].Equipment);
            var fixture = Fixture();
            fixture.Commands[2] = End(2);
            using var random = OriginalBattleRandom.FromState(0x12345678);
            var world = withWorld ? SharedWorld(owner, [1]) : null;
            var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, random, owner, world, inventoryLiveState: stock, equipmentState: equipment);
            var current = owner.Roles[1];
            var projection = script.BattleRoles!;
            Assert.Equal(new[] { 18 }, script.GetCurrentEntryRequirements("shared", "npc", 60).BattleTeamIds); // Designated RED.
            Assert.Same(equipment, script.EquipmentState);
            Assert.Same(stock, script.InventoryLiveState);
            Assert.Same(current, projection[1]);
            Assert.Same(current, owner.Roles[1]);
            Assert.Equal(Guid.Empty, script.CallId);
            Assert.Equal(0x12345678u, random.CurrentState);
            Assert.Equal(new InventorySlot(171, 0, 9), stock.Slots[0]);
            Assert.Equal(10, equipment.AttackBonus(1));
            Assert.Equal(0, equipment.StatusOverlay(1)[8]);
            // Static/legacy checks still describe frozen content, and cannot silently bind current gear.
            Assert.Single(TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, "shared", "npc").BattleTeamIds);
            var legacy = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, OriginalBattleRandom.FromState(0x12345678), owner);
            Assert.Null(legacy.EquipmentState);
            Assert.Throws<InvalidDataException>(() => legacy.Start("shared", "npc", 60));
            script.Start("shared", "npc", 60);
            var first = script.PendingBattle!;
            var firstCall = script.CallId;
            Assert.Equal((declaredPanels ? 50 : 80, 24, 120),
                (first.Session.Current.Players[0].Attack, first.Session.Current.Players[0].Defense,
                    first.Session.Current.Players[0].Dexterity));
            Assert.Equal(new[] { 170, 0, 0, 0, 0, 0 }, first.Session.Role().Equipment);
            Assert.Equal(new int[9], first.Session.Role().Statuses);
            Assert.Equal(0x12345678u, random.CurrentState);
            Assert.Same(current, owner.Roles[1]);
            Win(first);
            Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), first.Session.Result));
            Assert.Same(current, owner.Roles[1]);
            Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
            Assert.False(script.AcknowledgeBattle(first.Id, first.Session.Result));
            Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
            Assert.Equal((40, 20, 100), (owner.Roles[1].Attack, owner.Roles[1].Defense, owner.Roles[1].Dexterity));
            // Only after completion/ACK: remove the remaining head, then consume current values again.
            equipment.RemoveEquippedItem(1, 0, owner, poisons);
            var afterRemoval = owner.Roles[1];
            uint draws = random.CurrentState;
            script.GetCurrentEntryRequirements("shared", "npc", 60);
            Assert.Equal(draws, random.CurrentState);
            Assert.Same(afterRemoval, projection[1]);
            script.Start("shared", "npc", 60);
            Assert.NotEqual(firstCall, script.CallId);
            var second = script.PendingBattle!;
            Assert.Equal((declaredPanels ? 40 : 70, 20, 100),
                (second.Session.Current.Players[0].Attack, second.Session.Current.Players[0].Defense,
                    second.Session.Current.Players[0].Dexterity));
            Assert.Equal(new int[6], second.Session.Role().Equipment);
            Assert.Equal(new int[9], second.Session.Role().Statuses);
            Assert.False(script.AcknowledgeBattle(second.Id, first.Session.Result));
            Win(second);
            Assert.True(script.AcknowledgeBattle(second.Id, second.Session.Result));
            Assert.False(script.AcknowledgeBattle(second.Id, second.Session.Result));
            Assert.Equal(0, equipment.AttackBonus(1));
            Assert.Same(spectator, owner.Roles[5]);
            Assert.Equal(171, equipment.Equipment(5)[3]);
            Assert.Equal(171, historical.Equipment[3]);
            Assert.Equal(171, content.RoleEquipment[1][3]);
            Assert.Equal(170, content.InitialRole.Equipment[0]);
            Assert.Equal(0, stock.GetAmount(171));
            Assert.All(poisons.Slots(1), slot => Assert.Equal(new PoisonSlot(0, 0), slot));
            if (world is not null) Assert.Equal(owner.Roles[1].Hp, world.PartyVitals[1].Hp);
            var next = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, random, owner, world, equipmentState: equipment);
            next.Start("shared", "npc", 60);
            Assert.Equal(declaredPanels ? 40 : 70, next.PendingBattle!.Session.Current.Players[0].Attack);
            Assert.Equal(new int[6], next.PendingBattle.Session.Role().Equipment);
        }

        // #143 (T15): a non-zero equipment rgwAttackAll register is the reference all-target
        // capability (PAL_PlayerCanAttackAll); the selected battle now starts through it, and
        // removing the gear drops the capability under the same current-capability rule.
        {
            var content = EquippedContent(true, "attackAll");
            var equipment = BattleEquipmentState.Initialize(content);
            Assert.Equal(2, equipment.AttackAllWord(1, 0));
            var owner = new RoleLiveState([content.InitialRole]);
            using var random = OriginalBattleRandom.FromState(0x12345678);
            var fixture = Fixture();
            fixture.Commands[2] = End(2);
            var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, random, owner, equipmentState: equipment);
            script.GetCurrentEntryRequirements("shared", "npc", 60);
            script.Start("shared", "npc", 60);
            Assert.True(script.PendingBattle!.Session.Current.Players[0].CanAttackAll);
            var poisons = new PartyPoisonState([1], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());
            equipment.RemoveEquippedItem(1, 0, owner, poisons);
            var next = TriggerScriptSession.ForSharedRoles(Fixture().Load(), TriggerScriptSessionTests.Language(),
                content, random, owner, equipmentState: equipment);
            next.Start("shared", "npc", 60);
            Assert.False(next.PendingBattle!.Session.Current.Players[0].CanAttackAll);
        }

        // Cooperative magic equipment word is now supported (M9-8 #313).
        {
            var coopContent = EquippedContent(true, "cooperativeMagic");
            var coopEquip = BattleEquipmentState.Initialize(coopContent);
            var coopOwner = new RoleLiveState([coopContent.InitialRole]);
            var coopFixture = Fixture();
            coopFixture.Commands[2] = End(2);
            var coopScript = TriggerScriptSession.ForSharedRoles(coopFixture.Load(), TriggerScriptSessionTests.Language(),
                coopContent, OriginalBattleRandom.FromState(0x12345678), coopOwner, equipmentState: coopEquip);
            coopScript.GetCurrentEntryRequirements("shared", "npc", 60);
            coopScript.Start("shared", "npc", 60);
            Assert.Equal(7, coopScript.PendingBattle!.Session.Current.Players[0].CooperativeMagic);
        }

        // Selected current capability, not unselected/frozen equipment, governs acceptance.
        foreach (string unsupported in new[] { "sprite" })
        {
            var content = EquippedContent(true, unsupported);
            var equipment = BattleEquipmentState.Initialize(content);
            var owner = new RoleLiveState([content.InitialRole]);
            using var random = OriginalBattleRandom.FromState(0x12345678);
            var fixture = Fixture();
            fixture.Commands[2] = End(2);
            var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
                content, random, owner, equipmentState: equipment);
            var before = owner.Roles[1];
            Assert.Throws<InvalidDataException>(() => script.GetCurrentEntryRequirements("shared", "npc", 60));
            Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 60));
            Assert.Same(before, owner.Roles[1]);
            Assert.Equal(0x12345678u, random.CurrentState);
            Assert.Equal(Guid.Empty, script.CallId);
            Assert.Null(script.PendingBattle);
            var poisons = new PartyPoisonState([1], [Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray()], new Dictionary<int, int>());
            equipment.RemoveEquippedItem(1, 0, owner, poisons);
            script.GetCurrentEntryRequirements("shared", "npc", 60); // Removed unsupported author gear must not resurrect.
            script.Start("shared", "npc", 60);
            Assert.Equal(60, script.PendingBattle!.Session.Current.Players[0].Attack); // Only hand +20 remains.
            Assert.Equal(60000, script.PendingBattle.Session.Role().Statuses[8]);
        }

        var normal = EquippedContent(true);
        foreach (var owner in new[] { new RoleLiveState([]), new RoleLiveState([normal.InitialRole with { Equipment = new int[6] }]) })
        {
            using var random = OriginalBattleRandom.FromState(0x12345678);
            var equipment = BattleEquipmentState.Initialize(normal);
            var script = TriggerScriptSession.ForSharedRoles(Fixture().Load(), TriggerScriptSessionTests.Language(), normal,
                random, owner, equipmentState: equipment);
            Assert.Throws<InvalidDataException>(() => script.GetCurrentEntryRequirements("shared", "npc", 60));
            Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 60));
            Assert.Equal(0x12345678u, random.CurrentState);
            Assert.Equal(Guid.Empty, script.CallId);
            Assert.Equal(30, equipment.AttackBonus(1));
        }
        var zeroContent = Content();
        var zero = BattleEquipmentState.Initialize(zeroContent);
        var zeroScript = TriggerScriptSession.ForSharedRoles(Fixture().Load(), TriggerScriptSessionTests.Language(), zeroContent,
            OriginalBattleRandom.FromState(0x12345678), new RoleLiveState([zeroContent.InitialRole]), equipmentState: zero);
        zeroScript.Start("shared", "npc", 60);
        Assert.False(zero.Declared);
        Assert.Equal(40, zeroScript.PendingBattle!.Session.Current.Players[0].Attack);
        var isolated = BattleEquipmentState.Initialize(normal);
        Assert.Equal(30, isolated.AttackBonus(1));
        Assert.Equal(60000, isolated.StatusOverlay(1)[8]);
        var remove = Fixture();
        remove.Commands[1] = new JsonObject { ["label"] = "L0001", ["op"] = "removeItem", ["itemId"] = 170,
            ["count"] = 1, ["shortageTarget"] = null, ["next"] = "L0002",
            ["source"] = new JsonObject { ["index"] = 1, ["opcode"] = 0x20, ["operands"] = new JsonArray(170, 1, 0) } };
        var stillUnsupported = TriggerScriptSession.ForSharedRoles(remove.Load(), TriggerScriptSessionTests.Language(), normal,
            OriginalBattleRandom.FromState(0x12345678), new RoleLiveState([normal.InitialRole]), inventoryLiveState: new InventoryLiveState([]), equipmentState: isolated);
        Assert.Contains("removeItem", Assert.Throws<InvalidDataException>(() => stillUnsupported.Start("shared", "npc", 60)).Message);
        Assert.Equal(30, isolated.AttackBonus(1));

        static TriggerBattleContent EquippedContent(bool declaredPanels, string? unsupported = null)
        {
            int[] worn = [170, 0, 0, 171, 0, 0];
            var role = Role() with { Equipment = worn, Attack = 40, MagicPower = 12, Defense = 20, Dexterity = 100, FleeRate = 6 };
            var grid = Enumerable.Range(0, 6).Select(id => (IReadOnlyList<int>)(id == 1 ? worn : id == 5 ? new[] { 0, 0, 0, 171, 0, 0 } : new int[6])).ToArray();
            var head = Enumerable.Range(0, 6).Select(id => id == 1
                ? new BattleEquipmentEffect(10, 4, 20, unsupported == "sprite" ? 9 : 0, new int[9], 3, 4, 5)
                    { AttackAll = unsupported == "attackAll" ? 2 : 0, CooperativeMagic = unsupported == "cooperativeMagic" ? 7 : 0 }
                : new BattleEquipmentEffect(0, 0, 0, 0, new int[9])).ToArray();
            var hand = Enumerable.Range(0, 6).Select(id => id == 1
                ? new BattleEquipmentEffect(20, 0, 0, 0, [0, 0, 0, 0, 0, 0, 0, 0, 60000])
                : new BattleEquipmentEffect(0, 0, 0, 0, new int[9])).ToArray();
            return new TriggerBattleContent([role], [new(1, 100, 150, 70, 20, 100) { Equipment = worn }],
                new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() },
                new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = new[] { new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) } },
                grid, [new(170, head), new(171, hand)], panelDeclaredRoles: declaredPanels ? [1] : null);
        }
    }

    [Fact]
    public void ValidateEntry_returns_selected_named_requirements_without_executing_battles()
    {
        var fixture = Fixture(); // EnemyTeamId=18 is edited; source operands deliberately still say 99.
        var requirements = TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc");
        Assert.Equal(new[] { 18 }, requirements.BattleTeamIds);
        Assert.Empty(requirements.PortraitIds);
        var display = Assert.Single(requirements.DisplayBlocks);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), display.MessageReferences[0].Position);
        Assert.Equal(61, display.Content.StartMessageId);
        Assert.Equal(1, display.Content.Span);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)requirements.BattleTeamIds).Add(99));
        Assert.Throws<NotSupportedException>(() => ((IList<TriggerMessageReference>)display.MessageReferences).Clear());
        Assert.Throws<NotSupportedException>(() => ((IList<DialogueMessagePart>)display.Content.Parts).Clear());
        fixture.Commands.Clear();
        Assert.Equal(61, display.MessageReferences[0].StartMessageId);
    }

    [Fact]
    public void ValidateEntry_collects_named_portraits_and_immutable_display_ranges_not_retained_operands()
    {
        var fixture = new EventFixture();
        fixture.Commands[1]!["portraitId"] = 7;
        var requirements = TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc");
        Assert.Equal(new[] { 7 }, requirements.PortraitIds);
        Assert.Empty(requirements.BattleTeamIds);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), Assert.Single(requirements.DisplayBlocks).MessageReferences[0].Position);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)requirements.PortraitIds)[0] = 59);
        fixture.Commands[1]!["portraitId"] = 8;
        Assert.Equal(7, requirements.PortraitIds[0]);
    }

    [Fact]
    public void ValidateEntry_loop_requirements_are_deduplicated_without_running_any_battle()
    {
        var fixture = Fixture();
        fixture.Commands[1] = Battle(1, boss: false, flee: "L0001");
        fixture.Commands[3] = End(3);
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("after battle")])]);
        var requirements = TriggerScriptSession.ValidateEntry(fixture.Load(), language, Content(), "shared", "npc");
        Assert.Equal(new[] { 18 }, requirements.BattleTeamIds);
        Assert.Single(requirements.DisplayBlocks);
        Assert.Equal("after battle", requirements.DisplayBlocks[0].Content.Parts[0].Text);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public void ValidateEntry_checks_initial_content_without_starting_a_call_or_changing_role(int hp)
    {
        var events = Fixture().Load();
        var content = Content(Role() with { Hp = hp });
        TriggerScriptSession.ValidateEntry(events, TriggerScriptSessionTests.Language(), content, "shared", "npc");
        Assert.Equal(hp, content.InitialRole.Hp);
        Assert.Equal(20, content.InitialRole.Mp);
        Assert.Equal(55, content.InitialRole.HiddenExperience["attack"].Count);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = new TriggerScriptSession(events, TriggerScriptSessionTests.Language(), content, random);
        Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
        Assert.Null(script.CurrentPosition);
        Assert.Null(script.PendingBattle);
        script.Start("shared", "npc", 28);
        Assert.Equal(hp == 0 ? 1 : 100, script.PendingBattle!.Session.Role().Hp);
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Theory]
    [InlineData("events")]
    [InlineData("language")]
    [InlineData("content")]
    public void ValidateEntry_rejects_missing_dependencies(string missing)
    {
        Assert.Throws<ArgumentNullException>(() => TriggerScriptSession.ValidateEntry(
            missing == "events" ? null! : Fixture().Load(),
            missing == "language" ? null! : TriggerScriptSessionTests.Language(),
            missing == "content" ? null! : Content(), "shared", "npc"));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(256)]
    public void ValidateEntry_rejects_out_of_range_inherited_color(int color)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => TriggerScriptSession.ValidateEntry(
            Fixture().Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc", color));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(255)]
    public void ValidateEntry_accepts_inherited_color_endpoints(int color)
    {
        TriggerScriptSession.ValidateEntry(Fixture().Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc", color);
    }

    [Theory]
    [InlineData("file")]
    [InlineData("entry")]
    [InlineData("auto")]
    public void ValidateEntry_requires_an_existing_trigger_entry(string fault)
    {
        var fixture = Fixture();
        if (fault == "auto")
        {
            fixture.Entry["kind"] = "auto";
            fixture.Entry["slot"] = "wAutoScript";
        }
        var error = Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(
            fixture.Load(), TriggerScriptSessionTests.Language(), Content(), fault == "file" ? "absent" : "shared",
            fault == "entry" ? "absent" : "npc"));
        Assert.Contains(fault == "auto" ? "auto context is unsupported" : "missing entry", error.Message);
    }

    [Theory]
    [InlineData("en", false)]
    [InlineData("en", true)]
    [InlineData("zh-Hans", false)]
    [InlineData("zh-Hans", true)]
    public void ValidateEntry_uses_only_the_supplied_language_and_exact_message_range(string languageId, bool missing)
    {
        var language = new DialogueLanguagePackage(languageId, [new DialogueMessageBlock(61, missing ? 61 : 62,
            [DialogueMessagePart.FromText(languageId == "en" ? "Victory" : "胜利")])]);
        if (missing)
        {
            var error = Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(
                Fixture().Load(), language, Content(), "shared", "npc"));
            Assert.Contains("shared.json#L0002 @0002", error.Message);
            Assert.Contains($"Language '{languageId}' is missing message range 61+1", error.Message);
        }
        else TriggerScriptSession.ValidateEntry(Fixture().Load(), language, Content(), "shared", "npc");
    }

    [Fact]
    public void ValidateEntry_disabled_entry_does_not_execute_archived_commands_or_grant_unselected_capabilities()
    {
        var fixture = Fixture();
        fixture.Entry["target"] = null;
        fixture.Entry["sourceAddress"] = 0;
        var content = Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { Experience = 1 });
        var requirements = TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), content, "shared", "npc");
        Assert.Empty(requirements.DisplayBlocks);
        Assert.Empty(requirements.PortraitIds);
        Assert.Empty(requirements.BattleTeamIds);
        Assert.Equal(1, content.Teams[18].Experience);
        Assert.Equal(100, content.InitialRole.Hp);
    }

    [Theory]
    [InlineData("battle", false)]
    [InlineData("battle", true)]
    [InlineData("display", false)]
    [InlineData("display", true)]
    [InlineData("completed", false)]
    [InlineData("completed", true)]
    public void ValidateEntry_is_independent_of_live_requests_and_never_resets_the_settled_role(string phase, bool reject)
    {
        var events = Fixture().Load();
        var language = TriggerScriptSessionTests.Language();
        var content = Content();
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = new TriggerScriptSession(events, language, content, random);
        script.Start("shared", "npc", 28);
        if (phase != "battle")
        {
            var battle = script.PendingBattle!;
            Win(battle);
            Assert.True(script.AcknowledgeBattle(battle.Id, battle.Session.Result));
            Assert.Equal(125, script.BattleRole!.Hp);
            if (phase == "completed") FinishDisplay(script);
        }
        var before = (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.CurrentState);
        var combat = script.PendingBattle?.Session.Current;
        var display = script.PendingDisplay?.Display.Current;
        if (reject)
        {
            var unsupported = Content(growth: new(new int[100], []));
            Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(events, language, unsupported, "shared", "npc"));
        }
        else TriggerScriptSession.ValidateEntry(events, language, content, "shared", "npc");
        Assert.Equal(before, (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.CurrentState));
        Assert.Same(combat, script.PendingBattle?.Session.Current);
        Assert.Same(display, script.PendingDisplay?.Display.Current);
        Assert.Equal(100, content.InitialRole.Hp);
        if (phase == "completed")
        {
            script.Start("shared", "npc", 65535);
            Assert.Equal(28, script.Caller);
            Assert.Equal(125, script.PendingBattle!.Session.Role().Hp);
            Assert.Equal(35, script.PendingBattle.Session.Role().Mp);
        }
    }

    [Fact]
    public void Named_battle_waits_for_real_lifecycle_settlement_then_resumes_dialogue_to_keep_end()
    {
        AssertStandardRules(Content());
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(Fixture(), random);
        script.Start("shared", "npc", 28);
        var request = Assert.IsType<TriggerBattleRequest>(script.PendingBattle);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
        Assert.True(script.BlocksSceneUpdates);
        Assert.Equal(18, request.EnemyTeamId);
        Assert.True(request.IsBoss);
        Assert.Null(request.FleeAddress);
        Assert.Equal(4, request.LossAddress);
        Assert.Equal(2, request.NextAddress);
        Assert.Equal(28, request.Caller);
        Assert.Equal(new TriggerPosition("shared", "L0001", 1), request.Position);
        Assert.Equal(request.Position, script.CurrentPosition);
        Assert.Null(script.PendingDisplay);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.Equal(100, script.BattleRole!.Hp);
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, request.Session.Result!.Outcome);
        Assert.Equal(100, request.Session.Current.PlayerHp);
        Assert.Equal(125, request.Session.Role().Hp);
        Assert.Equal(100, script.BattleRole.Hp);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Null(script.PendingBattle);
        Assert.Equal(125, script.BattleRole.Hp);
        Assert.Equal(35, script.BattleRole.Mp);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), script.BattleRole.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), script.BattleRole.HiddenExperience["health"]);
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, script.Phase);
        var display = Assert.IsType<TriggerDialogueRequest>(script.PendingDisplay);
        Assert.Equal(new TriggerPosition("shared", "L0004", 4), script.CurrentPosition);
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(script.AcknowledgeDisplay(display.Id));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.False(script.BlocksSceneUpdates);
        Assert.Equal(28, script.Caller);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(request.Session.Result!.RandomState, random.CurrentState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Real_lost_uses_nullable_loss_successor_without_recovery_or_return_entry_rewrite(bool explicitLoss)
    {
        var fixture = Fixture();
        fixture.Commands[1]!["lossTarget"] = explicitLoss ? "L0004" : null;
        AssertStandardRules(Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1)), lost: true);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(fixture, random, Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1)));
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        request.Session.Advance();
        Assert.Null(request.Session.Result);
        Assert.Equal(1, request.Session.Role().HiddenExperience["attack"].Count);
        request.Session.Advance();
        Assert.Equal(ClassicBattlePhase.Lost, request.Session.Result!.Outcome);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal(0, script.BattleRole!.Hp);
        Assert.Equal(20, script.BattleRole.Mp);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), script.BattleRole.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), script.BattleRole.HiddenExperience["health"]);
        if (!explicitLoss) FinishDisplay(script);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new TriggerPosition("shared", "L0004", 4), script.CurrentPosition);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        Assert.Equal(request.Session.Result!.RandomState, random.CurrentState);
        var settled = script.BattleRole;
        Assert.False(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Same(settled, script.BattleRole);
        script.Start("shared", "npc", 65535);
        Assert.Equal(28, script.Caller);
        Assert.Equal(0, script.BattleRole.Hp);
        Assert.Equal(1, script.PendingBattle!.Session.Role().Hp);
        Assert.All(script.PendingBattle.Session.Role().HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        Assert.Equal(17, script.PendingBattle.Session.Role().PrimaryExperience.Count);
    }

    [Fact]
    public void Multiple_battles_and_later_Start_use_settled_role_not_template_HP_and_reject_stale_receipts()
    {
        var fixture = Fixture();
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        AssertStandardRules(Content(), twoWins: true);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(fixture, random);
        script.Start("shared", "npc", 28);
        var first = script.PendingBattle!;
        Win(first);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        var second = script.PendingBattle!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotSame(first.Session, second.Session);
        Assert.Equal(125, second.Session.Role().Hp);
        Assert.Equal(35, second.Session.Role().Mp);
        Assert.Equal(0, second.Session.Role().HiddenExperience["attack"].Count);
        Assert.Equal(1, script.BattleRole!.HiddenExperience["attack"].Count);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), script.CurrentPosition);
        AssertInert(script, random, () => script.AcknowledgeBattle(first.Id, first.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeBattle(second.Id, first.Session.Result));
        Win(second);
        Assert.True(script.AcknowledgeBattle(second.Id, second.Session.Result));
        Assert.Equal(137, script.BattleRole.Hp);
        Assert.Equal(42, script.BattleRole.Mp);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new TriggerPosition("shared", "L0003", 3), script.CurrentPosition);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(second.Session.Result!.RandomState, random.CurrentState);
        script.Start("shared", "npc", 65535);
        Assert.Equal(28, script.Caller);
        Assert.Equal(137, script.PendingBattle!.Session.Role().Hp);
        AssertInert(script, random, () => script.AcknowledgeBattle(second.Id, second.Session.Result));
        var independent = Script(fixture, OriginalBattleRandom.FromState(0x12345678));
        independent.Start("shared", "npc", 28);
        Assert.Equal(100, independent.PendingBattle!.Session.Role().Hp);
    }

    [Fact]
    public void Premature_null_wrong_ID_cross_lifecycle_cross_script_and_display_receipts_are_inert()
    {
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(Fixture(), random);
        var other = Script(Fixture(), OriginalBattleRandom.FromState(0x12345678));
        AssertInert(script, random, () => script.AcknowledgeBattle(Guid.NewGuid(), null));
        script.Start("shared", "npc", 28);
        other.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        var foreign = other.PendingBattle!;
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeDisplay(request.Id));
        var role = script.BattleRole;
        var context = script.Context;
        Assert.Throws<InvalidOperationException>(() => script.Start("missing", "missing", -1));
        Assert.Same(request, script.PendingBattle);
        Assert.Same(role, script.BattleRole);
        Assert.Equal(context, script.Context);
        Assert.Equal(0x12345678u, random.CurrentState);
        Win(foreign);
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, foreign.Session.Result));
        Win(request);
        AssertInert(script, random, () => script.AcknowledgeBattle(Guid.NewGuid(), request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeBattle(foreign.Id, request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, null));
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, foreign.Session.Result));
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, request.Session.Result));
        var display = script.PendingDisplay!;
        Assert.Throws<InvalidOperationException>(() => script.Start("shared", "npc", 99));
        Assert.Same(display, script.PendingDisplay);
        FinishDisplay(script);
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeDisplay(display.Id));
    }

    [Fact]
    public void Completed_display_receipt_cannot_cross_into_battle_or_consume_the_next_request()
    {
        var fixture = Fixture();
        fixture.Commands[1] = new EventFixture().Commands[2]!.DeepClone();
        fixture.Commands[1]!["label"] = "L0001";
        fixture.Commands[1]!["source"]!["index"] = 1;
        fixture.Commands[1]!["next"] = "L0002";
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = new TriggerScriptSession(fixture.Load(), new DialogueLanguagePackage("en", [
            new DialogueMessageBlock(61, 61, [DialogueMessagePart.Clear])]), Content(), random);
        script.Start("shared", "npc", 28);
        var display = script.PendingDisplay!;
        Assert.Equal(DialogueDisplayPhase.Completed, display.Display.Current.Phase);
        Assert.Null(script.PendingBattle);
        AssertInert(script, random, () => script.AcknowledgeBattle(display.Id, null));
        Assert.True(script.AcknowledgeDisplay(display.Id));
        var battle = script.PendingBattle!;
        AssertInert(script, random, () => script.AcknowledgeDisplay(display.Id));
        AssertInert(script, random, () => script.AcknowledgeDisplay(battle.Id));
        Win(battle);
        AssertInert(script, random, () => script.AcknowledgeBattle(display.Id, battle.Session.Result));
        Assert.True(script.AcknowledgeBattle(battle.Id, battle.Session.Result));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
    }

    [Theory]
    [InlineData("next", "raw")]
    [InlineData("next", "unsupported")]
    [InlineData("next", "language")]
    [InlineData("next", "team")]
    [InlineData("next", "enemy")]
    [InlineData("loss", "raw")]
    [InlineData("flee", "raw")]
    [InlineData("loss", "unsupported")]
    [InlineData("flee", "unsupported")]
    [InlineData("loss", "language")]
    [InlineData("flee", "language")]
    [InlineData("loss", "team")]
    [InlineData("flee", "team")]
    [InlineData("loss", "enemy")]
    [InlineData("flee", "enemy")]
    public void Every_encoded_branch_is_preflighted_even_without_flee_input_or_random_draws(string branch, string fault)
    {
        var fixture = Fixture();
        fixture.Commands[1] = Battle(1, loss: branch == "loss" ? "L0003" : null,
            boss: branch != "flee", flee: branch == "flee" ? "L0003" : null);
        fixture.Commands[2] = branch == "next" ? JsonNode.Parse("""{"label":"L0002","op":"setDialog","box":"upper","portraitId":0,"color":0,"rngWord":0,"next":"L0003","source":{"index":2,"opcode":60,"operands":[0,0,0]}}""") : End(2);
        fixture.Commands[3] = fault switch
        {
            "raw" => JsonNode.Parse("""{"label":"L0003","op":"raw","next":"L0004","source":{"index":3,"opcode":7,"operands":[18,0,0]}}"""),
            "unsupported" => JsonNode.Parse("""{"label":"L0003","op":"advanceEntry","next":"L0004","source":{"index":3,"opcode":167,"operands":[0,0,0]}}"""),
            "language" => new EventFixture().Commands[3]!.DeepClone(),
            _ => Battle(3, team: 19)
        };
        var teams = new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 43, 0, 0, 0, 1) };
        if (fault == "enemy") teams[19] = new(8, 0, 43, 0, 0, 0, 1) { DualMove = 1 };
        var content = new TriggerBattleContent(Role(), new(1, 100, 150, 40, 20, 100), Growth(), teams);
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(62, 62, [DialogueMessagePart.FromText("$7A")])]);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var events = fixture.Load();
        var preflightError = Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(events, language, content, "shared", "npc"));
        Assert.Contains("shared.json#L0003 @0003", preflightError.Message);
        var script = new TriggerScriptSession(events, language, content, random);
        var role = script.BattleRole;
        var context = script.Context;
        var error = Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28));
        Assert.Contains("shared.json#L0003 @0003", error.Message);
        Assert.Equal(preflightError.Message, error.Message);
        Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
        Assert.Equal(0, script.Caller);
        Assert.Equal(0, script.ReturnEntry);
        Assert.Null(script.CurrentPosition);
        Assert.Null(script.PendingBattle);
        Assert.Null(script.PendingDisplay);
        Assert.Same(role, script.BattleRole);
        Assert.Equal(55, script.BattleRole!.HiddenExperience["attack"].Count);
        Assert.Equal(context, script.Context);
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Theory]
    [InlineData("hp-domain")]
    [InlineData("threshold")]
    [InlineData("magic")]
    [InlineData("hidden-alias")]
    [InlineData("player-hook")]
    public void Unsupported_role_player_or_growth_is_rejected_before_context_or_role_effects(string fault)
    {
        var role = Role();
        var growth = Growth();
        var player = new ClassicBattlePlayer(1, 100, 150, 40, 20, 100);
        switch (fault)
        {
            case "hp-domain": role = role with { MaxHp = 32768 }; player = player with { MaxHp = 32768 }; break;
            case "threshold": growth = growth with { LevelUpExperience = new int[100] }; break;
            case "magic": growth = growth with { LevelUpMagics = [new(65537, 11)] }; break;
            case "hidden-alias": role = role with { HiddenExperience = role.HiddenExperience.ToDictionary(x => x.Key == "attack" ? "ATTACK" : x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase) }; break;
            case "player-hook": player = player with { DyingScript = 6 }; break;
        }
        var content = new TriggerBattleContent(role, player, growth, new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 43, 0, 0, 0, 1) });
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var preflightError = Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(
            Fixture().Load(), TriggerScriptSessionTests.Language(), content, "shared", "npc"));
        Assert.Contains("shared.json#L0001 @0001", preflightError.Message);
        var script = Script(Fixture(), random, content);
        var initial = script.BattleRole;
        var context = script.Context;
        var error = Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28));
        Assert.Contains("shared.json#L0001 @0001", error.Message);
        Assert.Equal(preflightError.Message, error.Message);
        Assert.Contains(fault switch
        {
            "hp-domain" => "maxHP <= 32767",
            "threshold" or "hidden-alias" => "complete valid EXP data and growth tables",
            "magic" => "valid learnable-magic rows",
            _ => "role hook address 0006 is outside the event collection"
        }, error.Message);
        Assert.Same(initial, script.BattleRole);
        Assert.Equal(context, script.Context);
        Assert.Null(script.PendingBattle);
        Assert.Null(script.PendingDisplay);
        Assert.Null(script.CurrentPosition);
        Assert.Equal(0, script.Caller);
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Cross_file_loss_to_another_battle_and_a_cycle_preflight_without_previewing_combat(bool missingTeam)
    {
        var fixture = Fixture();
        fixture.Index["files"] = new JsonArray("shared", "targets");
        var end = fixture.Commands[4]!.DeepClone();
        fixture.Commands.RemoveAt(4);
        fixture.Commands[1] = Battle(1, loss: "targets#L0004", boss: false, flee: "L0001");
        fixture.Commands[2] = End(2);
        fixture.Commands[3] = End(3);
        fixture.Commands[3]!["next"] = "targets#L0004";
        var nextBattle = Battle(4, team: missingTeam ? 19 : 18, loss: "shared#L0001");
        nextBattle["next"] = "L0005";
        end["label"] = "L0005";
        end["source"]!["index"] = 5;
        fixture.Files["targets"] = new JsonObject { ["formatVersion"] = 1, ["profile"] = "faithful", ["fileId"] = "targets",
            ["entries"] = new JsonArray(), ["commands"] = new JsonArray(nextBattle, end) };
        fixture.Index["source"]!["instructionCount"] = 6;
        fixture.Index["source"]!["byteLength"] = 48;
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var content = Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1));
        if (!missingTeam) AssertStandardRules(content, lost: true);
        var script = Script(fixture, random, content);
        if (missingTeam)
        {
            var error = Assert.Throws<InvalidDataException>(() => TriggerScriptSession.ValidateEntry(
                fixture.Load(), TriggerScriptSessionTests.Language(), content, "shared", "npc"));
            Assert.Contains("targets.json#L0004 @0004: Missing battle team 19", error.Message);
            Assert.Equal(error.Message, Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28)).Message);
            Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
            Assert.Null(script.PendingBattle);
            Assert.Null(script.CurrentPosition);
            Assert.Equal(0x12345678u, random.CurrentState);
            return;
        }
        TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), content, "shared", "npc");
        script.Start("shared", "npc", 28);
        Assert.Equal(0x12345678u, random.CurrentState);
        var first = script.PendingBattle!;
        Assert.False(first.IsBoss);
        Assert.Equal(1, first.FleeAddress);
        first.Session.SelectAttack(0, 0);
        first.Session.Advance();
        first.Session.Advance();
        Assert.Equal(ClassicBattlePhase.Lost, first.Session.Result!.Outcome);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        Assert.Equal(new TriggerPosition("targets", "L0004", 4), script.CurrentPosition);
        Assert.Equal(1, script.PendingBattle!.Session.Role().Hp);
        Assert.Equal(0, script.BattleRole!.Hp);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        Assert.Equal(first.Session.Result!.RandomState, random.CurrentState);
        AssertInert(script, random, () => script.AcknowledgeBattle(script.PendingBattle!.Id, first.Session.Result));
    }

    [Fact]
    public void Content_deeply_copies_all_inputs_used_by_later_battles_and_exposes_readonly_role()
    {
        var role = Role();
        int[] xp = Enumerable.Repeat(100, 100).ToArray();
        BattleLevelUpMagic[] magics = [new(2, 9)];
        int[] enemyStatus = new int[9], enemyPoison = [0], playerStatus = new int[9], playerPoison = [0], equipment = new int[6];
        var teams = new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 43, 0, 0, 0, 1) { Statuses = enemyStatus, Poisons = enemyPoison } };
        var content = new TriggerBattleContent(role, new(1, 100, 150, 40, 20, 100)
            { Equipment = equipment, Statuses = playerStatus, Poisons = playerPoison }, new(xp, magics), teams);
        ((int[])role.Equipment)[0] = 8;
        ((int[])role.Magics)[0] = 8;
        ((int[])role.Statuses)[0] = 8;
        ((Dictionary<string, BattleExperienceSnapshot>)role.HiddenExperience)["attack"] = new(100, 99, 500);
        xp[2] = 1;
        magics[0] = new(2, 11);
        enemyStatus[0] = enemyPoison[0] = playerStatus[0] = playerPoison[0] = equipment[0] = 8;
        teams.Clear();
        var fixture = Fixture();
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        var script = Script(fixture, OriginalBattleRandom.FromState(0x12345678), content);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)script.BattleRole!.Magics)[0] = 77);
        Assert.Throws<NotSupportedException>(() => ((IDictionary<string, BattleExperienceSnapshot>)script.BattleRole!.HiddenExperience)["health"] = new(0, 0, 0));
        var initial = script.BattleRole;
        script.Start("shared", "npc", 28);
        var first = script.PendingBattle!;
        Win(first);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        var second = script.PendingBattle!;
        Win(second);
        Assert.True(script.AcknowledgeBattle(second.Id, second.Session.Result));
        Assert.Equal(137, script.BattleRole!.Hp);
        Assert.Equal(9, script.BattleRole.Magics[0]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), script.BattleRole.HiddenExperience["attack"]);
        Assert.Equal(100, initial!.Hp);
        Assert.Equal(55, initial.HiddenExperience["attack"].Count);
    }

    [Fact]
    public void Keep_end_excludes_archived_raw_and_later_battles_and_preserves_phase_numbers()
    {
        var fixture = Fixture();
        fixture.Commands[2] = End(2);
        fixture.Commands[3] = Battle(3, team: 999);
        TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc");
        var script = Script(fixture, OriginalBattleRandom.FromState(0x12345678));
        script.Start("shared", "npc", 28);
        Win(script.PendingBattle!);
        Assert.True(script.AcknowledgeBattle(script.PendingBattle!.Id, script.PendingBattle.Session.Result));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(0, (int)TriggerScriptPhase.Ready);
        Assert.Equal(1, (int)TriggerScriptPhase.WaitingForDisplay);
        Assert.Equal(2, (int)TriggerScriptPhase.Completed);
        Assert.Equal(3, (int)TriggerScriptPhase.WaitingForBattle);
    }

    [Theory]
    [InlineData("hp")]
    [InlineData("role")]
    [InlineData("maxhp")]
    public void Initial_player_snapshot_mismatch_is_not_silently_overwritten(string field)
    {
        var player = new ClassicBattlePlayer(1, 100, 150, 40, 20, 100);
        player = field switch { "hp" => player with { Hp = 99 }, "role" => player with { RoleId = 0 }, _ => player with { MaxHp = 151 } };
        Assert.Throws<InvalidDataException>(() => new TriggerBattleContent(Role(), player, Growth(), new Dictionary<int, ClassicBattleEnemy>()));
    }

    [Fact]
    public void Lost_failure_branch_runs_centered_dialogue_music_red_then_parks_at_reload()
    {
        var fixture = new EventFixture();
        fixture.Index["source"]!["instructionCount"] = 10;
        fixture.Index["source"]!["byteLength"] = 80;
        Pad(fixture, 10);
        fixture.Commands[1] = Battle(1); // Lost jumps to L0004; the won path stops at L0002.
        fixture.Commands[2] = End(2);
        fixture.Commands[3] = End(3);
        fixture.Commands[4] = JsonNode.Parse("""
          {"label":"L0004","op":"setDialog","box":"centerWindow","color":0,"next":"L0005","source":{"index":4,"opcode":62,"operands":[0,0,0]}}
          """);
        fixture.Commands[5] = JsonNode.Parse("""
          {"label":"L0005","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0006","source":{"index":5,"opcode":65535,"operands":[61,0,0]}}
          """);
        fixture.Commands[6] = JsonNode.Parse("""
          {"label":"L0006","op":"setMusic","musicId":0,"mode":0,"next":"L0007","source":{"index":6,"opcode":67,"operands":[0,0,0]}}
          """);
        fixture.Commands[7] = JsonNode.Parse("""
          {"label":"L0007","op":"fadeToRed","next":"L0008","source":{"index":7,"opcode":79,"operands":[0,0,0]}}
          """);
        fixture.Commands[8] = JsonNode.Parse("""
          {"label":"L0008","op":"requestReload","next":"L0009","source":{"index":8,"opcode":78,"operands":[0,0,0]}}
          """);
        AssertStandardRules(Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1)), lost: true);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var language = new DialogueLanguagePackage("zh-Hans", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("lost")])]);
        var script = new TriggerScriptSession(fixture.Load(), language,
            Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1)), random);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        request.Session.Advance();
        request.Session.Advance();
        Assert.Equal(ClassicBattlePhase.Lost, request.Session.Result!.Outcome);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        // The failure branch re-enters through the centered dialogue context before the effects.
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, script.Phase);
        var popup = script.PendingDisplay!;
        Assert.Equal("centerWindow", popup.Context.Box);
        Assert.Equal("lost", popup.Display.Current.VisibleText);
        popup.Display.Update(1399, false, false);
        Assert.Equal("lost", popup.Display.Current.VisibleText);
        Assert.Equal(0, popup.Display.Current.PaletteRotation);
        Assert.False(script.AcknowledgeDisplay(popup.Id));
        Assert.Null(script.Music);
        Assert.False(script.FadedToRed);
        popup.Display.Update(1, false, false);
        Assert.True(script.AcknowledgeDisplay(popup.Id));
        // setMusic and fadeToRed are pure formal transitions; 0x004E parks the call forever.
        Assert.Equal(new TriggerMusicState(0, 0), script.Music);
        Assert.True(script.FadedToRed);
        Assert.Equal(TriggerScriptPhase.WaitingForLostReload, script.Phase);
        Assert.True(script.BlocksSceneUpdates);
        Assert.Equal(new TriggerLostReloadRequest(new("shared", "L0008", 8), 18, true), script.PendingLostReload);
        Assert.Null(script.PendingDisplay);
        Assert.Equal(new TriggerPosition("shared", "L0008", 8), script.CurrentPosition);
        Assert.Equal(28, script.Caller);
        var parked = (script.Phase, script.PendingLostReload, script.Music, script.FadedToRed, script.CurrentPosition);
        Assert.False(script.AcknowledgeDisplay(Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => script.Start("shared", "npc", 28));
        Assert.Equal(parked, (script.Phase, script.PendingLostReload, script.Music, script.FadedToRed, script.CurrentPosition));
    }

    [Fact]
    public void Reload_without_a_lost_battle_carries_no_enemy_team_context()
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = JsonNode.Parse("""
          {"label":"L0001","op":"requestReload","next":"L0002","source":{"index":1,"opcode":78,"operands":[0,0,0]}}
          """);
        var script = new TriggerScriptSession(fixture.Load(), TriggerScriptSessionTests.Language());
        script.Start("shared", "npc", 60);
        Assert.Equal(TriggerScriptPhase.WaitingForLostReload, script.Phase);
        Assert.Equal(new TriggerLostReloadRequest(new("shared", "L0001", 1), null, false), script.PendingLostReload);
    }

    [Fact]
    public void Preflight_stops_at_the_reload_boundary_and_never_walks_past_it()
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = JsonNode.Parse("""
          {"label":"L0001","op":"requestReload","next":"L0002","source":{"index":1,"opcode":78,"operands":[0,0,0]}}
          """);
        // An unsupported op after the reload never executes (script.c 0x004E returns 0),
        // so the selected-entry preflight accepts the call without requiring it.
        fixture.Commands[2] = JsonNode.Parse("""
          {"label":"L0002","op":"addItem","itemId":5,"count":1,"next":"L0003","source":{"index":2,"opcode":31,"operands":[5,1,0]}}
          """);
        TriggerScriptSession.ValidateEntry(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), "shared", "npc");
        var script = Script(fixture, new BindingRandom());
        script.Start("shared", "npc", 28);
        Assert.Equal(TriggerScriptPhase.WaitingForLostReload, script.Phase);
    }

    private static void Pad(EventFixture fixture, int count)
    {
        while (fixture.Commands.Count < count)
        {
            int index = fixture.Commands.Count;
            string label = "L" + index.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            // WORD order: once more commands exist, a trailing end's null next points at its successor.
            if (index > 0 && fixture.Commands[index - 1]!["next"] is null)
                fixture.Commands[index - 1]!["next"] = label;
            fixture.Commands.Add(JsonNode.Parse(
                "{\"label\":\"" + label + "\",\"op\":\"end\",\"mode\":\"keep\",\"next\":null,\"source\":{\"index\":" + index
                + ",\"opcode\":0,\"operands\":[0,0,0]}}"));
        }
    }

    [Fact]
    public void Battle_end_script_pauses_settlement_runs_with_enemy_slot_caller_then_completes()
    {
        var fixture = Fixture();
        fixture.Index["source"]!["instructionCount"] = 13;
        fixture.Index["source"]!["byteLength"] = 104;
        Pad(fixture, 13);
        fixture.Commands[8] = JsonNode.Parse("""
          {"label":"L0008","op":"setDialog","box":"lower","portraitId":0,"color":0,"rngWord":0,"next":"L0009","source":{"index":8,"opcode":61,"operands":[0,0,0]}}
          """);
        fixture.Commands[9] = JsonNode.Parse("""
          {"label":"L0009","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L0010","source":{"index":9,"opcode":65535,"operands":[61,0,0]}}
          """);
        fixture.Commands[10] = JsonNode.Parse("""
          {"label":"L0010","op":"showDialog","messageId":62,"descriptionLineWord":0,"next":"L0011","source":{"index":10,"opcode":65535,"operands":[62,0,0]}}
          """);
        fixture.Commands[11] = JsonNode.Parse("""
          {"label":"L0011","op":"randomJump","rate":50,"to":"L0009","next":"L0012","source":{"index":11,"opcode":6,"operands":[50,9,0]}}
          """);
        fixture.Commands[12] = JsonNode.Parse("""
          {"label":"L0012","op":"end","mode":"keep","next":null,"source":{"index":12,"opcode":0,"operands":[0,0,0]}}
          """);
        var content = Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { BattleEndScript = 8 });
        AssertEndRules(fixture, TriggerScriptSessionTests.Language(), content, 8, 9);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(fixture, random, content);
        Assert.Throws<InvalidOperationException>(script.StartBattleEndScript);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, request.Session.Current.Phase);
        Assert.Null(request.Session.Result);
        Assert.Equal(new ClassicBattleEndScript(0, 7, 8), request.Session.EndScript());
        Assert.NotNull(request.Session.Settlement);
        int hpBeforeScript = request.Session.Role().Hp;
        Receipt(request.Session, "battleEnd", 8, 0);
        var display = PrivateDisplay(request.Session, 9, 0, 61);
        Assert.Equal("lower", display.Context.Box);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
        Assert.Equal(28, script.Caller);
        Assert.Null(script.PendingDisplay);
        Assert.Null(request.Session.Result);
        Receipt(request.Session, "display", 9, 0);
        Assert.Null(script.RunningBattleEndScript);
        Assert.Null(request.Session.EndScript());
        Assert.Equal(ClassicBattlePhase.Won, request.Session.Result!.Outcome);
        Assert.Equal(hpBeforeScript + (150 - hpBeforeScript) / 2, request.Session.Role().Hp);
        Assert.Equal(28, script.Caller);
        Assert.Equal(request.Setup.RandomState, random.CurrentState);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        FinishDisplay(script);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
    }

    [Theory]
    [InlineData("fault")]
    [InlineData("changeHp")]
    [InlineData("startBattle")]
    public void Battle_end_script_closure_is_preflighted_and_rejects_before_any_side_effect(string fault)
    {
        var fixture = Fixture();
        fixture.Index["source"]!["instructionCount"] = 10;
        fixture.Index["source"]!["byteLength"] = 80;
        Pad(fixture, 10);
        fixture.Commands[8] = fault switch
        {
            "fault" => JsonNode.Parse("""
              {"label":"L0008","op":"raw","next":"L0009","source":{"index":8,"opcode":134,"operands":[0,65535,8]}}
              """),
            "changeHp" => JsonNode.Parse("""
              {"label":"L0008","op":"changeHp","scope":0,"amount":10,"next":"L0009","source":{"index":8,"opcode":27,"operands":[0,10,0]}}
              """),
            _ => Battle(8)
        };
        fixture.Commands[9] = JsonNode.Parse("""
          {"label":"L0009","op":"end","mode":"keep","next":null,"source":{"index":9,"opcode":0,"operands":[0,0,0]}}
          """);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = Script(fixture, random, Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { BattleEndScript = 8 }));
        var error = Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 28));
        Assert.Contains("shared.json#L0008 @0008", error.Message);
        Assert.Contains(fault switch
        {
            "fault" => "'raw'",
            "changeHp" => "changeHp requires a live-role or world owner",
            _ => "unsupported trigger command/context 'startBattle'"
        }, error.Message);
        Assert.Equal(Guid.Empty, script.CallId);
        Assert.Null(script.CurrentPosition);
        Assert.Null(script.PendingDisplay);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.Null(script.PendingBattle);
        Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
    }

    [Fact]
    public void Declared_role_panels_flow_into_the_next_battle_base_declaration()
    {
        var fixture = Fixture();
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        var role = Role() with { Attack = 40, MagicPower = 12, Defense = 20, Dexterity = 100, FleeRate = 6 };
        var enemy = new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1) { Experience = 120 };
        var declared = new TriggerBattleContent([role], [new(1, 100, 150, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = new[] { enemy } }, panelDeclaredRoles: [1]);
        AssertGrowthRules(declared);
        var script = Script(fixture, OriginalBattleRandom.FromState(0x12345678), declared);
        script.Start("shared", "npc", 28);
        var first = script.PendingBattle!;
        Win(first);
        // PAL_PlayerLevelUp draw order with the binding draws: attack 40+4+0, defense 20+2+0,
        // dexterity 100+2+0, magicPower 12+4+0, flee 6+2; the settled panels are the next base.
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        var second = script.PendingBattle!;
        var settled = first.Session.Role();
        var basePlayer = second.Session.Current.Players[0];
        Assert.Equal(settled.Attack, basePlayer.Attack);
        Assert.Equal(settled.Defense, basePlayer.Defense);
        Assert.Equal(settled.Dexterity, basePlayer.Dexterity);
        // Without the declaration the per-battle player panel stays the base (legacy behavior).
        var legacy = Script(fixture, OriginalBattleRandom.FromState(0x12345678), Content(role, enemy));
        legacy.Start("shared", "npc", 28);
        var firstLegacy = legacy.PendingBattle!;
        Win(firstLegacy);
        Assert.True(legacy.AcknowledgeBattle(firstLegacy.Id, firstLegacy.Session.Result));
        var legacySecond = legacy.PendingBattle!.Session.Current.Players[0];
        Assert.Equal(40, legacySecond.Attack);
        Assert.Equal(20, legacySecond.Defense);
        Assert.Equal(100, legacySecond.Dexterity);
    }

    [Fact]
    public void Shared_world_event_vitals_feed_real_battle_and_owned_settlement_feeds_world_and_next_battle()
    {
        var owner = new RoleLiveState([Role()]);
        var world = SharedWorld(owner, [1]);
        var vitals = world.PartyVitals[1];
        var historical = owner.Roles[1];
        var fixture = Fixture();
        fixture.Commands[1] = ChangeHpMp(1, -20);
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = Battle(3);
        AssertStandardRules(Content(Role() with { Hp = 80, Mp = 0 }));
        var script = new TriggerScriptSession(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), OriginalBattleRandom.FromState(0x12345678), world);
        var projection = script.BattleRoles!;
        script.Start("shared", "npc", 1);
        Assert.Equal(80, projection[1].Hp);
        var first = script.PendingBattle!;
        Assert.Equal((80, 0), (owner.Roles[1].Hp, owner.Roles[1].Mp));
        Assert.Equal((80, 0), (first.Session.Role().Hp, first.Session.Role().Mp));
        Assert.Equal(80, script.BattleRole!.Hp);
        Win(first);
        // Classic victory recovery: 80+(150-80)/2 = 115; 0+(50-0)/2 = 25.
        Assert.Equal((115, 25), (first.Session.Role().Hp, first.Session.Role().Mp));
        Assert.Equal((80, 0), (vitals.Hp, vitals.Mp)); // no raw combat/settlement publication before ACK
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        Assert.Equal((115, 25), (vitals.Hp, vitals.Mp));
        Assert.Equal((115, 25), (projection[1].Hp, projection[1].Mp));
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), owner.Roles[1].HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), owner.Roles[1].HiddenExperience["health"]);
        Assert.Equal((100, 20), (historical.Hp, historical.Mp));
        var second = script.PendingBattle!;
        Assert.Equal((115, 25), (second.Session.Role().Hp, second.Session.Role().Mp));
        Assert.NotSame(first.Session, second.Session);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Explicit_shared_factory_preserves_owner_without_world_and_accepts_only_matching_world(bool withWorld)
    {
        var owner = new RoleLiveState([Role() with { Hp = 60, Mp = 4 }]);
        var script = TriggerScriptSession.ForSharedRoles(Fixture().Load(), TriggerScriptSessionTests.Language(), Content(),
            OriginalBattleRandom.FromState(0x12345678), owner, withWorld ? SharedWorld(owner, [1]) : null);
        Assert.Equal((60, 4), (script.BattleRole!.Hp, script.BattleRole.Mp));
        script.Start("shared", "npc", 1);
        var request = script.PendingBattle!;
        Assert.Equal((60, 4), (request.Session.Role().Hp, request.Session.Role().Mp));
        Win(request);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Equal((105, 27), (owner.Roles[1].Hp, owner.Roles[1].Mp));
        var foreignWorld = SharedWorld(new RoleLiveState([Role()]), [1]);
        Assert.Throws<ArgumentException>(() => TriggerScriptSession.ForSharedRoles(Fixture().Load(),
            TriggerScriptSessionTests.Language(), Content(), OriginalBattleRandom.FromState(0x12345678), owner, foreignWorld));
        Assert.Throws<ArgumentNullException>(() => TriggerScriptSession.ForSharedRoles(Fixture().Load(),
            TriggerScriptSessionTests.Language(), Content(), OriginalBattleRandom.FromState(0x12345678), null!));
        var lightweightWorld = DynamicEventWorld.ForHost(
            new StaticSceneRules(new SceneMap(2, new uint[16384], [new SceneFrame(0, 32, 15)]), []),
            new StaticLeader(320, 320, 0, 0, 0, 3,
                new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30)))), 2, 0, 0);
        Assert.Throws<ArgumentException>(() => TriggerScriptSession.ForSharedRoles(Fixture().Load(),
            TriggerScriptSessionTests.Language(), Content(), OriginalBattleRandom.FromState(0x12345678), owner, lightweightWorld));
        // This old fifth-argument null call must still compile and select the world constructor.
        Assert.Throws<ArgumentNullException>(() => new TriggerScriptSession(Fixture().Load(),
            TriggerScriptSessionTests.Language(), Content(), OriginalBattleRandom.FromState(0x12345678), null!));
        Assert.Equal((105, 27), (owner.Roles[1].Hp, owner.Roles[1].Mp));
    }

    [Fact]
    public void Six_live_roles_project_two_in_content_order_and_merge_complete_growth_without_touching_spectators()
    {
        var panel = Role() with { Attack = 40, MagicPower = 12, Defense = 20, Dexterity = 100, FleeRate = 6 };
        var roles = Enumerable.Range(0, 6).Select(id => panel with { RoleId = id, Hp = 40000 + id, MaxHp = 60000,
            Equipment = new[] { id + 100, 0, 0, 0, 0, 0 }, Statuses = new[] { 7, 0, 0, 0, 0, 0, 0, 0, 0 } }).ToArray();
        roles[4] = panel with { RoleId = 4, Hp = 60, Mp = 4, Dexterity = 120 };
        roles[1] = panel with { Hp = 80, Mp = 8 };
        var owner = new RoleLiveState(roles);
        var spectators = new[] { 0, 2, 3, 5 }.ToDictionary(id => id, id => owner.Roles[id]);
        var content = new TriggerBattleContent([panel, panel with { RoleId = 4, Dexterity = 120 }],
            [new(4, 100, 150, 40, 20, 120), new(1, 100, 150, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth(), [4] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = new[] { new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1) { Experience = 120 } } },
            panelDeclaredRoles: [1, 4]);
        var fixture = Fixture();
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        AssertSixRoleGrowthRules(content, roles);
        var world = SharedWorld(owner); // actual world party0 remains separate from fixed combat[4,1]
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(), content, random, owner, world);
        Assert.Equal(new[] { 4, 1 }, script.BattleRoles!.Keys);
        Assert.Throws<InvalidOperationException>(() => script.BattleRole);
        script.Start("shared", "npc", 1);
        var first = script.PendingBattle!;
        Assert.Equal(new[] { 4, 1 }, first.Session.Current.Players.Select(player => player.RoleId));
        Assert.Equal(new[] { 60, 80 }, first.Session.Current.Players.Select(player => player.Hp));
        first.Session.SelectAttack(0, 0);
        first.Session.SelectAttack(1, 0);
        Assert.True(first.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, first.Session.Result!.Outcome);
        Assert.Equal(60, owner.Roles[4].Hp);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        // Complete owner values match the private result in the public canonical value domain.
        Assert.Equal(BattleSetupJson.Serialize(first.Setup with { State = first.Session.Result.State }),
            BattleSetupJson.Serialize(first.Setup with { State = first.Session.Result.State with
                { Roles = owner.Roles.Values.OrderBy(row => row.RoleId).ToArray() } }));
        var grown = owner.Roles[4];
        Assert.Equal(3, grown.Level);
        Assert.Equal((grown.MaxHp, grown.MaxMp), (grown.Hp, grown.Mp));
        Assert.InRange(grown.MaxHp, 161, 169);
        Assert.InRange(grown.MaxMp, 58, 63);
        Assert.Equal(new BattleExperienceSnapshot(25, 3, 17), grown.PrimaryExperience);
        Assert.Equal(1, grown.HiddenExperience["attack"].Count);
        Assert.InRange(grown.HiddenExperience["health"].Count, 2, 3);
        Assert.Equal(4, grown.HiddenExperience["health"].Level);
        Assert.InRange(grown.Attack, 44, 45);
        Assert.InRange(grown.MagicPower, 16, 17);
        Assert.InRange(grown.Defense, 22, 23);
        Assert.InRange(grown.Dexterity, 122, 123);
        Assert.Equal(8, grown.FleeRate);
        Assert.Equal(new[] { 9, 10 }, grown.Magics.Take(2));
        Assert.Equal(new int[6], grown.Equipment);
        Assert.Equal(new int[9], grown.Statuses);
        Assert.Equal(0, grown.CoveredByRoleId);
        Assert.Equal((grown.Hp, grown.Mp), (world.PartyVitals[4].Hp, world.PartyVitals[4].Mp));
        foreach (var (id, spectator) in spectators) Assert.Same(spectator, owner.Roles[id]);
        var second = script.PendingBattle!;
        Assert.Equal(new[] { 4, 1 }, second.Session.Current.Players.Select(player => player.RoleId));
        Assert.Equal((grown.Hp, grown.Mp, grown.Attack, grown.Dexterity), (second.Session.Roles()[4].Hp, second.Session.Roles()[4].Mp,
            second.Session.Current.Players[0].Attack, second.Session.Current.Players[0].Dexterity));
        Assert.Equal(new[] { 9, 10 }, second.Session.Roles()[4].Magics.Take(2));
    }

    [Fact]
    public void Battle_start_normalizes_zero_hp_puppet_participant_without_preflight_or_spectator_side_effects()
    {
        // #139 (battle.c 1568-1583): the preflight accepts a zero-HP puppet participant and mutates
        // nothing; only the real startBattle construction revives it at 1 HP, clears the puppet and
        // resets its hidden counts; a spectator outside the party never changes.
        var dead = Role() with { RoleId = 4, Hp = 0, Statuses = [0, 0, 0, 0, 7, 0, 0, 0, 0] };
        var spectator = Role() with { RoleId = 0, Hp = 0, Statuses = [0, 0, 0, 0, 9, 0, 0, 0, 0] };
        IReadOnlyList<ClassicBattleEnemy> enemies = [new(7, 0, 43, 0, 0, 0, 1)];
        var content = new TriggerBattleContent([dead], [new ClassicBattlePlayer(4, 0, 150, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [4] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = enemies });
        var owner = new RoleLiveState([dead, spectator]);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = TriggerScriptSession.ForSharedRoles(Fixture().Load(), TriggerScriptSessionTests.Language(),
            content, random, owner, SharedWorld(owner));
        var requirements = script.GetCurrentEntryRequirements("shared", "npc", 1);
        Assert.Contains(18, requirements.BattleTeamIds);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.Equal((0, 7, 55), (owner.Roles[4].Hp, owner.Roles[4].Statuses[4],
            owner.Roles[4].HiddenExperience["attack"].Count));
        script.Start("shared", "npc", 1);
        var entered = script.PendingBattle!.Session.Roles()[4];
        Assert.Equal(1, entered.Hp);
        Assert.All(entered.Statuses, value => Assert.Equal(0, value));
        Assert.All(entered.HiddenExperience.Values, xp => Assert.Equal(0, xp.Count));
        Assert.Equal(17, entered.PrimaryExperience.Count);
        // The owner merges only at the owned ack; the battle-entry view never writes it.
        Assert.Equal((0, 7, 55), (owner.Roles[4].Hp, owner.Roles[4].Statuses[4],
            owner.Roles[4].HiddenExperience["attack"].Count));
        Win(script.PendingBattle!);
        Assert.True(script.AcknowledgeBattle(script.PendingBattle!.Id, script.PendingBattle.Session.Result));
        Assert.Equal(75, owner.Roles[4].Hp); // 1 + (150-1)/2: the settled entry member
        Assert.All(owner.Roles[4].Statuses, value => Assert.Equal(0, value));
        Assert.Equal((0, 9, 55), (owner.Roles[0].Hp, owner.Roles[0].Statuses[4],
            owner.Roles[0].HiddenExperience["attack"].Count));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("maxHp")]
    [InlineData("equipment")]
    [InlineData("experience")]
    [InlineData("status-count")]
    [InlineData("timed-status")]
    [InlineData("magics-count")]
    [InlineData("magic-word")]
    [InlineData("hidden-alias")]
    [InlineData("growth-threshold")]
    [InlineData("hook-closure")]
    public void Shared_Start_preflight_rejects_participants_without_owner_request_or_random_side_effects(string fault)
    {
        var role = Role();
        if (fault == "maxHp") role = role with { MaxHp = 32768 };
        if (fault == "equipment") role = role with { Equipment = new[] { 8, 0, 0, 0, 0, 0 } };
        if (fault == "experience") role = role with { PrimaryExperience = new(-1, 2, 17) };
        if (fault == "status-count") role = role with { Statuses = new int[8] };
        if (fault == "timed-status") role = role with { Statuses = new[] { 0, 0, 0, 0, 0, 1, 0, 0, 0 } };
        if (fault == "magics-count") role = role with { Magics = new int[31] };
        if (fault == "magic-word") role = role with { Magics = new[] { 65536 }.Concat(new int[31]).ToArray() };
        if (fault == "hidden-alias") role = role with { HiddenExperience = role.HiddenExperience.ToDictionary(
            x => x.Key == "attack" ? "ATTACK" : x.Key, x => x.Value, StringComparer.OrdinalIgnoreCase) };
        var owner = new RoleLiveState(fault == "missing" ? [] : new[] { role });
        var before = owner.Roles.ToArray();
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var fixture = Fixture();
        fixture.Commands[1] = ChangeHpMp(1, -20); // must not execute before rejecting the reachable battle
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        var content = fault == "growth-threshold" ? Content(growth: new(new int[100], [])) : Content();
        if (fault == "hook-closure") content = new TriggerBattleContent(Role(), content.Player with { DyingScript = 6 },
            Growth(), content.Teams);
        var world = fault == "missing" ? SharedWorld(owner) : SharedWorld(owner, [1]);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(), content, random, owner, world);
        var context = script.Context;
        var error = Assert.Throws<InvalidDataException>(() => script.Start("shared", "npc", 1, Guid.NewGuid()));
        Assert.Contains(fault switch
        {
            "missing" => "Live roles are missing battle participant 1",
            "maxHp" => "maxHP <= 32767",
            "experience" or "hidden-alias" or "growth-threshold" => "complete valid EXP data and growth tables",
            "hook-closure" => "role hook address 0006 is outside the event collection",
            _ => "Invalid or unsupported baseline role state or mismatched combat player"
        }, error.Message);
        if (fault != "missing") Assert.Contains("shared.json#L0002 @0002", error.Message);
        Assert.Same(owner, world.RoleLiveState);
        Assert.Equal(context, script.Context);
        Assert.Null(script.PendingDisplay);
        Assert.Equal(0, script.Caller);
        Assert.Equal(0, script.ReturnEntry);
        Assert.Equal(before, owner.Roles.ToArray());
        Assert.Equal(TriggerScriptPhase.Ready, script.Phase);
        Assert.Equal(Guid.Empty, script.CallId);
        Assert.Null(script.SourceRequestId);
        Assert.Null(script.StartedEntry);
        Assert.Null(script.CurrentPosition);
        Assert.Null(script.PendingBattle);
        Assert.Equal(0x12345678u, random.CurrentState);
    }

    [Fact]
    public void Shared_owner_receipt_rejections_leave_all_records_and_script_unchanged_until_owned_ACK()
    {
        var owner = new RoleLiveState([Role(), Role() with { RoleId = 5, Hp = 60000, MaxHp = 65535 }]);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var fixture = Fixture();
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(), Content(), random, owner);
        void Reject(Guid id, BattleResult? receipt)
        {
            var before = owner.Roles.ToArray();
            var state = (script.Phase, script.PendingBattle, script.CurrentPosition, random.CurrentState);
            Assert.False(script.AcknowledgeBattle(id, receipt));
            Assert.Equal(before, owner.Roles.ToArray());
            Assert.Equal(state, (script.Phase, script.PendingBattle, script.CurrentPosition, random.CurrentState));
        }
        Reject(Guid.NewGuid(), null);
        script.Start("shared", "npc", 1);
        var first = script.PendingBattle!;
        Reject(first.Id, first.Session.Result); // genuinely unfinished lifecycle
        var foreign = Script(Fixture(), OriginalBattleRandom.FromState(0x12345678));
        foreign.Start("shared", "npc", 1);
        Win(foreign.PendingBattle!);
        Reject(first.Id, foreign.PendingBattle!.Session.Result);
        Win(first);
        Reject(Guid.NewGuid(), first.Session.Result);
        Reject(first.Id, null);
        Reject(first.Id, foreign.PendingBattle.Session.Result);
        Assert.Equal(100, owner.Roles[1].Hp);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        Assert.Equal((125, 35), (owner.Roles[1].Hp, owner.Roles[1].Mp));
        Reject(first.Id, first.Session.Result); // expired request
        Reject(script.PendingBattle!.Id, first.Session.Result); // stale receipt, current ID
        var second = script.PendingBattle!;
        Win(second);
        Assert.True(script.AcknowledgeBattle(second.Id, second.Session.Result));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal((137, 42), (owner.Roles[1].Hp, owner.Roles[1].Mp));
        Assert.Equal(60000, owner.Roles[5].Hp);
        Reject(second.Id, second.Session.Result); // duplicate after completion
    }

    [Fact]
    public void Shared_equipped_participant_commits_after_post_battle_script_and_rebuilds_effects_without_stacking()
    {
        int[] worn = [0, 0, 0, 170, 0, 0];
        int[] protect = [0, 0, 0, 0, 0, 0, 60000, 0, 0];
        var role = Role() with { Equipment = worn, Attack = 40, MagicPower = 12, Defense = 20, Dexterity = 100, FleeRate = 6 };
        var grid = Enumerable.Range(0, 6).Select(id => (IReadOnlyList<int>)(id == 1 ? worn : new int[6])).ToArray();
        var effects = Enumerable.Range(0, 6).Select(id => id == 1
            ? new BattleEquipmentEffect(10, 4, 20, 0, protect)
            : new BattleEquipmentEffect(0, 0, 0, 0, new int[9])).ToArray();
        var content = new TriggerBattleContent([role], [new(1, 100, 150, 40, 20, 100) { Equipment = worn }],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = new[] { new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1) { BattleEndScript = 5 } } },
            grid, [new(170, effects)], panelDeclaredRoles: [1]);
        var owner = new RoleLiveState([role, Role() with { RoleId = 5 }]);
        var historical = owner.Roles[1];
        var spectator = owner.Roles[5];
        var world = SharedWorld(owner, [1]);
        var vitals = world.PartyVitals[1];
        var fixture = Fixture();
        fixture.Index["source"]!["instructionCount"] = 7;
        fixture.Index["source"]!["byteLength"] = 56;
        Pad(fixture, 7);
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        fixture.Commands[5] = new JsonObject { ["label"] = "L0005", ["op"] = "showDialog", ["messageId"] = 61,
            ["descriptionLineWord"] = 0, ["next"] = "L0006", ["source"] = new JsonObject { ["index"] = 5, ["opcode"] = 65535, ["operands"] = new JsonArray(61, 0, 0) } };
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("settlement")])]);
        AssertEndRules(fixture, language, content, 5, 5);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), language, content, random, owner, world);
        var projection = script.BattleRoles!;
        script.Start("shared", "npc", 1);
        var first = script.PendingBattle!;
        Assert.Equal((50, 24, 120), (first.Session.Current.Players[0].Attack, first.Session.Current.Players[0].Defense, first.Session.Current.Players[0].Dexterity));
        first.Session.SelectAttack(0, 0);
        Assert.True(first.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, first.Session.Current.Phase);
        Assert.Null(first.Session.Result);
        Assert.NotNull(first.Session.EndScript());
        Assert.Same(historical, owner.Roles[1]);
        Assert.False(script.AcknowledgeBattle(first.Id, first.Session.Result));
        Receipt(first.Session, "battleEnd", 5, 0);
        PrivateDisplay(first.Session, 5, 0, 61);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
        Assert.Null(script.PendingDisplay);
        Assert.Same(historical, owner.Roles[1]);
        Assert.False(script.AcknowledgeBattle(first.Id, null));
        Receipt(first.Session, "display", 5, 0);
        Assert.Equal(ClassicBattlePhase.Won, first.Session.Result!.Outcome);
        // Fixed classic recovery and cleanup: persistent protect survives, no panel bonus becomes a base.
        Assert.Equal((125, 35), (first.Session.Role().Hp, first.Session.Role().Mp));
        Assert.Equal(protect, first.Session.Role().Statuses);
        Assert.Same(historical, owner.Roles[1]);
        Assert.Equal((100, 20), (vitals.Hp, vitals.Mp));
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), first.Session.Result));
        Assert.Same(historical, owner.Roles[1]);
        Assert.True(script.AcknowledgeBattle(first.Id, first.Session.Result));
        var settled = owner.Roles[1];
        Assert.Same(settled, projection[1]);
        Assert.Equal((1, 2, 125, 150, 35, 50, 0), (settled.RoleId, settled.Level, settled.Hp, settled.MaxHp, settled.Mp, settled.MaxMp, settled.CoveredByRoleId));
        Assert.Equal((40, 12, 20, 100, 6), (settled.Attack, settled.MagicPower, settled.Defense, settled.Dexterity, settled.FleeRate));
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), settled.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), settled.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), settled.HiddenExperience["health"]);
        Assert.All(settled.HiddenExperience.Where(x => x.Key is not ("attack" or "health")), x => Assert.Equal(new BattleExperienceSnapshot(7, 3, 0), x.Value));
        Assert.Equal(worn, settled.Equipment);
        Assert.Equal(new[] { 9 }.Concat(new int[31]), settled.Magics);
        Assert.Equal(protect, settled.Statuses);
        Assert.Throws<NotSupportedException>(() => ((IList<int>)settled.Statuses)[6] = 0);
        Assert.Equal((125, 35), (vitals.Hp, vitals.Mp));
        Assert.Same(spectator, owner.Roles[5]);
        Assert.Equal(new int[9], historical.Statuses);
        var second = script.PendingBattle!;
        Assert.Equal((125, 35), (second.Session.Role().Hp, second.Session.Role().Mp));
        Assert.Equal(protect, second.Session.Role().Statuses);
        Assert.Equal(worn, second.Session.Role().Equipment);
        Assert.Equal((50, 24, 120), (second.Session.Current.Players[0].Attack, second.Session.Current.Players[0].Defense, second.Session.Current.Players[0].Dexterity));
        Assert.False(script.AcknowledgeBattle(second.Id, first.Session.Result));
        Assert.Same(settled, owner.Roles[1]);
    }

    [Fact]
    public void Shared_Lost_commits_only_on_owned_receipt_before_world_revival_suffix()
    {
        var owner = new RoleLiveState([Role() with { Hp = 20 }, Role() with { RoleId = 5 }]);
        var initial = owner.Roles[1];
        var spectator = owner.Roles[5];
        var world = SharedWorld(owner, [1]);
        var vitals = world.PartyVitals[1];
        var fixture = Fixture();
        fixture.Commands[1] = Battle(1, loss: "L0002");
        fixture.Commands[2] = new JsonObject { ["label"] = "L0002", ["op"] = "revivePlayer", ["scope"] = 0,
            ["healthTenths"] = 5, ["next"] = "L0003", ["source"] = new JsonObject { ["index"] = 2, ["opcode"] = 0x22, ["operands"] = new JsonArray(0, 5, 0) } };
        fixture.Commands[3] = ChangeHpMp(3, -5);
        AssertStandardRules(Content(Role() with { Hp = 20 }, new(7, 0, 100, 0, 0, 0, 1)), lost: true);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), TriggerScriptSessionTests.Language(),
            Content(enemy: new(7, 0, 100, 0, 0, 0, 1)), random, owner, world);
        script.Start("shared", "npc", 1);
        var request = script.PendingBattle!;
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Null(request.Session.Result);
        Assert.Same(initial, owner.Roles[1]);
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Lost, request.Session.Result!.Outcome);
        Assert.Equal((0, 20), (request.Session.Role().Hp, request.Session.Role().Mp));
        Assert.Equal((20, 20), (vitals.Hp, vitals.Mp));
        Assert.Same(initial, owner.Roles[1]);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), request.Session.Result));
        Assert.Same(initial, owner.Roles[1]);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        // Lost must publish HP0 before the real suffix: revive 150*5/10=75, then -5 HP/MP.
        // If Lost never merged, revive would skip the old alive20 and the result would be15, not70.
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal((70, 15), (owner.Roles[1].Hp, owner.Roles[1].Mp));
        Assert.Equal((70, 15), (vitals.Hp, vitals.Mp));
        Assert.Equal((70, 15), (script.BattleRole!.Hp, script.BattleRole.Mp));
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), owner.Roles[1].PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), owner.Roles[1].HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), owner.Roles[1].HiddenExperience["health"]);
        Assert.Equal(0, request.Session.Result.ExperienceGranted);
        Assert.Equal(0, request.Session.Result.CashGranted);
        Assert.Same(spectator, owner.Roles[5]);
        var settled = owner.Roles[1];
        uint draws = random.CurrentState;
        Assert.False(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Same(settled, owner.Roles[1]);
        Assert.Equal(draws, random.CurrentState);
        Assert.Equal(20, initial.Hp);
    }

    [Fact]
    public void Shared_cash_victory_settles_once_before_enemy_scripts_and_owned_completion_never_regrants()
    {
        // battle.c:1054,1334-1337: cash precedes every enemy-end script, even with zero exp.
        var fixture = Fixture();
        fixture.Index["source"]!["instructionCount"] = 14;
        fixture.Index["source"]!["byteLength"] = 112;
        Pad(fixture, 14);
        for (int i = 5; i < 14; i++)
        {
            fixture.Commands[i]!["label"] = $"L{i:X4}";
            fixture.Commands[i]!["next"] = i == 13 ? null : $"L{i + 1:X4}";
        }
        fixture.Commands[2] = CashChange(2, -1);
        fixture.Commands[3] = Battle(3, team: 19);
        fixture.Commands[4] = End(4);
        fixture.Commands[8] = CashChange(8, -28);
        fixture.Commands[9] = JsonNode.Parse("""
          {"label":"L0009","op":"showDialog","messageId":61,"descriptionLineWord":0,"next":"L000A","source":{"index":9,"opcode":65535,"operands":[61,0,0]}}
          """);
        fixture.Commands[10] = End(10);
        fixture.Commands[11] = CashChange(11, 1);
        fixture.Commands[12] = End(12);
        var content = new TriggerBattleContent([Role()], [new(1, 100, 150, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> {
                [18] = new[] { new ClassicBattleEnemy(7, 0, 1, 0, 0, 0, 1) { Cash = 7, BattleEndScript = 8 },
                    new ClassicBattleEnemy(8, 0, 1, 0, 0, 0, 1) { Cash = 11, BattleEndScript = 11 } },
                [19] = new[] { new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1) { Cash = 5 } }
            });
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("After victory")])]);
        AssertCashRules(fixture, language, content);
        var cash = new CashLiveState(10);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = TriggerScriptSession.ForSharedRoles(fixture.Load(), language, content,
            random, new RoleLiveState([Role()]), cashLiveState: cash);
        Assert.Equal(new[] { 18, 19 }, script.GetCurrentEntryRequirements("shared", "npc", 28).BattleTeamIds);
        TriggerScriptSession.ValidateEntry(fixture.Load(), language, content, "shared", "npc", cashLiveState: cash);
        Assert.Equal(10u, cash.Cash);
        Assert.Equal(0x12345678u, random.CurrentState);
        script.Start("shared", "npc", 28);
        var first = script.PendingBattle!;
        Assert.False(script.AcknowledgeBattle(first.Id, null));
        Assert.Equal(10u, cash.Cash);
        var isolatedCash = new CashLiveState(100);
        using var foreignRandom = OriginalBattleRandom.FromState(0x12345678);
        var foreign = new TriggerScriptSession(Fixture().Load(), TriggerScriptSessionTests.Language(),
            Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { Cash = 7 }), foreignRandom, cashLiveState: isolatedCash);
        foreign.Start("shared", "npc", 28);
        var foreignRequest = foreign.PendingBattle!;
        Win(foreignRequest);
        Assert.Equal(107u, foreignRequest.Session.State.Cash);
        Assert.Equal(100u, isolatedCash.Cash);
        Assert.False(script.AcknowledgeBattle(first.Id, foreignRequest.Session.Result));
        Assert.Equal(10u, cash.Cash);
        first.Session.SelectAttack(0, 0);
        for (int i = 0; i < 8 && first.Session.Current.Phase == ClassicBattlePhase.Resolving; i++)
        {
            Assert.True(first.Session.Advance());
            first.Session.AcknowledgeRoundBoundary();
        }
        Assert.Equal(ClassicBattlePhase.Selecting, first.Session.Current.Phase);
        Assert.Equal(10u, cash.Cash);
        Assert.Equal(10u, first.Session.State.Cash); // a partial KO has not granted the full reward
        first.Session.SelectAttack(0, 1);
        Assert.True(first.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, first.Session.Current.Phase);
        Assert.Equal(18, first.Session.Settlement!.CashGranted);
        Assert.Equal(0, first.Session.Settlement.ExperienceGranted);
        Assert.Null(first.Session.Result);
        Assert.Equal(28u, first.Session.State.Cash);
        Assert.Equal(10u, cash.Cash); // reward is available to private scripts before the shared merge
        Assert.True(foreign.AcknowledgeBattle(foreignRequest.Id, foreignRequest.Session.Result));
        Assert.Equal(107u, isolatedCash.Cash);
        Assert.False(first.Session.Advance());
        Assert.Equal(28u, first.Session.State.Cash);
        Assert.Equal(10u, cash.Cash);
        Assert.False(script.AcknowledgeBattle(first.Id, null));
        Receipt(first.Session, "battleEnd", 8, 0);
        PrivateDisplay(first.Session, 9, 0, 61);
        Assert.Equal(0u, first.Session.State.Cash);
        Assert.Equal(10u, cash.Cash);
        Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
        Assert.Null(script.PendingDisplay);
        Assert.False(script.AcknowledgeBattle(first.Id, foreignRequest.Session.Result));
        Receipt(first.Session, "display", 9, 0);
        Assert.Equal(0u, first.Session.State.Cash);
        Assert.Equal(10u, cash.Cash);
        Assert.Equal(11, first.Session.EndScript()!.ScriptAddress);
        Receipt(first.Session, "battleEnd", 11, 1);
        Assert.Equal(1u, first.Session.State.Cash);
        Assert.Equal(1, first.Session.State.Script.LastCaller);
        Assert.Equal(10u, cash.Cash);
        var receipt = first.Session.Result!;
        Assert.Equal(18, receipt.CashGranted);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), receipt));
        Assert.False(script.AcknowledgeBattle(first.Id, foreignRequest.Session.Result));
        Assert.Equal(10u, cash.Cash);
        Assert.Equal(0x12345678u, random.CurrentState);
        Assert.True(script.AcknowledgeBattle(first.Id, receipt));
        Assert.True(script.ScriptSuccess);
        Assert.Equal(0u, cash.Cash); // merge private1, run the real outer debit1, start team19
        var second = script.PendingBattle!;
        Assert.NotEqual(first.Id, second.Id);
        Assert.NotSame(first.Session, second.Session);
        Assert.Equal(1, second.Setup.State.Script.LastCaller);
        Assert.False(script.AcknowledgeBattle(first.Id, receipt));
        Assert.False(script.AcknowledgeBattle(second.Id, receipt));
        Assert.Equal(0u, cash.Cash);
        Win(second);
        Assert.Equal(5u, second.Session.State.Cash);
        Assert.Equal(0u, cash.Cash);
        Assert.Equal(5, second.Session.Result!.CashGranted);
        Assert.False(second.Session.Advance());
        Assert.True(script.AcknowledgeBattle(second.Id, second.Session.Result));
        Assert.False(script.AcknowledgeBattle(second.Id, second.Session.Result));
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(5u, cash.Cash);
        Assert.Equal(107u, isolatedCash.Cash);
        foreach (var (initial, expected) in new (uint, uint)[] { (10, 17), (4294967292, 3) })
        {
            var owner = new CashLiveState(initial);
            using var stream = OriginalBattleRandom.FromState(0x12345678);
            var call = new TriggerScriptSession(Fixture().Load(), TriggerScriptSessionTests.Language(),
                Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { Cash = 7 }), stream, cashLiveState: owner);
            call.Start("shared", "npc", 28);
            var request = call.PendingBattle!;
            Win(request);
            Assert.Equal(expected, request.Session.State.Cash);
            Assert.Equal(initial, owner.Cash);
            Assert.True(call.AcknowledgeBattle(request.Id, request.Session.Result));
            Assert.False(call.AcknowledgeBattle(request.Id, request.Session.Result));
            Assert.Equal(expected, owner.Cash);
        }
        using var legacyRandom = OriginalBattleRandom.FromState(0x12345678);
        var legacy = Script(Fixture(), legacyRandom, Content(enemy: new(7, 0, 43, 0, 0, 0, 1) { Cash = 7 }));
        legacy.Start("shared", "npc", 28);
        var legacyRequest = legacy.PendingBattle!;
        Win(legacyRequest);
        Assert.Null(legacy.CashLiveState);
        Assert.Equal(7, legacyRequest.Session.Result!.CashGranted);
        Assert.True(legacy.AcknowledgeBattle(legacyRequest.Id, legacyRequest.Session.Result));
        var lostCash = new CashLiveState(100);
        using var lostRandom = OriginalBattleRandom.FromState(0x12345678);
        var lost = new TriggerScriptSession(Fixture().Load(), TriggerScriptSessionTests.Language(),
            Content(role: Role() with { Hp = 20 }, enemy: new(7, 0, 100, 0, 0, 0, 1) { Cash = 99 }),
            lostRandom, cashLiveState: lostCash);
        lost.Start("shared", "npc", 28);
        var loss = lost.PendingBattle!;
        loss.Session.SelectAttack(0, 0);
        Assert.True(loss.Session.Advance());
        Assert.True(loss.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Lost, loss.Session.Result!.Outcome);
        Assert.Null(loss.Session.Settlement);
        Assert.Equal(0, loss.Session.Result.CashGranted);
        Assert.Equal(100u, lostCash.Cash);
        Assert.True(lost.AcknowledgeBattle(loss.Id, loss.Session.Result));
        Assert.False(lost.AcknowledgeBattle(loss.Id, loss.Session.Result));
        Assert.Equal(100u, lostCash.Cash);
        fixture.Commands[8] = JsonNode.Parse("""
          {"label":"L0008","op":"raw","next":"L0009","source":{"index":8,"opcode":134,"operands":[0,65535,8]}}
          """);
        using var preflightRandom = OriginalBattleRandom.FromState(0x12345678);
        var rejected = new TriggerScriptSession(fixture.Load(), language, content, preflightRandom, cashLiveState: cash);
        var error = Assert.Throws<InvalidDataException>(() => rejected.Start("shared", "npc", 28));
        Assert.Contains("shared.json#L0008 @0008", error.Message);
        Assert.Contains("'raw'", error.Message);
        Assert.Equal(Guid.Empty, rejected.CallId);
        Assert.Null(rejected.PendingBattle);
        Assert.Equal(0x12345678u, preflightRandom.CurrentState);
        Assert.Equal(5u, cash.Cash);
        static JsonObject CashChange(int address, int amount) => new()
        {
            ["label"] = $"L{address:X4}", ["op"] = "changeCash", ["amount"] = amount, ["to"] = "L0000",
            ["next"] = $"L{address + 1:X4}",
            ["source"] = new JsonObject { ["index"] = address, ["opcode"] = 0x1e, ["operands"] = new JsonArray(123, 0, 0) }
        };
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Typed_content_accepts_one_to_five_complete_slots_and_freezes_the_team(int count)
    {
        var enemies = Enumerable.Repeat(new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1), count).ToArray();
        var content = SlotContent(enemies);
        var frozen = content.EnemyTeams[18];
        enemies[count - 1] = enemies[count - 1] with { Hp = 1 };
        Assert.Equal(count, frozen.Count);
        Assert.All(frozen, e => Assert.Equal((7, 43), (e.Id, e.Hp)));
        Assert.Throws<NotSupportedException>(() => ((IList<ClassicBattleEnemy>)frozen).Clear());
        TriggerScriptSession.ValidateEntry(Fixture().Load(), TriggerScriptSessionTests.Language(), content, "shared", "npc");
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("six")]
    [InlineData("null-team")]
    [InlineData("null-slot4")]
    public void Typed_content_rejects_missing_or_excess_slots_with_the_team_identity(string fault)
    {
        var enemies = Enumerable.Repeat(new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1), fault == "six" ? 6 : 5).ToArray();
        if (fault == "null-slot4") enemies[4] = null!;
        var error = Assert.Throws<InvalidDataException>(() => SlotContent(
            fault == "empty" ? [] : fault == "null-team" ? null! : enemies));
        Assert.Contains("Battle team 18 requires one to five nonnull enemy slots.", error.Message);
    }

    [Fact]
    public void Five_slots_flow_through_trigger_real_lifecycle_all_end_scripts_and_owned_settlement_continuation()
    {
        // Fixed classic fixture: hit43; P speed100 precedes E speed18.
        // Targets4,0,1,2,3 kill one per round. Surviving enemies hit20 each:
        // 4+3+2+1 = 10 hits, rawHP300->100; Won recovers (350-100)/2 =>225, MP20->35.
        // RNG per round: livingEnemies+1 queue floats, four player draws, five per enemy hit.
        // Totals30,24,18,12,6 =90; zero rewards cross no growth thresholds or stat draws.
        int[][] statuses = Enumerable.Range(0, 5).Select(_ => new int[9]).ToArray();
        int[][] poisons = Enumerable.Range(0, 5).Select(_ => new int[1]).ToArray();
        var enemies = Enumerable.Range(0, 5).Select(i => new ClassicBattleEnemy(7, 0, 43, 0, 0, 0, 1)
            { Statuses = statuses[i], Poisons = poisons[i], BattleEndScript = 5 }).ToArray();
        var teams = new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = enemies };
        var role = Role() with { Hp = 300, MaxHp = 350 };
        var content = new TriggerBattleContent([role], [new(1, 300, 350, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() }, teams);
        for (int i = 0; i < 5; i++)
        {
            statuses[i][0] = poisons[i][0] = 1;
            enemies[i] = enemies[i] with { Hp = 1, BattleEndScript = 0 };
        }
        teams.Clear();
        Assert.All(content.EnemyTeams[18], e =>
        {
            Assert.Equal((7, 43, 5), (e.Id, e.Hp, e.BattleEndScript));
            Assert.All(e.Statuses, value => Assert.Equal(0, value));
            Assert.Equal(new[] { 0 }, e.Poisons);
        });
        var fixture = Fixture();
        fixture.Index["source"]!["instructionCount"] = 7;
        fixture.Index["source"]!["byteLength"] = 56;
        Pad(fixture, 7);
        fixture.Commands[2] = Battle(2);
        fixture.Commands[3] = End(3);
        fixture.Commands[5] = new JsonObject { ["label"] = "L0005", ["op"] = "showDialog", ["messageId"] = 61,
            ["descriptionLineWord"] = 0, ["next"] = "L0006",
            ["source"] = new JsonObject { ["index"] = 5, ["opcode"] = 65535, ["operands"] = new JsonArray(61, 0, 0) } };
        var language = new DialogueLanguagePackage("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("slot end")])]);
        AssertFiveSlotRules(fixture, language, content);
        using var random = OriginalBattleRandom.FromState(0x12345678);
        var script = new TriggerScriptSession(fixture.Load(), language, content, random);
        TriggerScriptSession.ValidateEntry(fixture.Load(), language, content, "shared", "npc");
        var initialRole = script.BattleRole!;
        Assert.Equal(0x12345678u, random.CurrentState);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        var initialCombat = request.Session.Current;
        Assert.Equal(new[] { 0, 1, 2, 3, 4 }, initialCombat.Enemies.Select(e => e.Slot));
        Assert.All(initialCombat.Enemies, e => Assert.Equal((7, 43), (e.Id, e.Hp)));
        Assert.False(script.AcknowledgeBattle(request.Id, null));
        int[] targets = [4, 0, 1, 2, 3];
        int[][] expectedHp = [[43, 43, 43, 43, 0], [0, 43, 43, 43, 0], [0, 0, 43, 43, 0], [0, 0, 0, 43, 0], [0, 0, 0, 0, 0]];
        for (int round = 0; round < 5; round++)
        {
            var session = request.Session;
            session.SelectAttack(0, targets[round]);
            Assert.True(session.Advance());
            Assert.Equal(targets[round], session.Current.LastAction!.TargetIndex);
            Assert.Equal(expectedHp[round], session.Current.Enemies.Select(e => e.Hp));
            if (round < 4)
                for (int remaining = 0; remaining < 5 - round; remaining++) Assert.True(session.Advance());
            session.AcknowledgeRoundBoundary();
            Assert.Equal(round == 4 ? ClassicBattlePhase.Won : ClassicBattlePhase.Selecting, session.Current.Phase);
            Assert.Null(session.Result);
            Assert.Same(initialRole, script.BattleRole);
            Assert.False(script.AcknowledgeBattle(request.Id, session.Result));
            Assert.Equal(0x12345678u, random.CurrentState);
        }
        int rawHp = request.Session.Current.PlayerHp;
        Assert.All(initialCombat.Enemies, e => Assert.Equal(43, e.Hp));
        Assert.Equal(300, initialCombat.PlayerHp);
        for (int slot = 0; slot < 5; slot++)
        {
            Assert.Equal(new ClassicBattleEndScript(slot, 7, 5), request.Session.EndScript());
            Receipt(request.Session, "battleEnd", 5, slot);
            PrivateDisplay(request.Session, 5, slot, 61);
            Assert.Equal(TriggerScriptPhase.WaitingForBattle, script.Phase);
            Assert.Equal(28, script.Caller);
            Assert.Null(script.PendingDisplay);
            Assert.Null(request.Session.Result);
            Assert.False(script.AcknowledgeBattle(request.Id, null));
            Receipt(request.Session, "display", 5, slot);
            Assert.Equal(28, script.Caller);
        }
        var receipt = Assert.IsType<BattleResult>(request.Session.Result);
        Assert.Equal(ClassicBattlePhase.Won, receipt.Outcome);
        Assert.Equal(4, receipt.State.Script.LastCaller);
        Assert.False(request.Session.Result is null);
        Assert.Equal((rawHp + (350 - rawHp) / 2, 35), (request.Session.Role().Hp, request.Session.Role().Mp));
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 5), request.Session.Role().HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, request.Session.Current.Counts.Health), request.Session.Role().HiddenExperience["health"]);
        var settled = request.Session.Current;
        Assert.False(request.Session.Advance());
        Assert.Same(settled, request.Session.Current);
        Assert.Same(receipt, request.Session.Result);
        Assert.False(script.AcknowledgeBattle(Guid.NewGuid(), receipt));
        Assert.Same(initialRole, script.BattleRole);
        Assert.True(script.AcknowledgeBattle(request.Id, receipt));
        var next = script.PendingBattle!;
        Assert.NotEqual(request.Id, next.Id);
        Assert.NotSame(request.Session, next.Session);
        Assert.Equal(4, next.Setup.State.Script.LastCaller);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), script.CurrentPosition);
        Assert.Equal(1, script.ReturnEntry);
        Assert.Equal(28, script.Caller);
        Assert.Equal((request.Session.Role().Hp, 35), (next.Session.Role().Hp, next.Session.Role().Mp));
        Assert.All(next.Session.Current.Enemies, e => Assert.Equal((7, 43), (e.Id, e.Hp)));
        Assert.All(request.Session.Current.Enemies, e => Assert.Equal(0, e.Hp));
        Assert.All(initialCombat.Enemies, e => Assert.Equal(43, e.Hp));
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, receipt));
        AssertInert(script, random, () => script.AcknowledgeBattle(next.Id, receipt));
        Assert.Equal(300, initialRole.Hp);
        Assert.Equal(300, content.InitialRole.Hp);
    }

    [Fact]
    public void Escaped_battle_receipt_resumes_the_flee_branch_and_rejects_stale_duplicates()
    {
        // script.c 0x0007: kBattleResultFleed jumps operand[2] (the authored flee target); the
        // duplicate and foreign receipts never re-run the branch, and no victory growth applies.
        var fixture = Fixture();
        fixture.Commands[1] = Battle(1, boss: false, flee: "L0004");
        // The victory continuation (next L0002) parks on the merged 61..62 display; only the
        // flee branch enters at the trailing end-keep row, so the call completes with no display.
        AssertStandardRules(Content(), flee: true);
        // Arithmetic input selection only: the third LCG state is 0x80000000, hence draw0.
        // The formal runtime path must still be verified by the sole writer.
        using var random = OriginalBattleRandom.FromState(0xEF6DC5FB);
        var script = Script(fixture, random);
        script.Start("shared", "npc", 28);
        var request = script.PendingBattle!;
        Assert.False(request.IsBoss);
        Assert.Equal(4, request.FleeAddress);
        Assert.Equal(4, request.LossAddress);
        Assert.Equal(2, request.NextAddress);
        request.Session.SelectFlee(0);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Escaped, request.Session.Result!.Outcome);
        Assert.True(script.AcknowledgeBattle(request.Id, request.Session.Result));
        Assert.Null(script.PendingBattle);
        // script.c 0x0007: the Fleed receipt jumped operand[2] (L0004, end keep), so the whole
        // call completes without any display; a misrouted Escaped->next would instead park on
        // the WaitingForDisplay dialogue that starts at message 61.
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Null(script.PendingDisplay);
        // Complete() keeps the end-keep command's own position (no reset to CommandAt(0)).
        Assert.Equal(new TriggerPosition("shared", "L0004", 4), script.CurrentPosition);
        AssertInert(script, random, () => script.AcknowledgeBattle(request.Id, request.Session.Result));
        AssertInert(script, random, () => script.AcknowledgeBattle(Guid.NewGuid(), request.Session.Result));
        Assert.Equal(100, script.BattleRole!.Hp);
        Assert.Equal(0, script.BattleRole.HiddenExperience["flee"].Count);
        Assert.Equal(request.Session.Result!.RandomState, random.CurrentState);
    }

    // Precision companions own Classic rules through the same public binding as production.
    // Formal entry/owned continuation remains in the associated original test method.
    private static void AssertStandardRules(TriggerBattleContent content, bool lost = false, bool twoWins = false, bool flee = false)
    {
        var random = new BindingRandom();
        var (_, battle) = BattleScriptRuleFixture.Create(Fixture().Load(), TriggerScriptSessionTests.Language(),
            content, random, isBossBattle: !flee);
        Assert.Equal(0, random.Draws);
        if (flee)
        {
            battle.SelectFlee(0);
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(ClassicBattlePhase.Escaped, battle.Completion!.Outcome);
            Assert.Equal(new ClassicBattleFleeAttempt(1, 0, 1, 0, 24, 0, true), battle.Current.Combat.LastFleeAttempt);
            Assert.Equal(100, battle.Current.Role.Hp);
            Assert.Equal(0, battle.Current.Role.HiddenExperience["flee"].Count);
            Assert.Equal(3, random.Draws);
            return;
        }
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        if (lost)
        {
            Assert.Null(battle.Completion);
            Assert.Equal(1, battle.Current.Role.HiddenExperience["attack"].Count);
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(ClassicBattlePhase.Lost, battle.Completion!.Outcome);
            Assert.Equal(20, battle.Current.Combat.LastAction!.Damage);
            Assert.Equal((0, 20), (battle.Current.Role.Hp, battle.Current.Role.Mp));
            Assert.Equal(11, random.Draws);
        }
        else
        {
            Assert.Equal(ClassicBattlePhase.Won, battle.Completion!.Outcome);
            Assert.Equal(43, battle.Current.Combat.LastAction!.Damage);
            Assert.False(battle.Current.Combat.LastAction.Critical);
            Assert.Equal(content.InitialRole.Hp, battle.Current.Combat.PlayerHp);
            Assert.Equal((content.InitialRole.Hp + (content.InitialRole.MaxHp - content.InitialRole.Hp) / 2,
                content.InitialRole.Mp + (content.InitialRole.MaxMp - content.InitialRole.Mp) / 2),
                (battle.Current.Role.Hp, battle.Current.Role.Mp));
            Assert.Equal(6, random.Draws);
        }
        Assert.Equal(new BattleExperienceSnapshot(5, 2, 17), battle.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 1), battle.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), battle.Current.Role.HiddenExperience["health"]);
        if (twoWins)
        {
            Assert.Equal((125, 35), (battle.Current.Role.Hp, battle.Current.Role.Mp));
            var nextContent = Content(battle.Current.Role);
            var (_, next) = BattleScriptRuleFixture.Create(Fixture().Load(), TriggerScriptSessionTests.Language(),
                nextContent, random, isBossBattle: true);
            Assert.Equal(0, next.Current.Role.HiddenExperience["attack"].Count);
            next.SelectAttack(0, 0);
            Assert.True(next.ResolveNextAction());
            Assert.Equal((137, 42), (next.Current.Role.Hp, next.Current.Role.Mp));
            Assert.Equal(12, random.Draws);
        }
    }

    private static void AssertGrowthRules(TriggerBattleContent content)
    {
        var (_, battle) = BattleScriptRuleFixture.Create(Fixture().Load(), TriggerScriptSessionTests.Language(),
            content, new BindingRandom(), isBossBattle: true);
        battle.SelectAttack(0, 0);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal((44, 16, 22, 102, 8), (battle.Current.Role.Attack, battle.Current.Role.MagicPower,
            battle.Current.Role.Defense, battle.Current.Role.Dexterity, battle.Current.Role.FleeRate));
        Assert.Equal((3, 161, 161, 59, 59), (battle.Current.Role.Level, battle.Current.Role.Hp,
            battle.Current.Role.MaxHp, battle.Current.Role.Mp, battle.Current.Role.MaxMp));
        Assert.Equal(new BattleExperienceSnapshot(25, 3, 17), battle.Current.Role.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(87, 3, 1), battle.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(67, 4, 2), battle.Current.Role.HiddenExperience["health"]);
    }

    private static void AssertSixRoleGrowthRules(TriggerBattleContent content, IReadOnlyList<BattleRoleSnapshot> currentRoles)
    {
        var current = currentRoles.ToDictionary(role => role.RoleId);
        var players = content.Players.Select(player => player with
            { Hp = current[player.RoleId].Hp, MaxHp = current[player.RoleId].MaxHp }).ToArray();
        var numericalContent = new TriggerBattleContent(content.Players.Select(player => current[player.RoleId]).ToArray(),
            players, content.GrowthByRole, content.EnemyTeams, panelDeclaredRoles: [1, 4]);
        var (_, battle) = BattleScriptRuleFixture.Create(Fixture().Load(), TriggerScriptSessionTests.Language(),
            numericalContent, new BindingRandom(), isBossBattle: true);
        battle.SelectAttack(0, 0);
        battle.SelectAttack(1, 0);
        Assert.True(battle.ResolveNextAction());
        var grown = battle.Current.Roles[4];
        Assert.Equal((3, 161, 161, 59, 59), (grown.Level, grown.Hp, grown.MaxHp, grown.Mp, grown.MaxMp));
        Assert.Equal(new BattleExperienceSnapshot(25, 3, 17), grown.PrimaryExperience);
        Assert.Equal(new BattleExperienceSnapshot(87, 3, 1), grown.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(67, 4, 2), grown.HiddenExperience["health"]);
        Assert.Equal((44, 16, 22, 122, 8), (grown.Attack, grown.MagicPower, grown.Defense, grown.Dexterity, grown.FleeRate));
        Assert.Equal(new[] { 9, 10 }, grown.Magics.Take(2));
        Assert.Equal(new int[6], grown.Equipment);
        Assert.Equal(new int[9], grown.Statuses);
        Assert.Equal(0, grown.CoveredByRoleId);
    }

    private static void AssertEndRules(EventFixture fixture, DialogueLanguagePackage language, TriggerBattleContent content,
        int endEntry, int displayEntry)
    {
        var rule = BattleScriptRuleFixture.Create(fixture.Load(), language, content, new BindingRandom(), isBossBattle: true);
        rule.Battle.SelectAttack(0, 0);
        Assert.True(rule.Battle.ResolveNextAction());
        Assert.Equal(new ClassicBattleEndScript(0, 7, endEntry), rule.Battle.PendingBattleEndScript);
        int hp = rule.Battle.Current.Role.Hp;
        rule.Script.StartBattleEndScript();
        Assert.Equal(new ClassicBattleEndScript(0, 7, endEntry), rule.Script.RunningBattleEndScript);
        Assert.Equal(0, rule.Script.Caller);
        Assert.Equal(TriggerScriptPhase.WaitingForDisplay, rule.Script.Phase);
        Assert.Equal(displayEntry, Assert.Single(rule.Script.PendingDisplay!.MessageReferences.Take(1)).Position.SourceAddress);
        FinishDisplay(rule.Script);
        Assert.Null(rule.Battle.PendingBattleEndScript);
        Assert.Null(rule.Script.RunningBattleEndScript);
        Assert.Equal(ClassicBattlePhase.Won, rule.Battle.Completion!.Outcome);
        Assert.Equal(hp + (150 - hp) / 2, rule.Battle.Current.Role.Hp);
        Assert.Equal(35, rule.Battle.Current.Role.Mp);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 2), rule.Battle.Current.Role.HiddenExperience["health"]);
    }

    private static void AssertCashRules(EventFixture fixture, DialogueLanguagePackage language, TriggerBattleContent content)
    {
        // Existing public Classic API supplies the private cash owner; ForBattleScript supplies
        // exactly the production script binding. There is no world or second battle engine.
        var random = new BindingRandom();
        var roles = new RoleLiveState(content.InitialRoles.Values.ToArray());
        var equipment = BattleEquipmentState.Initialize(content);
        var cash = new CashLiveState(10);
        var party = content.Players.Select(player => player.RoleId).ToArray();
        var context = new BattleScriptContext(new(party, party[0], roles.Roles.Values.ToArray(), equipment.Capture(),
            party.Select(role => new BattlePoisonRow(role, Enumerable.Repeat(new PoisonSlot(0, 0), 16).ToArray())).ToArray(),
            null, cash.Cash, [], [], new(0, 0, false, 28, 28)));
        var battle = ClassicBattleLifecycleSession.CreateWithCombatScripts(content.InitialRoles.Values.ToArray(), content.Players,
            content.EnemyTeams[18], content.GrowthByRole, random, equipment,
            runEnemyBattleEndScripts: true, isBossBattle: true, cashLiveState: cash);
        var script = TriggerScriptSession.ForBattleScript(fixture.Load(), language, content, random, roles, context,
            28, 28, battle, cash: cash, equipment: equipment);
        battle.SelectAttack(0, 0);
        for (int i = 0; i < 8 && battle.Current.Combat.Phase == ClassicBattlePhase.Resolving; i++)
            Assert.True(battle.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Selecting, battle.Current.Combat.Phase);
        Assert.Equal(10u, cash.Cash);
        battle.SelectAttack(0, 1);
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(18, battle.VictorySettlement!.CashGranted);
        Assert.Equal(0, battle.VictorySettlement.ExperienceGranted);
        Assert.Equal(28u, cash.Cash);
        Assert.Null(battle.Completion);
        script.StartBattleEndScript();
        Assert.Equal(0u, cash.Cash);
        Assert.Throws<InvalidOperationException>(script.StartBattleEndScript);
        var display = script.PendingDisplay!;
        Assert.False(script.AcknowledgeDisplay(display.Id));
        FinishDisplay(script);
        Assert.False(script.AcknowledgeDisplay(display.Id));
        Assert.Equal(0u, cash.Cash);
        Assert.Equal(11, battle.PendingBattleEndScript!.ScriptAddress);
        script.StartBattleEndScript();
        Assert.Equal(1u, cash.Cash);
        Assert.Equal(18, battle.Completion!.CashGranted);
    }

    private static void AssertFiveSlotRules(EventFixture fixture, DialogueLanguagePackage language, TriggerBattleContent content)
    {
        var random = new BindingRandom();
        var rule = BattleScriptRuleFixture.Create(fixture.Load(), language, content, random, isBossBattle: true);
        var battle = rule.Battle;
        var initial = battle.Current.Combat;
        int[] targets = [4, 0, 1, 2, 3];
        int[][] hp = [[43, 43, 43, 43, 0], [0, 43, 43, 43, 0], [0, 0, 43, 43, 0], [0, 0, 0, 43, 0], [0, 0, 0, 0, 0]];
        int[] draws = [30, 54, 72, 84, 90];
        for (int round = 0; round < 5; round++)
        {
            battle.SelectAttack(0, targets[round]);
            Assert.True(battle.ResolveNextAction());
            Assert.Equal(targets[round], battle.Current.Combat.LastAction!.TargetIndex);
            Assert.Equal(43, battle.Current.Combat.LastAction.Damage);
            Assert.Equal(hp[round], battle.Current.Combat.Enemies.Select(enemy => enemy.Hp));
            if (round < 4)
                for (int remaining = 0; remaining < 5 - round; remaining++) Assert.True(battle.ResolveNextAction());
            Assert.Equal(round == 4 ? ClassicBattlePhase.Won : ClassicBattlePhase.Selecting, battle.Current.Combat.Phase);
            Assert.Equal(draws[round], random.Draws);
            Assert.Null(battle.Completion);
        }
        Assert.Equal(100, battle.Current.Combat.PlayerHp);
        Assert.Equal(300, initial.PlayerHp);
        Assert.All(initial.Enemies, enemy => Assert.Equal(43, enemy.Hp));
        for (int slot = 0; slot < 5; slot++)
        {
            Assert.Equal(new ClassicBattleEndScript(slot, 7, 5), battle.PendingBattleEndScript);
            rule.Script.StartBattleEndScript();
            Assert.Equal(slot, rule.Script.Caller);
            Assert.Null(battle.Completion);
            FinishDisplay(rule.Script);
            Assert.Equal(28, rule.Script.Caller);
        }
        Assert.Equal(ClassicBattlePhase.Won, battle.Completion!.Outcome);
        Assert.Equal((225, 35), (battle.Current.Role.Hp, battle.Current.Role.Mp));
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 5), battle.Current.Role.HiddenExperience["attack"]);
        Assert.Equal(new BattleExperienceSnapshot(7, 3, 10), battle.Current.Role.HiddenExperience["health"]);
        Assert.Equal(90, random.Draws);
        Assert.False(battle.ResolveNextAction());
    }

    private static BattlePause PrivatePause(BattleSession session, string kind, int entry, int caller)
    {
        var pause = Assert.IsType<BattlePause>(session.PendingPause);
        Assert.Equal((kind, entry, (int?)caller), (pause.Kind, pause.ScriptAddress, pause.Caller));
        Assert.Null(session.Result);
        return pause;
    }
    private static BattleDialoguePresentation PrivateDisplay(BattleSession session, int entry, int caller, int message)
    {
        var pause = PrivatePause(session, "display", entry, caller);
        var display = Assert.IsType<BattleDialoguePresentation>(pause.Dialogue);
        Assert.Equal(message, display.Content.StartMessageId);
        Assert.Equal(caller, session.State.Script.Caller);
        return display;
    }
    private static void Receipt(BattleSession session, string kind, int entry, int caller)
    {
        var pause = PrivatePause(session, kind, entry, caller);
        string state = BattleSetupJson.Serialize(session.Setup with { State = session.State });
        string combat = System.Text.Json.JsonSerializer.Serialize(session.Current);
        Assert.False(session.Acknowledge(pause.Sequence + 1));
        Assert.Same(pause, session.PendingPause);
        Assert.Equal(state, BattleSetupJson.Serialize(session.Setup with { State = session.State }));
        Assert.Equal(combat, System.Text.Json.JsonSerializer.Serialize(session.Current));
        Assert.True(session.Acknowledge(pause.Sequence));
        Assert.False(session.Acknowledge(pause.Sequence));
    }

    private static TriggerBattleContent SlotContent(IReadOnlyList<ClassicBattleEnemy> enemies)
        => new([Role()], [new(1, 100, 150, 40, 20, 100)],
            new Dictionary<int, ClassicBattleGrowthData> { [1] = Growth() },
            new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = enemies });

    private static DynamicEventWorld SharedWorld(RoleLiveState owner, IReadOnlyList<int>? party = null)
    {
        var rules = new StaticSceneRules(new SceneMap(2, new uint[16384], [new SceneFrame(0, 32, 15)]), []);
        var leader = new StaticLeader(320, 320, 0, 0, 0, 3,
            new SceneSprite(17, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 20, 30))));
        return party is null ? DynamicEventWorld.ForHost(rules, leader, 2, 0, 0, owner)
            : DynamicEventWorld.ForHost(rules, leader, 2, 0, 0, owner, party);
    }

    private static JsonObject ChangeHpMp(int address, int amount) => new()
    {
        ["label"] = $"L{address:X4}", ["op"] = "changeHpMp", ["scope"] = 0, ["amount"] = amount,
        ["next"] = $"L{address + 1:X4}",
        ["source"] = new JsonObject { ["index"] = address, ["opcode"] = 0x1d, ["operands"] = new JsonArray(0, 0, 0) }
    };

    private static void AssertInert(TriggerScriptSession script, BindingRandom random, Func<bool> acknowledge)
    {
        var before = (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.Draws);
        Assert.False(acknowledge());
        Assert.Equal(before, (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.Draws));
    }
    private static void AssertInert(TriggerScriptSession script, OriginalBattleRandom random, Func<bool> acknowledge)
    {
        var before = (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.CurrentState);
        Assert.False(acknowledge());
        Assert.Equal(before, (script.Phase, script.Caller, script.ReturnEntry, script.CurrentPosition, script.Context,
            script.PendingDisplay, script.PendingBattle, script.BattleRole, random.CurrentState));
    }
    private static void Win(TriggerBattleRequest request)
    {
        request.Session.SelectAttack(0, 0);
        Assert.True(request.Session.Advance());
        Assert.Equal(ClassicBattlePhase.Won, request.Session.Result!.Outcome);
    }
    private static void FinishDisplay(TriggerScriptSession script)
    {
        var display = script.PendingDisplay!;
        display.Display.Update(24, false, true);
        display.Display.Update(100, true, false);
        Assert.True(script.AcknowledgeDisplay(display.Id));
    }
    private static JsonObject End(int address) => new()
    {
        ["label"] = $"L{address:X4}", ["op"] = "end", ["mode"] = "keep", ["next"] = $"L{address + 1:X4}",
        ["source"] = new JsonObject { ["index"] = address, ["opcode"] = 0, ["operands"] = new JsonArray(0, 0, 0) }
    };

    private static EventFixture Fixture()
    {
        var fixture = new EventFixture();
        fixture.Commands[1] = Battle(1);
        return fixture;
    }

    private static JsonObject Battle(int address, int team = 18, string? loss = "L0004", bool boss = true, string? flee = null) => new()
    {
        ["label"] = $"L{address:X4}", ["op"] = "startBattle", ["enemyTeamId"] = team, ["lossTarget"] = loss,
        ["isBoss"] = boss, ["fleeTarget"] = flee, ["next"] = $"L{address + 1:X4}",
        ["source"] = new JsonObject { ["index"] = address, ["opcode"] = 7, ["operands"] = new JsonArray(99, 3, 2) }
    };

    private static TriggerScriptSession Script(EventFixture fixture, IBattleRandom random, TriggerBattleContent? content = null) =>
        new(fixture.Load(), TriggerScriptSessionTests.Language(), content ?? Content(), random);
    private static TriggerBattleContent Content(BattleRoleSnapshot? role = null, ClassicBattleEnemy? enemy = null,
        ClassicBattleGrowthData? growth = null)
    {
        role ??= Role();
        return new(role, new(1, role.Hp, role.MaxHp, 40, 20, 100), growth ?? Growth(),
            new Dictionary<int, ClassicBattleEnemy> { [18] = enemy ?? new(7, 0, 43, 0, 0, 0, 1) });
    }
    private static BattleRoleSnapshot Role() => new(1, 2, 100, 150, 20, 50, new(5, 2, 17),
        new Dictionary<string, BattleExperienceSnapshot> {
            ["health"] = new(7, 3, 55), ["magic"] = new(7, 3, 55), ["attack"] = new(7, 3, 55),
            ["magicPower"] = new(7, 3, 55), ["defense"] = new(7, 3, 55), ["dexterity"] = new(7, 3, 55), ["flee"] = new(7, 3, 55)
        }, new int[6], new[] { 9 }.Concat(new int[31]).ToArray(), new int[9], 0);
    private static ClassicBattleGrowthData Growth() => new(Enumerable.Repeat(100, 100).ToArray(), [new(2, 9), new(3, 10)]);

    // External random seam: unit multipliers, noncritical +1 damage and health weight 2.
    private sealed class BindingRandom : IBattleRandom
    {
        public int Draws { get; private set; }
        public int NextInclusive(int from, int to) { Draws++; return from == 0 && to == 5 ? 1 : from; }
        public float NextInclusive(float from, float to) { Draws++; return 1; }
    }
}
