using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeSchemaRegistryTests
{
    [Fact]
    public void Build_GameAgnosticRegistry_StoresContextsDomainsCommandsQueriesAndDynamicBindings()
    {
        var tacticsPhase = new NarrativeContextId("TacticsPhase");
        var campPhase = new NarrativeContextId("CampPhase");

        var factionDomain = new NarrativeReferenceDomainId("Faction");
        var gridTileDomain = new NarrativeReferenceDomainId("GridTile");
        var unitDomain = new NarrativeReferenceDomainId("Unit");

        var registry = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(tacticsPhase)
            .RegisterContext(campPhase)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(factionDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(gridTileDomain, "map"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(unitDomain, "map"))
            .RegisterCommand(new NarrativeCommandSchema(
                name: "move_unit",
                parameters:
                [
                    new NarrativeParameterSpec("unit", NarrativeValueType.Reference(unitDomain)),
                    new NarrativeParameterSpec("tile", NarrativeValueType.Reference(gridTileDomain)),
                    new NarrativeParameterSpec("speed", NarrativeValueType.Float),
                    new NarrativeParameterSpec("instant", NarrativeValueType.Bool),
                ],
                allowedContexts: [tacticsPhase],
                skipBehavior: NarrativeSkipBehavior.SnapToFinal,
                stopsSkip: false))
            .RegisterCommand(new NarrativeCommandSchema(
                name: "grant_reputation",
                parameters:
                [
                    new NarrativeParameterSpec("faction", NarrativeValueType.Reference(factionDomain)),
                    new NarrativeParameterSpec("delta", NarrativeValueType.Int),
                ],
                allowedContexts: [tacticsPhase, campPhase],
                skipBehavior: NarrativeSkipBehavior.Execute,
                stopsSkip: false))
            .RegisterCommand(new NarrativeCommandSchema(
                name: "begin_siege",
                parameters: [],
                allowedContexts: [tacticsPhase],
                skipBehavior: NarrativeSkipBehavior.Execute,
                stopsSkip: true))
            .RegisterQuery(new NarrativeQuerySchema(
                name: "faction_standing",
                parameters:
                [
                    new NarrativeParameterSpec("faction", NarrativeValueType.Reference(factionDomain)),
                ],
                returnType: NarrativeScalarType.Int,
                allowedContexts: [tacticsPhase, campPhase]))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema(
                variableName: "$active_unit",
                valueType: NarrativeValueType.Reference(unitDomain)))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema(
                variableName: "$turn_index",
                valueType: NarrativeValueType.Int))
            .Build();

        Assert.True(registry.IsContextRegistered(tacticsPhase));
        Assert.True(registry.IsContextRegistered(campPhase));
        Assert.False(registry.IsContextRegistered(new NarrativeContextId("Unknown")));

        Assert.True(registry.TryGetReferenceDomain(factionDomain, out var factionSpec));
        Assert.Equal(NarrativeReferenceScopeMode.Global, factionSpec.ScopeMode);
        Assert.Null(factionSpec.ScopeHeaderKey);

        Assert.True(registry.TryGetReferenceDomain(gridTileDomain, out var tileSpec));
        Assert.Equal(NarrativeReferenceScopeMode.ScopedByHeader, tileSpec.ScopeMode);
        Assert.Equal("map", tileSpec.ScopeHeaderKey);

        Assert.True(registry.TryGetCommand("move_unit", out var moveUnit));
        Assert.Equal(4, moveUnit.Parameters.Count);
        Assert.Equal(NarrativeValueType.Reference(unitDomain), moveUnit.Parameters[0].Type);
        Assert.Equal(NarrativeSkipBehavior.SnapToFinal, moveUnit.SkipBehavior);
        Assert.False(moveUnit.StopsSkip);
        Assert.Contains(tacticsPhase, moveUnit.AllowedContexts);
        Assert.DoesNotContain(campPhase, moveUnit.AllowedContexts);

        Assert.True(registry.TryGetCommand("begin_siege", out var beginSiege));
        Assert.True(beginSiege.StopsSkip);

        Assert.True(registry.TryGetQuery("faction_standing", out var standingQuery));
        Assert.Equal(NarrativeScalarType.Int, standingQuery.ReturnType);
        Assert.Single(standingQuery.Parameters);
        Assert.Equal(NarrativeValueType.Reference(factionDomain), standingQuery.Parameters[0].Type);

        Assert.True(registry.TryGetDynamicBinding("$active_unit", out var activeUnitBinding));
        Assert.Equal(NarrativeValueType.Reference(unitDomain), activeUnitBinding.ValueType);

        Assert.True(registry.TryGetDynamicBinding("$turn_index", out var turnBinding));
        Assert.Equal(NarrativeValueType.Int, turnBinding.ValueType);
    }

    [Fact]
    public void Build_WithUnregisteredContextOrReferenceDomainOrDuplicates_ThrowsInvalidOperationOrArgumentException()
    {
        var registeredCtx = new NarrativeContextId("Exploration");
        var unregisteredCtx = new NarrativeContextId("Battle");
        var unregisteredDomain = new NarrativeReferenceDomainId("Actor");

        // Command references unregistered context
        var badContextBuilder = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(registeredCtx)
            .RegisterCommand(new NarrativeCommandSchema(
                "emote",
                [],
                [unregisteredCtx],
                NarrativeSkipBehavior.Skip));
        Assert.Throws<InvalidOperationException>(() => badContextBuilder.Build());

        // Command parameter references unregistered domain
        var badDomainBuilder = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(registeredCtx)
            .RegisterCommand(new NarrativeCommandSchema(
                "face",
                [new NarrativeParameterSpec("actor", NarrativeValueType.Reference(unregisteredDomain))],
                [registeredCtx],
                NarrativeSkipBehavior.Skip));
        Assert.Throws<InvalidOperationException>(() => badDomainBuilder.Build());

        // Query parameter references unregistered domain
        var badQueryDomainBuilder = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(registeredCtx)
            .RegisterQuery(new NarrativeQuerySchema(
                "is_alive",
                [new NarrativeParameterSpec("actor", NarrativeValueType.Reference(unregisteredDomain))],
                NarrativeScalarType.Bool,
                [registeredCtx]));
        Assert.Throws<InvalidOperationException>(() => badQueryDomainBuilder.Build());

        // Dynamic binding references unregistered domain
        var badBindingDomainBuilder = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(registeredCtx)
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema(
                "$self",
                NarrativeValueType.Reference(unregisteredDomain)));
        Assert.Throws<InvalidOperationException>(() => badBindingDomainBuilder.Build());

        // Duplicate registrations fail fast
        var dupBuilder = new NarrativeSchemaRegistryBuilder().RegisterContext(registeredCtx);
        Assert.Throws<ArgumentException>(() => dupBuilder.RegisterContext(registeredCtx));

        // Invalid dynamic binding variable name (missing '$')
        Assert.Throws<ArgumentException>(() => new NarrativeDynamicBindingSchema("self", NarrativeValueType.String));
        Assert.Throws<ArgumentException>(() => new NarrativeDynamicBindingSchema("$", NarrativeValueType.String));
        Assert.Throws<ArgumentException>(() => new NarrativeDynamicBindingSchema("$bad name", NarrativeValueType.String));
    }

    [Fact]
    public void ValueTypes_And_InMemoryReferenceCatalog_EnforceExactDomainAndScopeIsolation()
    {
        var actorDomain = new NarrativeReferenceDomainId("Actor");
        var itemDomain = new NarrativeReferenceDomainId("Item");

        Assert.True(NarrativeValueType.Int.IsAssignableTo(NarrativeValueType.Int));
        Assert.True(NarrativeValueType.Int.IsAssignableTo(NarrativeValueType.Float));
        Assert.False(NarrativeValueType.Float.IsAssignableTo(NarrativeValueType.Int));
        Assert.True(NarrativeValueType.Reference(actorDomain).IsAssignableTo(NarrativeValueType.Reference(actorDomain)));
        Assert.False(NarrativeValueType.Reference(actorDomain).IsAssignableTo(NarrativeValueType.Reference(itemDomain)));
        Assert.False(NarrativeValueType.String.IsAssignableTo(NarrativeValueType.Reference(actorDomain)));
        Assert.False(NarrativeValueType.Reference(actorDomain).IsAssignableTo(NarrativeValueType.String));

        var catalog = new InMemoryReferenceCatalogBuilder()
            .AddGlobal(itemDomain, "ferry_ticket")
            .AddScoped(actorDomain, "scene", "ferry_dock", "boatman")
            .AddScoped(actorDomain, "scene", "village_square", "elder")
            .Build();

        Assert.True(catalog.ContainsGlobal(itemDomain, "ferry_ticket"));
        Assert.False(catalog.ContainsGlobal(itemDomain, "missing_item"));
        Assert.True(catalog.ContainsScoped(actorDomain, "scene", "ferry_dock", "boatman"));
        Assert.False(catalog.ContainsScoped(actorDomain, "scene", "village_square", "boatman"));
        Assert.False(catalog.ContainsScoped(actorDomain, "map", "ferry_dock", "boatman"));
    }
}
