using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeStaticValidationTests
{
    private static readonly NarrativeContextId Exploration = new("Exploration");
    private static readonly NarrativeContextId Battle = new("Battle");

    private static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    private static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    private static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    private static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");
    private static readonly NarrativeReferenceDomainId BattleVfxDomain = new("BattleVfx");

    private static NarrativeSchemaRegistry CreateDefaultSchema()
    {
        return new NarrativeSchemaRegistryBuilder()
            .RegisterContext(Exploration)
            .RegisterContext(Battle)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(ItemDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(FlagDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(ActorDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(WaypointDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(BattleVfxDomain, "map"))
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
                "face",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("direction", NarrativeValueType.String),
                ],
                [Exploration],
                NarrativeSkipBehavior.Skip))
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
                "start_battle",
                [
                    new NarrativeParameterSpec("encounterId", NarrativeValueType.String),
                ],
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
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$gold", NarrativeValueType.Int))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$elapsed_sec", NarrativeValueType.Float))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$ticket_item", NarrativeValueType.Reference(ItemDomain)))
            .Build();
    }

    private static RecordingReferenceCatalog CreateDefaultCatalog()
    {
        var inner = new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket", "healing_herb"])
            .AddGlobalRange(FlagDomain, ["boarded_ferry", "boss_taunted"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .AddScopedRange(ActorDomain, "scene", "village_square", ["elder"])
            .AddScopedRange(WaypointDomain, "scene", "village_square", ["well"])
            .AddScopedRange(BattleVfxDomain, "map", "ch03_harbor", ["slash", "thunder"])
            .Build();

        return new RecordingReferenceCatalog(inner);
    }

    [Fact]
    public void CompileWithSchema_ValidMultiDocumentDualContextAndDynamicBindings_SucceedsWithZeroDiagnosticsAndExportsValidatedMetadata()
    {
        const string dockDoc = """
            title: FerryDock_Intro
            context: Exploration
            scene: ferry_dock
            tags: cutscene unskippable
            ---
            <<declare $greeted = false>>
            Boatman: Ticket, please. #line:dock_1
            <<if has_item("ferry_ticket") && !visited("FerryDock_Board")>>
                <<walk_to $self "pier" 2>>
                <<face {$party_leader} "north">>
                <<give_item "ferry_ticket" -1>>
                <<set_flag "boarded_ferry" true>>
                <<set $greeted = true>>
                <<jump FerryDock_Board>>
            <<endif>>
            ===
            title: FerryDock_Board
            context: Exploration
            scene: ferry_dock
            ---
            <<walk_to boatman "gangplank" 1.5>>
            <<start_battle "harbor_ambush">>
            ===
            """;

        const string battleDoc = """
            title: Harbor_BossIntro
            context: Battle
            map: ch03_harbor
            ---
            <<if actor_hp_below($party_leader, 50)>>
                <<battle_vfx "slash" $self>>
                <<set_flag "boss_taunted" true>>
            <<endif>>
            Boss: You dare cross this harbor?! #line:battle_1
            ===
            """;

        var schema = CreateDefaultSchema();
        var catalog = CreateDefaultCatalog();

        var result = NarrativeCompiler.Compile(
            [
                new NarrativeSourceDocument("dock.yarn", dockDoc),
                new NarrativeSourceDocument("battle.yarn", battleDoc),
            ],
            schema,
            catalog);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        Assert.False(result.HasErrors);
        Assert.Empty(result.Diagnostics);

        var bundle = Assert.IsType<CompiledNarrativeBundle>(result.Bundle);
        Assert.Same(schema, bundle.Schema);
        Assert.Equal(3, bundle.Nodes.Count);

        var intro = bundle.NodesByTitle["FerryDock_Intro"];
        Assert.Equal(Exploration, intro.ValidatedContext);
        Assert.Equal("ferry_dock", intro.ScopeHeaders["scene"]);
        Assert.True(intro.IsUnskippable);
        Assert.Equal(["walk_to", "face", "give_item", "set_flag"], intro.Commands.Select(c => c.CommandName).ToArray());
        Assert.Equal(["has_item"], intro.Queries.Select(q => q.QueryName).ToArray());

        // Inspect parsed command arguments preserved for downstream stepper
        var walkCmd = intro.Commands[0];
        Assert.Equal(3, walkCmd.Arguments.Count);
        Assert.Equal(NarrativeInvocationArgumentKind.DynamicBinding, walkCmd.Arguments[0].Kind);
        Assert.Equal("$self", walkCmd.Arguments[0].StringValue);
        Assert.False(walkCmd.Arguments[0].IsInterpolated);
        Assert.Equal(NarrativeInvocationArgumentKind.StringLiteral, walkCmd.Arguments[1].Kind);
        Assert.Equal("pier", walkCmd.Arguments[1].StringValue);
        Assert.Equal(NarrativeInvocationArgumentKind.IntLiteral, walkCmd.Arguments[2].Kind);
        Assert.Equal(2, walkCmd.Arguments[2].IntValue);

        var faceCmd = intro.Commands[1];
        Assert.Equal(NarrativeInvocationArgumentKind.DynamicBinding, faceCmd.Arguments[0].Kind);
        Assert.Equal("$party_leader", faceCmd.Arguments[0].StringValue);
        Assert.True(faceCmd.Arguments[0].IsInterpolated);

        var bossNode = bundle.NodesByTitle["Harbor_BossIntro"];
        Assert.Equal(Battle, bossNode.ValidatedContext);
        Assert.Equal("ch03_harbor", bossNode.ScopeHeaders["map"]);
        Assert.False(bossNode.IsUnskippable);
        Assert.Equal(["battle_vfx", "set_flag"], bossNode.Commands.Select(c => c.CommandName).ToArray());
        Assert.Equal(["actor_hp_below"], bossNode.Queries.Select(q => q.QueryName).ToArray());

        // Dynamic bindings ($self, $party_leader) must NEVER be looked up in IReferenceCatalog (zero false positives)
        // Even in Harbor_BossIntro which has NO 'scene' header, using $self / $party_leader (Ref<Actor>) must pass!
        Assert.DoesNotContain(catalog.LookedUpReferences, id => id is "$self" or "$party_leader");
        Assert.Contains("ferry_ticket", catalog.LookedUpReferences);
        Assert.Contains("pier", catalog.LookedUpReferences);
        Assert.Contains("slash", catalog.LookedUpReferences);
    }

    [Fact]
    public void CompileWithSchema_MissingAndUnknownContextHeaders_ReportsExactLinesAndCodes()
    {
        const string doc = """
            title: MissingCtx
            scene: ferry_dock
            ---
            Hello. #line:m_1
            ===
            title: BadCtx
            context: CutsceneDream
            scene: ferry_dock
            ---
            World. #line:m_2
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("headers.yarn", doc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Bundle);

        var missing = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.MissingContextHeader);
        Assert.Equal(NarrativeDiagnosticSeverity.Error, missing.Severity);
        Assert.Equal("headers.yarn", missing.DocumentName);
        Assert.Equal(1, missing.Line);
        Assert.Equal("MissingCtx", missing.NodeTitle);

        var unknown = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownContext);
        Assert.Equal(NarrativeDiagnosticSeverity.Error, unknown.Severity);
        Assert.Equal("headers.yarn", unknown.DocumentName);
        Assert.Equal(7, unknown.Line);
        Assert.Equal("BadCtx", unknown.NodeTitle);
    }

    [Fact]
    public void CompileWithSchema_UnknownCommandsQueriesAndBuiltInStopOrStandardLibrary_ReportsOnlyUnknownProjectCalls()
    {
        const string doc = """
            title: CheckCalls
            context: Exploration
            scene: ferry_dock
            ---
            <<if visited("CheckCalls") && random() >= 0>>
                <<if unknown_query("foo")>>
                    <<mystery_cmd "arg">>
                <<endif>>
            <<endif>>
            <<stop>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("calls.yarn", doc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Bundle);

        var unknownQuery = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownQuery);
        Assert.Equal("calls.yarn", unknownQuery.DocumentName);
        Assert.Equal(6, unknownQuery.Line);
        Assert.Contains("unknown_query", unknownQuery.Message, StringComparison.Ordinal);

        var unknownCmd = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownCommand);
        Assert.Equal("calls.yarn", unknownCmd.DocumentName);
        Assert.Equal(7, unknownCmd.Line);
        Assert.Contains("mystery_cmd", unknownCmd.Message, StringComparison.Ordinal);

        // Built-in `visited`, `random`, and `<<stop>>` must NOT trigger unknown query/command diagnostics
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("visited", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("random", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownCommand && d.Message.Contains("'stop'", StringComparison.Ordinal));
    }

    [Fact]
    public void CompileWithSchema_CommandAndQueryArityTypeAndSyntaxErrors_ReportsAllWithExactLines()
    {
        const string cleanSyntaxDoc = """
            title: TypeErrors
            context: Exploration
            scene: ferry_dock
            ---
            <<walk_to boatman "pier">>
            <<give_item "ferry_ticket" 1.5>>
            <<set_flag "boarded_ferry" "yes">>
            <<walk_to 42 "pier" 1>>
            <<face boatman "unclosed>>
            <<if has_item("ferry_ticket", "extra")>>
                Line A. #line:te_1
            <<endif>>
            <<if actor_hp_below("boatman", 1.25)>>
                Line B. #line:te_2
            <<endif>>
            <<if has_item(999)>>
                Line C. #line:te_3
            <<endif>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("types.yarn", cleanSyntaxDoc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Bundle);

        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandArityMismatch && d.DocumentName == "types.yarn" && d.Line == 5);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandArgumentTypeMismatch && d.DocumentName == "types.yarn" && d.Line == 6);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandArgumentTypeMismatch && d.DocumentName == "types.yarn" && d.Line == 7);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandArgumentTypeMismatch && d.DocumentName == "types.yarn" && d.Line == 8);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandSyntaxError && d.DocumentName == "types.yarn" && d.Line == 9);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.QueryArityMismatch && d.DocumentName == "types.yarn" && d.Line == 10);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.QueryArgumentTypeMismatch && d.DocumentName == "types.yarn" && d.Line == 13);
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.QueryArgumentTypeMismatch && d.DocumentName == "types.yarn" && d.Line == 16);
    }

    [Fact]
    public void CompileWithSchema_ExplorationCommandAndQueryInBattleContext_BlockedByContextWhitelist()
    {
        const string doc = """
            title: Battle_IllegalExploration
            context: Battle
            scene: ferry_dock
            map: ch03_harbor
            ---
            <<if has_item("ferry_ticket")>>
                <<walk_to boatman "pier" 1>>
            <<endif>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("battle_illegal.yarn", doc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.Null(result.Bundle);

        var queryCtxErr = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.QueryContextNotAllowed);
        Assert.Equal("battle_illegal.yarn", queryCtxErr.DocumentName);
        Assert.Equal(6, queryCtxErr.Line);
        Assert.Contains("has_item", queryCtxErr.Message, StringComparison.Ordinal);
        Assert.Contains("Battle", queryCtxErr.Message, StringComparison.Ordinal);

        var cmdCtxErr = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.CommandContextNotAllowed);
        Assert.Equal("battle_illegal.yarn", cmdCtxErr.DocumentName);
        Assert.Equal(7, cmdCtxErr.Line);
        Assert.Contains("walk_to", cmdCtxErr.Message, StringComparison.Ordinal);
        Assert.Contains("Battle", cmdCtxErr.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CompileWithSchema_GlobalBrokenReference_MissingScopeHeader_AndCrossSceneBrokenLink_AllReportedAccurately()
    {
        const string doc = """
            title: MissingSceneHeader
            context: Exploration
            ---
            <<walk_to boatman "pier" 1>>
            <<if actor_hp_below("boatman", 30)>>
                Line. #line:ref_1
            <<endif>>
            ===
            title: CrossSceneBroken
            context: Exploration
            scene: village_square
            ---
            <<give_item "nonexistent_ticket" 1>>
            <<if has_item("deleted_relic")>>
                <<walk_to elder "pier" 1>>
                <<face boatman "south">>
            <<endif>>
            ===
            """;

        var schema = CreateDefaultSchema();
        var catalog = CreateDefaultCatalog();

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("refs.yarn", doc)],
            schema,
            catalog);

        Assert.False(result.IsSuccess);
        Assert.Null(result.Bundle);

        // Missing 'scene' header on lines 4 (actor + waypoint = 2 scoped args) and 5 (actor query arg)
        var missingScopeDiags = result.Diagnostics
            .Where(d => d.Code == NarrativeDiagnosticCodes.MissingScopeHeader)
            .ToArray();
        Assert.Contains(missingScopeDiags, d => d.DocumentName == "refs.yarn" && d.Line == 4 && d.NodeTitle == "MissingSceneHeader");
        Assert.Contains(missingScopeDiags, d => d.DocumentName == "refs.yarn" && d.Line == 5 && d.NodeTitle == "MissingSceneHeader");

        // Global broken links on lines 13 & 14
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownGlobalReference && d.DocumentName == "refs.yarn" && d.Line == 13 && d.Message.Contains("nonexistent_ticket", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownGlobalReference && d.DocumentName == "refs.yarn" && d.Line == 14 && d.Message.Contains("deleted_relic", StringComparison.Ordinal));

        // Cross-scene broken links: 'pier' & 'boatman' exist in ferry_dock, NOT in village_square!
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownScopedReference && d.DocumentName == "refs.yarn" && d.Line == 15 && d.Message.Contains("pier", StringComparison.Ordinal));
        Assert.Contains(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownScopedReference && d.DocumentName == "refs.yarn" && d.Line == 16 && d.Message.Contains("boatman", StringComparison.Ordinal));

        // Missing scope header MUST still fail even when referenceCatalog is omitted (never silently skipped!)
        var withoutCatalog = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("refs.yarn", doc)],
            schema,
            referenceCatalog: null);
        Assert.False(withoutCatalog.IsSuccess);
        Assert.Contains(withoutCatalog.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.MissingScopeHeader && d.Line == 4);
        Assert.Contains(withoutCatalog.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.MissingScopeHeader && d.Line == 5);
    }

    [Fact]
    public void CompileWithSchema_DynamicBindings_UndeclaredAndTypeMismatchReported_ValidTypesAndIntToFloatWideningZeroFalsePositives()
    {
        const string badBindingsDoc = """
            title: BadBindings
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $local_name = "boatman">>
            <<walk_to $unknown_actor "pier" 1>>
            <<face {$ghost_actor} "east">>
            <<walk_to $gold "pier" 1>>
            <<walk_to $ticket_item "pier" 1>>
            <<give_item "ferry_ticket" $elapsed_sec>>
            <<walk_to $local_name "pier" 1>>
            <<if has_item($unknown_item)>>
                Line 1. #line:db_1
            <<endif>>
            <<if has_item($self)>>
                Line 2. #line:db_2
            <<endif>>
            <<if actor_hp_below($self, $elapsed_sec)>>
                Line 3. #line:db_3
            <<endif>>
            ===
            """;

        var schema = CreateDefaultSchema();
        var catalog = CreateDefaultCatalog();

        var badResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("bindings_bad.yarn", badBindingsDoc)],
            schema,
            catalog);

        Assert.False(badResult.IsSuccess);
        Assert.Null(badResult.Bundle);

        // Undeclared dynamic bindings (bare command, interpolated command, query)
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UndeclaredDynamicBinding && d.Line == 6 && d.Message.Contains("$unknown_actor", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UndeclaredDynamicBinding && d.Line == 7 && d.Message.Contains("$ghost_actor", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UndeclaredDynamicBinding && d.Line == 12 && d.Message.Contains("$unknown_item", StringComparison.Ordinal));

        // Type mismatches: Int -> Ref<Actor>, Ref<Item> -> Ref<Actor>, Float -> Int, raw Yarn string var -> Ref<Actor>, Ref<Actor> -> Ref<Item>, Float -> Int (query)
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 8 && d.Message.Contains("$gold", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 9 && d.Message.Contains("$ticket_item", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 10 && d.Message.Contains("$elapsed_sec", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 11 && d.Message.Contains("$local_name", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 15 && d.Message.Contains("$self", StringComparison.Ordinal));
        Assert.Contains(badResult.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Line == 18 && d.Message.Contains("$elapsed_sec", StringComparison.Ordinal));

        // Positive check: Int binding ($gold) widens cleanly to Float parameter (`walk_to` speed),
        // and $self / $party_leader / $ticket_item match their respective domains with zero catalog queries!
        const string validBindingsDoc = """
            title: ValidBindings
            context: Exploration
            scene: ferry_dock
            ---
            <<if has_item($ticket_item) && actor_hp_below($party_leader, $gold)>>
                <<walk_to $self "pier" $gold>>
                <<face {$party_leader} "west">>
            <<endif>>
            ===
            """;

        var freshCatalog = CreateDefaultCatalog();
        var goodResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("bindings_ok.yarn", validBindingsDoc)],
            schema,
            freshCatalog);

        Assert.True(goodResult.IsSuccess, string.Join(" | ", goodResult.Diagnostics));
        Assert.Empty(goodResult.Diagnostics);
        Assert.DoesNotContain(freshCatalog.LookedUpReferences, r => r.StartsWith('$'));
    }

    [Fact]
    public void CompileWithSchema_SinglePassExhaustiveCollection_CollectsAllDiagnosticsAcrossMultipleDocumentsWithoutStopping()
    {
        const string docA = """
            title: DocA_BadHeader
            ---
            <<unknown_a>>
            ===
            title: DocA_ValidHeader
            context: Exploration
            scene: village_square
            ---
            <<give_item "missing_global" 1>>
            <<walk_to elder "pier" 1>>
            <<walk_to $missing_var "well" 1>>
            <<walk_to $gold "well" 1>>
            ===
            """;

        const string docB = """
            title: DocB_Battle
            context: Battle
            ---
            <<if unknown_fn("x")>>
                <<if has_item("ferry_ticket")>>
                    <<walk_to boatman "pier" 1>>
                <<endif>>
            <<endif>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [
                new NarrativeSourceDocument("a.yarn", docA),
                new NarrativeSourceDocument("b.yarn", docB),
            ],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);

        var codes = result.Diagnostics.Select(d => d.Code).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(NarrativeDiagnosticCodes.MissingContextHeader, codes);
        Assert.Contains(NarrativeDiagnosticCodes.UnknownCommand, codes);
        Assert.Contains(NarrativeDiagnosticCodes.UnknownGlobalReference, codes);
        Assert.Contains(NarrativeDiagnosticCodes.UnknownScopedReference, codes);
        Assert.Contains(NarrativeDiagnosticCodes.UndeclaredDynamicBinding, codes);
        Assert.Contains(NarrativeDiagnosticCodes.DynamicBindingTypeMismatch, codes);
        Assert.Contains(NarrativeDiagnosticCodes.UnknownQuery, codes);
        Assert.Contains(NarrativeDiagnosticCodes.QueryContextNotAllowed, codes);
        Assert.Contains(NarrativeDiagnosticCodes.CommandContextNotAllowed, codes);
        Assert.Contains(NarrativeDiagnosticCodes.MissingScopeHeader, codes);

        // Verify diagnostics span BOTH documents in a single compile pass
        Assert.Contains(result.Diagnostics, d => d.DocumentName == "a.yarn");
        Assert.Contains(result.Diagnostics, d => d.DocumentName == "b.yarn");
    }

    [Fact]
    public void CompileWithSchema_WhenHeaderQueryAndCrlfLineEndings_ValidatedWithExactLines()
    {
        var crlfDoc =
            "title: ConditionalDock\r\n" +
            "context: Battle\r\n" +
            "when: has_item(\"missing_when_item\")\r\n" +
            "---\r\n" +
            "Boss: Ready! #line:w_1\r\n" +
            "===\r\n";

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("when_crlf.yarn", crlfDoc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == NarrativeDiagnosticCodes.QueryContextNotAllowed
            && d.DocumentName == "when_crlf.yarn"
            && d.Line == 3);
        Assert.Contains(result.Diagnostics, d =>
            d.Code == NarrativeDiagnosticCodes.UnknownGlobalReference
            && d.DocumentName == "when_crlf.yarn"
            && d.Line == 3);
    }

    [Fact]
    public void CompileWithSchema_OptionConditionsInlineLineQueriesAndExactColumns_ValidatedAccurately()
    {
        const string doc = """
            title: OptionAndInline
            context: Exploration
            scene: ferry_dock
            ---
            Hero: Status is {unknown_inline_query()}. #line:oi_1
            -> Board ferry <<if has_item("missing_opt_item")>> #line:oi_2
                <<walk_to $self "missing_wp" 1>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("options.yarn", doc)],
            CreateDefaultSchema(),
            CreateDefaultCatalog());

        Assert.False(result.IsSuccess);

        var inlineErr = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownQuery);
        Assert.Equal("options.yarn", inlineErr.DocumentName);
        Assert.Equal(5, inlineErr.Line);
        Assert.Equal(18, inlineErr.Column); // "Hero: Status is {" -> col 18 is 'u' of unknown_inline_query

        var optItemErr = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownGlobalReference);
        Assert.Equal("options.yarn", optItemErr.DocumentName);
        Assert.Equal(6, optItemErr.Line);
        Assert.Equal(30, optItemErr.Column); // col 30 is '"' of "missing_opt_item"

        var wpErr = Assert.Single(result.Diagnostics, d => d.Code == NarrativeDiagnosticCodes.UnknownScopedReference);
        Assert.Equal("options.yarn", wpErr.DocumentName);
        Assert.Equal(7, wpErr.Line);
        Assert.Equal(21, wpErr.Column); // "    <<walk_to $self " -> col 21 is '"' of "missing_wp"

        Assert.Throws<ArgumentNullException>(() =>
            NarrativeCompiler.Compile([new NarrativeSourceDocument("a.yarn", doc)], schema: null!));
    }

    private sealed class RecordingReferenceCatalog(IReferenceCatalog inner) : IReferenceCatalog
    {
        public List<string> LookedUpReferences { get; } = [];

        public bool ContainsGlobal(NarrativeReferenceDomainId domainId, string referenceId)
        {
            LookedUpReferences.Add(referenceId);
            return inner.ContainsGlobal(domainId, referenceId);
        }

        public bool ContainsScoped(
            NarrativeReferenceDomainId domainId,
            string scopeHeaderKey,
            string scopeHeaderValue,
            string referenceId)
        {
            LookedUpReferences.Add(referenceId);
            return inner.ContainsScoped(domainId, scopeHeaderKey, scopeHeaderValue, referenceId);
        }
    }
}
