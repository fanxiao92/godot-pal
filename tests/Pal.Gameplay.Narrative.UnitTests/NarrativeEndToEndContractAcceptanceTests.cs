using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

/// <summary>
/// End-to-end black-box contract acceptance suite for Spec #881 (Narrative 1/2) and Ticket #885.
/// Exercises strictly public APIs across both "渡口交票" (Ferry Ticket) and "战中受限演出" (Battle Restricted Staging):
/// pure in-memory tagging, batch compilation, metadata export, normal playback, 3-state Skip,
/// Options / StopsSkip / unskippable auto-exit boundaries, mid-line & mid-command RequestSkip with late stale receipt
/// rejection, both FailLoud and SafeFallback dynamic binding failure policies, and deterministic replay.
/// </summary>
public sealed class NarrativeEndToEndContractAcceptanceTests
{
    private static readonly NarrativeContextId Exploration = new("Exploration");
    private static readonly NarrativeContextId Battle = new("Battle");

    private static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    private static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    private static readonly NarrativeReferenceDomainId SceneDomain = new("Scene");
    private static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    private static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");
    private static readonly NarrativeReferenceDomainId BattleVfxDomain = new("BattleVfx");

    private const string FerryDockUntaggedScript = """
        title: FerryDock_Entry
        context: Exploration
        scene: ferry_dock
        ---
        <<face boatman west>>
        Boatman: Evening, traveler. The night ferry leaves soon.
        <<if has_item("ferry_ticket")>>
            Boatman: I see your ticket is ready.
        <<else>>
            Boatman: No ticket, no passage.
        <<endif>>
        -> Present ferry ticket <<if has_item("ferry_ticket")>>
            <<jump FerryDock_Board>>
        -> Step back
            Boatman: Come back when you are ready.
        ===
        title: FerryDock_Board
        context: Exploration
        scene: ferry_dock
        ---
        <<play_sfx "bell_ring">>
        Boatman: Right this way, watch your step.
        <<give_item ferry_ticket -1>>
        <<walk_to $self gangplank 2.5>>
        Boatman: Almost aboard now.
        <<set_flag boarded_ferry true>>
        <<goto_scene ferry_deck>>
        <<jump FerryDeck_Arrival>>
        ===
        """;

    private const string BattleStagingScript = """
        title: Battle_BossPhaseTwo
        context: Battle
        map: boss_arena
        ---
        <<declare $enraged = false>>
        <<if actor_hp_below($self, 30)>>
            <<set $enraged = true>>
            <<play_sfx "thunder_crack">>
            <<battle_vfx thunder $self>>
            Boss: You dare push me this far?! #line:battle_01
            <<set_flag boss_taunted true>>
            <<jump Battle_BossClimax>>
        <<else>>
            Boss: Is that all you have? #line:battle_02
        <<endif>>
        ===
        title: Battle_BossClimax
        context: Battle
        map: boss_arena
        tags: unskippable
        ---
        Boss: Witness my true form! #line:battle_climax_01
        ===
        """;

    private const string BattlePresentationOnlyBindingScript = """
        title: Battle_VfxFallback
        context: Battle
        map: boss_arena
        ---
        <<play_sfx "thunder_crack">>
        <<battle_vfx thunder $self>>
        Boss: The storm answers my call! #line:battle_vfx_01
        <<set_flag boss_taunted true>>
        ===
        """;

    private static NarrativeSchemaRegistry CreateAcceptanceSchema() =>
        new NarrativeSchemaRegistryBuilder()
            .RegisterContext(Exploration)
            .RegisterContext(Battle)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(ItemDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(FlagDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(SceneDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(ActorDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(WaypointDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(BattleVfxDomain, "map"))
            .RegisterCommand(new NarrativeCommandSchema(
                "face",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("direction", NarrativeValueType.String),
                ],
                [Exploration],
                NarrativeSkipBehavior.Skip))
            .RegisterCommand(new NarrativeCommandSchema(
                "play_sfx",
                [new NarrativeParameterSpec("cue", NarrativeValueType.String)],
                [Exploration, Battle],
                NarrativeSkipBehavior.Skip))
            .RegisterCommand(new NarrativeCommandSchema(
                "walk_to",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("waypoint", NarrativeValueType.Reference(WaypointDomain)),
                    new NarrativeParameterSpec("speed", NarrativeValueType.Float),
                ],
                [Exploration],
                NarrativeSkipBehavior.SnapToFinal))
            .RegisterCommand(new NarrativeCommandSchema(
                "give_item",
                [
                    new NarrativeParameterSpec("item", NarrativeValueType.Reference(ItemDomain)),
                    new NarrativeParameterSpec("delta", NarrativeValueType.Int),
                ],
                [Exploration],
                NarrativeSkipBehavior.Execute))
            .RegisterCommand(new NarrativeCommandSchema(
                "set_flag",
                [
                    new NarrativeParameterSpec("flag", NarrativeValueType.Reference(FlagDomain)),
                    new NarrativeParameterSpec("value", NarrativeValueType.Bool),
                ],
                [Exploration, Battle],
                NarrativeSkipBehavior.Execute))
            .RegisterCommand(new NarrativeCommandSchema(
                "goto_scene",
                [new NarrativeParameterSpec("scene", NarrativeValueType.Reference(SceneDomain))],
                [Exploration],
                NarrativeSkipBehavior.Execute,
                stopsSkip: true))
            .RegisterCommand(new NarrativeCommandSchema(
                "battle_vfx",
                [
                    new NarrativeParameterSpec("vfx", NarrativeValueType.Reference(BattleVfxDomain)),
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                ],
                [Battle],
                NarrativeSkipBehavior.Skip))
            .RegisterQuery(new NarrativeQuerySchema(
                "has_item",
                [new NarrativeParameterSpec("item", NarrativeValueType.Reference(ItemDomain))],
                NarrativeScalarType.Bool,
                [Exploration]))
            .RegisterQuery(new NarrativeQuerySchema(
                "actor_hp_below",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("threshold", NarrativeValueType.Int),
                ],
                NarrativeScalarType.Bool,
                [Exploration, Battle]))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$self", NarrativeValueType.Reference(ActorDomain)))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$party_leader", NarrativeValueType.Reference(ActorDomain)))
            .Build();

    private static InMemoryReferenceCatalog CreateAcceptanceCatalog() =>
        new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket"])
            .AddGlobalRange(FlagDomain, ["boarded_ferry", "boss_taunted"])
            .AddGlobalRange(SceneDomain, ["ferry_dock", "ferry_deck"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .AddScopedRange(BattleVfxDomain, "map", "boss_arena", ["thunder"])
            .Build();

    private static CompiledNarrativeBundle CompileFerryBatch()
    {
        var taggedFerryDock = NarrativeLineTagger.TagLines(FerryDockUntaggedScript);
        Assert.True(taggedFerryDock.IsSuccess);
        Assert.True(taggedFerryDock.AddedLineTags.Count >= 6);

        var deckScript = """
            title: FerryDeck_Arrival
            context: Exploration
            scene: ferry_deck
            tags: unskippable
            ---
            <<play_sfx "ship_horn">>
            Boatman: We have cast off. No turning back now! #line:deck_01
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [
                new NarrativeSourceDocument("ferry_dock.yarn", taggedFerryDock.TaggedSource),
                new NarrativeSourceDocument("ferry_deck.yarn", deckScript),
            ],
            CreateAcceptanceSchema(),
            CreateAcceptanceCatalog());

        Assert.True(
            result.IsSuccess,
            $"Compile failed: {string.Join(" | ", result.Diagnostics.Select(d => $"{d.Code}@{d.DocumentName}:{d.Line}:{d.Message}"))}");
        return result.Bundle!;
    }

    private static CompiledNarrativeBundle CompileBattleScript(string script, string docName = "battle_boss.yarn")
    {
        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument(docName, script)],
            CreateAcceptanceSchema(),
            CreateAcceptanceCatalog());

        Assert.True(
            result.IsSuccess,
            $"Compile failed: {string.Join(" | ", result.Diagnostics.Select(d => $"{d.Code}@{d.DocumentName}:{d.Line}:{d.Message}"))}");
        return result.Bundle!;
    }

    [Fact]
    public void EndToEnd_FerryTicketScenario_NormalPlaybackAndThreeStateSkip_AreDeterministicAndStateEquivalent()
    {
        var bundle = CompileFerryBatch();

        // Verify immutable metadata export across multi-document batch.
        Assert.Equal(3, bundle.Nodes.Count);
        Assert.True(bundle.TryGetNode("FerryDock_Entry", out var entryMeta));
        Assert.Equal(Exploration, entryMeta.ValidatedContext);
        Assert.Equal("ferry_dock", entryMeta.ScopeHeaders["scene"]);
        Assert.Contains("FerryDock_Board", entryMeta.JumpTargets);
        Assert.True(bundle.TryGetNode("FerryDeck_Arrival", out var deckMeta));
        Assert.True(deckMeta.IsUnskippable);

        var normalRunA = ExecuteFerryNormalPlayback(bundle);
        var normalRunB = ExecuteFerryNormalPlayback(bundle);
        var skipRun = ExecuteFerryThreeStateSkipPlayback(bundle);

        // Two isolated normal runs produce 100% identical transcripts and world state.
        Assert.Equal(normalRunA.Transcript, normalRunB.Transcript);
        Assert.Equal(normalRunA.FinalWorldSignature, normalRunB.FinalWorldSignature);

        // Three-state Skip produces the EXACT SAME final world state (item deducted, hero snapped to gangplank, flag set, scene transitioned).
        Assert.Equal(normalRunA.FinalWorldSignature, skipRun.FinalWorldSignature);
        Assert.Equal("items[ferry_ticket=0]|flags[boarded_ferry=True]|pos[hero=gangplank]|scene[ferry_deck]", skipRun.FinalWorldSignature);

        // Verify Skip actually skipped presentation commands & lines, snapped walk_to, stopped at Options/StopsSkip/unskippable.
        Assert.DoesNotContain(skipRun.Transcript, static e => e.StartsWith("CMD:SKIPPED_PRESENTATION:", StringComparison.Ordinal));
        Assert.Contains("CMD:SNAP:walk_to(hero->gangplank)", skipRun.Transcript);
        Assert.Contains("CMD:EXEC:give_item(ferry_ticket,-1)", skipRun.Transcript);
        Assert.Contains("CMD:EXEC:set_flag(boarded_ferry,True)", skipRun.Transcript);
        Assert.Contains("CMD:BOUNDARY:goto_scene(ferry_deck)", skipRun.Transcript);
        Assert.Contains("LINE:Boatman:We have cast off. No turning back now!", skipRun.Transcript);
        Assert.Contains("CMD:NORMAL:play_sfx(ship_horn)", skipRun.Transcript);
    }

    [Fact]
    public void EndToEnd_FerryAndBattle_MidFlightRequestSkip_InvalidatesTokensAndRejectsLateReceipts()
    {
        // --- Part A: Ferry Ticket mid-flight Skip during SnapToFinal `walk_to` ---
        var ferryBundle = CompileFerryBatch();
        var ferryHost = new AcceptanceHost
        {
            CurrentScene = "ferry_dock",
        };
        ferryHost.Inventory["ferry_ticket"] = 1;

        var ferryBindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        using (var stepper = new NarrativeStepper(ferryBundle, "FerryDock_Board", ferryHost.CreateOptions(ferryBindings)))
        {
            // play_sfx -> complete
            var sfx = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, sfx.Kind);
            Assert.Equal("play_sfx", sfx.Command!.CommandName);
            Assert.True(stepper.CompleteCommand(sfx.Command.Token).IsAccepted);

            // line -> advance
            var introLine = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, introLine.Kind);
            Assert.True(stepper.AdvanceLine());

            // give_item -> complete
            var giveItem = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, giveItem.Kind);
            Assert.Equal("give_item", giveItem.Command!.CommandName);
            ferryHost.ExecuteCommand(giveItem.Command);
            Assert.True(stepper.CompleteCommand(giveItem.Command.Token).IsAccepted);

            // walk_to starts in normal mode
            var walkNormal = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, walkNormal.Kind);
            Assert.Equal("walk_to", walkNormal.Command!.CommandName);
            Assert.False(walkNormal.Command.IsSkipMode);
            var cancelledWalkToken = walkNormal.Command.Token;

            // Player hits Skip halfway through walk_to -> old token invalidated, walk_to re-dispatched with IsSkipMode=true!
            var walkSnap = stepper.RequestSkip();
            Assert.Equal(NarrativeStepKind.Command, walkSnap.Kind);
            Assert.True(walkSnap.IsSkipMode);
            Assert.Equal("walk_to", walkSnap.Command!.CommandName);
            Assert.True(walkSnap.Command.IsSkipMode);
            Assert.True(walkSnap.Command.Token > cancelledWalkToken);

            // Late completion from cancelled slow walk animation is rejected as StaleToken.
            var lateWalkReceipt = stepper.CompleteCommand(cancelledWalkToken);
            Assert.False(lateWalkReceipt.IsAccepted);
            Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, lateWalkReceipt.Status);
            Assert.Equal(walkSnap.Command.Token, lateWalkReceipt.ExpectedToken);

            // Host snaps hero to gangplank and completes new token.
            ferryHost.ExecuteCommand(walkSnap.Command);
            Assert.True(stepper.CompleteCommand(walkSnap.Command.Token).IsAccepted);

            // Line "Almost aboard now." is auto-skipped -> Execute command `set_flag` dispatched in skip mode.
            var flagStep = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, flagStep.Kind);
            Assert.True(flagStep.IsSkipMode);
            Assert.Equal("set_flag", flagStep.Command!.CommandName);
            ferryHost.ExecuteCommand(flagStep.Command);
            Assert.True(stepper.CompleteCommand(flagStep.Command.Token).IsAccepted);

            // `goto_scene` has StopsSkip=true -> auto-exits skip mode!
            var sceneStep = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, sceneStep.Kind);
            Assert.False(sceneStep.IsSkipMode);
            Assert.False(sceneStep.Command!.IsSkipMode);
            Assert.True(sceneStep.Command.StopsSkip);
            ferryHost.ExecuteCommand(sceneStep.Command);
            Assert.True(stepper.CompleteCommand(sceneStep.Command.Token).IsAccepted);

            // Unskippable FerryDeck_Arrival plays normally.
            var horn = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, horn.Kind);
            Assert.Equal("play_sfx", horn.Command!.CommandName);
            Assert.True(stepper.CompleteCommand(horn.Command.Token).IsAccepted);

            var deckLine = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, deckLine.Kind);
            Assert.Equal("line:deck_01", deckLine.Line!.LineId);
            Assert.Equal(deckLine, stepper.RequestSkip()); // blocked inside unskippable node
            Assert.True(stepper.AdvanceLine());

            Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
            Assert.Equal("items[ferry_ticket=0]|flags[boarded_ferry=True]|pos[hero=gangplank]|scene[ferry_deck]", ferryHost.WorldSignature);
        }

        // --- Part B: Battle Restricted Staging mid-flight Skip during `battle_vfx` (SkipBehavior.Skip) ---
        var battleBundle = CompileBattleScript(BattleStagingScript);
        var battleHost = new AcceptanceHost();
        battleHost.ActorHp["boss"] = 20;

        var battleBindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "boss"),
        };

        using (var stepper = new NarrativeStepper(battleBundle, "Battle_BossPhaseTwo", battleHost.CreateOptions(battleBindings)))
        {
            var sfx = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, sfx.Kind);
            Assert.Equal("play_sfx", sfx.Command!.CommandName);
            Assert.True(stepper.CompleteCommand(sfx.Command.Token).IsAccepted);

            var vfx = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, vfx.Kind);
            Assert.Equal("battle_vfx", vfx.Command!.CommandName);
            var staleVfxToken = vfx.Command.Token;

            // Player hits Skip while `battle_vfx` animation is mid-flight:
            // invalidates vfx token, skips boss line, lands immediately on mandatory `set_flag boss_taunted true`.
            var flagStep = stepper.RequestSkip();
            Assert.Equal(NarrativeStepKind.Command, flagStep.Kind);
            Assert.True(flagStep.IsSkipMode);
            Assert.Equal("set_flag", flagStep.Command!.CommandName);
            Assert.True(flagStep.Command.Token > staleVfxToken);

            // Late completion callback from cancelled `battle_vfx` is rejected as StaleToken without mutating state.
            var lateVfxReceipt = stepper.CompleteCommand(staleVfxToken);
            Assert.False(lateVfxReceipt.IsAccepted);
            Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, lateVfxReceipt.Status);
            Assert.Equal(flagStep.Command.Token, lateVfxReceipt.ExpectedToken);
            Assert.Equal(flagStep, stepper.Step());

            battleHost.ExecuteCommand(flagStep.Command);
            Assert.True(stepper.CompleteCommand(flagStep.Command.Token).IsAccepted);

            // Jumps into unskippable `Battle_BossClimax` -> auto-exits Skip mode and displays climax line!
            var climaxLine = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, climaxLine.Kind);
            Assert.Equal("Battle_BossClimax", climaxLine.CurrentNodeTitle);
            Assert.Equal("line:battle_climax_01", climaxLine.Line!.LineId);
            Assert.False(climaxLine.IsSkipMode);
            Assert.False(stepper.IsSkipMode);

            Assert.True(stepper.AdvanceLine());
            Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
            Assert.True(battleHost.Flags["boss_taunted"]);
        }
    }

    [Fact]
    public void EndToEnd_FerryAndBattle_DynamicBindingFailurePolicies_CoverFailLoudAndSafeFallbackInSameSuite()
    {
        var catalog = CreateAcceptanceCatalog();

        // 1. Battle presentation-only command (`battle_vfx`, SkipBehavior.Skip) with missing `$self`:
        //    - FailLoud -> Faulted with exact doc/line/`$self`.
        //    - SafeFallback -> Warning diagnostic recorded, `battle_vfx` skipped, line + `set_flag` still execute to Completed!
        var battleVfxBundle = CompileBattleScript(BattlePresentationOnlyBindingScript, "battle_vfx.yarn");
        var battleHostLoud = new AcceptanceHost();
        using (var loud = new NarrativeStepper(
            battleVfxBundle,
            "Battle_VfxFallback",
            battleHostLoud.CreateOptions(policy: NarrativeDynamicBindingFailurePolicy.FailLoud)))
        {
            var sfx = loud.Step();
            Assert.Equal(NarrativeStepKind.Command, sfx.Kind);
            Assert.True(loud.CompleteCommand(sfx.Command!.Token).IsAccepted);

            var fault = loud.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic?.Code);
            Assert.Equal("battle_vfx.yarn", fault.FaultDiagnostic?.DocumentName);
            Assert.Equal(6, fault.FaultDiagnostic?.Line);
            Assert.Contains("$self", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }

        var battleHostSafe = new AcceptanceHost();
        using (var safe = new NarrativeStepper(
            battleVfxBundle,
            "Battle_VfxFallback",
            battleHostSafe.CreateOptions(policy: NarrativeDynamicBindingFailurePolicy.SafeFallback)))
        {
            var sfx = safe.Step();
            Assert.Equal(NarrativeStepKind.Command, sfx.Kind);
            Assert.True(safe.CompleteCommand(sfx.Command!.Token).IsAccepted);

            // `battle_vfx` is skipped with structured diagnostic, advancing directly to boss line!
            var line = safe.Step();
            Assert.Equal(NarrativeStepKind.Line, line.Kind);
            Assert.Equal("line:battle_vfx_01", line.Line!.LineId);
            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal(NarrativeDiagnosticSeverity.Warning, diag.Severity);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, diag.Code);
            Assert.Equal("battle_vfx.yarn", diag.DocumentName);
            Assert.Equal(6, diag.Line);
            Assert.Contains("$self", diag.Message, StringComparison.Ordinal);

            Assert.True(safe.AdvanceLine());
            var flag = safe.Step();
            Assert.Equal(NarrativeStepKind.Command, flag.Kind);
            Assert.Equal("set_flag", flag.Command!.CommandName);
            battleHostSafe.ExecuteCommand(flag.Command);
            Assert.True(safe.CompleteCommand(flag.Command.Token).IsAccepted);

            Assert.Equal(NarrativeStepKind.Completed, safe.Step().Kind);
            Assert.True(battleHostSafe.Flags["boss_taunted"]);
        }

        // 2. Battle critical query (`actor_hp_below($self, 30)`) with missing `$self`:
        //    - FailLoud -> Faulted at line 6 with `$self`.
        //    - SafeFallback -> Diagnostic recorded + graceful Aborted so host releases input lock cleanly!
        var battleQueryBundle = CompileBattleScript(BattleStagingScript, "battle_boss.yarn");
        var queryHostLoud = new AcceptanceHost();
        using (var loud = new NarrativeStepper(
            battleQueryBundle,
            "Battle_BossPhaseTwo",
            queryHostLoud.CreateOptions(policy: NarrativeDynamicBindingFailurePolicy.FailLoud)))
        {
            var fault = loud.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic?.Code);
            Assert.Equal("battle_boss.yarn", fault.FaultDiagnostic?.DocumentName);
            Assert.Equal(6, fault.FaultDiagnostic?.Line);
            Assert.Contains("$self", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }

        var queryHostSafe = new AcceptanceHost();
        using (var safe = new NarrativeStepper(
            battleQueryBundle,
            "Battle_BossPhaseTwo",
            queryHostSafe.CreateOptions(policy: NarrativeDynamicBindingFailurePolicy.SafeFallback)))
        {
            var aborted = safe.Step();
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.True(aborted.IsTerminal);
            Assert.NotNull(aborted.AbortReason);
            Assert.Contains("$self", aborted.AbortReason, StringComparison.Ordinal);
            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal("battle_boss.yarn", diag.DocumentName);
            Assert.Equal(6, diag.Line);
            Assert.Contains("$self", diag.Message, StringComparison.Ordinal);
        }

        // 3. Ferry critical SnapToFinal command (`walk_to $self gangplank 2.5`) with invalid actor not in runtime catalog:
        //    - FailLoud -> Faulted with exact doc/line/`$self`.
        //    - SafeFallback -> Diagnostic recorded + graceful Aborted so exploration host unlocks player input!
        var ferryBundle = CompileFerryBatch();
        var invalidActorBindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "missing_actor"),
        };

        var ferryHostLoud = new AcceptanceHost();
        ferryHostLoud.Inventory["ferry_ticket"] = 1;
        using (var loud = new NarrativeStepper(
            ferryBundle,
            "FerryDock_Board",
            ferryHostLoud.CreateOptions(
                invalidActorBindings,
                NarrativeDynamicBindingFailurePolicy.FailLoud,
                catalog)))
        {
            var end = DriveSimpleUntilTerminal(loud, ferryHostLoud);
            Assert.Equal(NarrativeStepKind.Faulted, end.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, end.FaultDiagnostic?.Code);
            Assert.Equal("ferry_dock.yarn", end.FaultDiagnostic?.DocumentName);
            Assert.Contains("$self", end.FaultDiagnostic?.Message, StringComparison.Ordinal);
            Assert.Contains("missing_actor", end.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }

        var ferryHostSafe = new AcceptanceHost();
        ferryHostSafe.Inventory["ferry_ticket"] = 1;
        using (var safe = new NarrativeStepper(
            ferryBundle,
            "FerryDock_Board",
            ferryHostSafe.CreateOptions(
                invalidActorBindings,
                NarrativeDynamicBindingFailurePolicy.SafeFallback,
                catalog)))
        {
            var end = DriveSimpleUntilTerminal(safe, ferryHostSafe);
            Assert.Equal(NarrativeStepKind.Aborted, end.Kind);
            Assert.NotNull(end.AbortReason);
            Assert.Contains("$self", end.AbortReason, StringComparison.Ordinal);
            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, diag.Code);
            Assert.Equal("ferry_dock.yarn", diag.DocumentName);
            Assert.Contains("$self", diag.Message, StringComparison.Ordinal);
        }
    }

    private static FerryPlaybackOutcome ExecuteFerryNormalPlayback(CompiledNarrativeBundle bundle)
    {
        var host = new AcceptanceHost
        {
            CurrentScene = "ferry_dock",
        };
        host.Inventory["ferry_ticket"] = 1;

        var bindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        using var stepper = new NarrativeStepper(bundle, "FerryDock_Entry", host.CreateOptions(bindings));
        var end = DriveSimpleUntilTerminal(stepper, host, optionSelector: _ => 0);
        Assert.Equal(NarrativeStepKind.Completed, end.Kind);
        return new FerryPlaybackOutcome(host.Transcript.ToArray(), host.WorldSignature);
    }

    private static FerryPlaybackOutcome ExecuteFerryThreeStateSkipPlayback(CompiledNarrativeBundle bundle)
    {
        var host = new AcceptanceHost
        {
            CurrentScene = "ferry_dock",
        };
        host.Inventory["ferry_ticket"] = 1;

        var bindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        using var stepper = new NarrativeStepper(bundle, "FerryDock_Entry", host.CreateOptions(bindings));

        // 1. Initial `face` command -> complete, then first line -> press Skip!
        var first = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, first.Kind);
        host.ExecuteCommand(first.Command!);
        Assert.True(stepper.CompleteCommand(first.Command!.Token).IsAccepted);

        var line1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, line1.Kind);
        host.Transcript.Add($"LINE:{line1.Line!.Speaker}:{line1.Line.Text}");

        // RequestSkip in Entry -> skips second line and auto-exits at player Options!
        var optStep = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Options, optStep.Kind);
        Assert.False(optStep.IsSkipMode);
        Assert.Equal(2, optStep.Options.Count);
        Assert.True(stepper.SelectOption(0));

        // Enters FerryDock_Board in normal mode -> play_sfx -> first line -> press Skip!
        var bellStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, bellStep.Kind);
        Assert.Equal("play_sfx", bellStep.Command!.CommandName);
        host.ExecuteCommand(bellStep.Command);
        Assert.True(stepper.CompleteCommand(bellStep.Command.Token).IsAccepted);

        var boardLine = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, boardLine.Kind);
        host.Transcript.Add($"LINE:{boardLine.Line!.Speaker}:{boardLine.Line.Text}");

        // Trigger Skip mid-line in FerryDock_Board -> executes give_item, snaps walk_to, skips line, executes set_flag, exits on goto_scene!
        var current = stepper.RequestSkip();
        while (!current.IsTerminal)
        {
            switch (current.Kind)
            {
                case NarrativeStepKind.Command:
                    host.ExecuteCommand(current.Command!);
                    Assert.True(stepper.CompleteCommand(current.Command!.Token).IsAccepted);
                    current = stepper.Step();
                    break;
                case NarrativeStepKind.Line:
                    host.Transcript.Add($"LINE:{current.Line!.Speaker}:{current.Line.Text}");
                    // Even if player tries pressing Skip inside unskippable FerryDeck_Arrival, it refuses to skip!
                    Assert.Equal(current, stepper.RequestSkip());
                    Assert.True(stepper.AdvanceLine());
                    current = stepper.Step();
                    break;
                default:
                    Assert.Fail($"Unexpected step kind '{current.Kind}' during skip playback.");
                    break;
            }
        }

        Assert.Equal(NarrativeStepKind.Completed, current.Kind);
        return new FerryPlaybackOutcome(host.Transcript.ToArray(), host.WorldSignature);
    }

    private static NarrativeStep DriveSimpleUntilTerminal(
        NarrativeStepper stepper,
        AcceptanceHost host,
        Func<IReadOnlyList<NarrativeOption>, int>? optionSelector = null)
    {
        while (true)
        {
            var step = stepper.Step();
            switch (step.Kind)
            {
                case NarrativeStepKind.Line:
                    host.Transcript.Add($"LINE:{step.Line!.Speaker}:{step.Line.Text}");
                    Assert.True(stepper.AdvanceLine());
                    break;
                case NarrativeStepKind.Options:
                    var idx = optionSelector?.Invoke(step.Options) ?? 0;
                    host.Transcript.Add($"OPTIONS:{step.Options.Count}->pick:{idx}");
                    Assert.True(stepper.SelectOption(idx));
                    break;
                case NarrativeStepKind.Command:
                    host.ExecuteCommand(step.Command!);
                    Assert.True(stepper.CompleteCommand(step.Command!.Token).IsAccepted);
                    break;
                case NarrativeStepKind.Completed:
                case NarrativeStepKind.Aborted:
                case NarrativeStepKind.Faulted:
                    host.Transcript.Add($"END:{step.Kind}");
                    return step;
            }
        }
    }

    private sealed record FerryPlaybackOutcome(
        string[] Transcript,
        string FinalWorldSignature);

    private sealed class AcceptanceHost
    {
        public Dictionary<string, int> Inventory { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, bool> Flags { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, string> ActorPositions { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> ActorHp { get; } = new(StringComparer.Ordinal);

        public string CurrentScene { get; set; } = string.Empty;

        public List<string> Transcript { get; } = [];

        public string WorldSignature =>
            $"items[ferry_ticket={Inventory.GetValueOrDefault("ferry_ticket", 0)}]"
            + $"|flags[boarded_ferry={Flags.GetValueOrDefault("boarded_ferry", false)}]"
            + $"|pos[hero={ActorPositions.GetValueOrDefault("hero", "none")}]"
            + $"|scene[{CurrentScene}]";

        public NarrativeStepperOptions CreateOptions(
            IReadOnlyDictionary<string, NarrativeValue>? initialVariables = null,
            NarrativeDynamicBindingFailurePolicy policy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            IReferenceCatalog? catalog = null) =>
            new()
            {
                InitialVariables = initialVariables,
                DynamicBindingFailurePolicy = policy,
                ReferenceCatalog = catalog,
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>(StringComparer.Ordinal)
                {
                    ["has_item"] = args => NarrativeValue.FromBool(
                        Inventory.TryGetValue(args[0].AsString(), out var count) && count > 0),
                    ["actor_hp_below"] = args => NarrativeValue.FromBool(
                        ActorHp.TryGetValue(args[0].AsString(), out var hp) && hp < args[1].AsInt()),
                },
            };

        public void ExecuteCommand(NarrativeCommandPayload cmd)
        {
            switch (cmd.CommandName)
            {
                case "give_item":
                {
                    var item = cmd.Arguments[0].AsString();
                    var delta = cmd.Arguments[1].AsInt();
                    Inventory[item] = Inventory.GetValueOrDefault(item, 0) + delta;
                    Transcript.Add($"CMD:EXEC:give_item({item},{delta})");
                    break;
                }
                case "set_flag":
                {
                    var flag = cmd.Arguments[0].AsString();
                    var val = cmd.Arguments[1].AsBool();
                    Flags[flag] = val;
                    Transcript.Add($"CMD:EXEC:set_flag({flag},{val})");
                    break;
                }
                case "walk_to":
                {
                    var actor = cmd.Arguments[0].AsString();
                    var waypoint = cmd.Arguments[1].AsString();
                    ActorPositions[actor] = waypoint;
                    var mode = cmd.IsSkipMode ? "SNAP" : "WALK";
                    Transcript.Add($"CMD:{mode}:walk_to({actor}->{waypoint})");
                    break;
                }
                case "goto_scene":
                {
                    var scene = cmd.Arguments[0].AsString();
                    CurrentScene = scene;
                    Transcript.Add($"CMD:BOUNDARY:goto_scene({scene})");
                    break;
                }
                default:
                {
                    var args = string.Join(",", cmd.Arguments.Select(static a => a.ToString()));
                    Transcript.Add($"CMD:NORMAL:{cmd.CommandName}({args})");
                    break;
                }
            }
        }
    }
}
