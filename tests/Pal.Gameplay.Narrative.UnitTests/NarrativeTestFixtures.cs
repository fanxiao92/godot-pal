using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

internal static class NarrativeTestFixtures
{
    public static readonly NarrativeContextId Exploration = new("Exploration");
    public static readonly NarrativeContextId Battle = new("Battle");

    public static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    public static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    public static readonly NarrativeReferenceDomainId SceneDomain = new("Scene");
    public static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    public static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");
    public static readonly NarrativeReferenceDomainId BattleVfxDomain = new("BattleVfx");

    public static NarrativeSchemaRegistryBuilder CreateBaseSchemaBuilder(
        bool includeSceneDomain = false,
        bool includeBattleVfxDomain = false,
        bool includePlaySfx = false,
        bool includeBattleVfxCommand = false,
        bool includeGotoScene = false,
        bool includeStartBattle = false,
        bool includeNotify = false,
        bool includeGrantBuff = false,
        bool includeActorHpBelow = false,
        bool includeGetPartySize = false,
        bool includeCheckTier = false,
        bool includePartyLeader = true)
    {
        var builder = new NarrativeSchemaRegistryBuilder()
            .RegisterContext(Exploration)
            .RegisterContext(Battle)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(ItemDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(FlagDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(ActorDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(WaypointDomain, "scene"));

        if (includeSceneDomain)
        {
            builder.RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(SceneDomain));
        }

        if (includeBattleVfxDomain)
        {
            builder.RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(BattleVfxDomain, "map"));
        }

        builder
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
            .RegisterQuery(new NarrativeQuerySchema(
                "has_item",
                [new NarrativeParameterSpec("item", NarrativeValueType.Reference(ItemDomain))],
                NarrativeScalarType.Bool,
                [Exploration]))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$self", NarrativeValueType.Reference(ActorDomain)));

        if (includePartyLeader)
        {
            builder.RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$party_leader", NarrativeValueType.Reference(ActorDomain)));
        }

        if (includePlaySfx)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "play_sfx",
                [new NarrativeParameterSpec("cue", NarrativeValueType.String)],
                [Exploration, Battle],
                NarrativeSkipBehavior.Skip));
        }

        if (includeBattleVfxCommand)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "battle_vfx",
                [
                    new NarrativeParameterSpec("vfx", NarrativeValueType.Reference(BattleVfxDomain)),
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                ],
                [Battle],
                NarrativeSkipBehavior.Skip));
        }

        if (includeGotoScene)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "goto_scene",
                [new NarrativeParameterSpec("scene", NarrativeValueType.Reference(SceneDomain))],
                [Exploration],
                NarrativeSkipBehavior.Execute,
                stopsSkip: true));
        }

        if (includeStartBattle)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "start_battle",
                [new NarrativeParameterSpec("encounterId", NarrativeValueType.String)],
                [Exploration],
                NarrativeSkipBehavior.Execute,
                stopsSkip: true));
        }

        if (includeNotify)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "notify",
                [
                    new NarrativeParameterSpec("message", NarrativeValueType.String),
                    new NarrativeParameterSpec("urgent", NarrativeValueType.Bool),
                ],
                [Exploration, Battle],
                NarrativeSkipBehavior.Skip));
        }

        if (includeGrantBuff)
        {
            builder.RegisterCommand(new NarrativeCommandSchema(
                "grant_buff",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("tier", NarrativeValueType.Int),
                ],
                [Exploration, Battle],
                NarrativeSkipBehavior.Execute));
        }

        if (includeActorHpBelow)
        {
            builder.RegisterQuery(new NarrativeQuerySchema(
                "actor_hp_below",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("threshold", NarrativeValueType.Int),
                ],
                NarrativeScalarType.Bool,
                [Exploration, Battle]));
        }

        if (includeGetPartySize)
        {
            builder.RegisterQuery(new NarrativeQuerySchema(
                "get_party_size",
                [],
                NarrativeScalarType.Int,
                [Exploration, Battle]));
        }

        if (includeCheckTier)
        {
            builder.RegisterQuery(new NarrativeQuerySchema(
                "check_tier",
                [new NarrativeParameterSpec("tier", NarrativeValueType.Int)],
                NarrativeScalarType.Bool,
                [Exploration, Battle]));
        }

        return builder;
    }

    public static InMemoryReferenceCatalogBuilder CreateBaseCatalogBuilder(
        IEnumerable<string>? items = null,
        IEnumerable<string>? flags = null,
        IEnumerable<string>? dockActors = null,
        IEnumerable<string>? dockWaypoints = null)
    {
        return new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, items ?? ["ferry_ticket", "healing_herb"])
            .AddGlobalRange(FlagDomain, flags ?? ["boarded_ferry", "boss_taunted"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", dockActors ?? ["boatman", "hero"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", dockWaypoints ?? ["pier", "gangplank"]);
    }

    public static CompiledNarrativeBundle CompileOrThrow(
        string script,
        NarrativeSchemaRegistry? schema = null,
        IReferenceCatalog? catalog = null,
        string docName = "test.yarn") =>
        CompileOrThrow([new NarrativeSourceDocument(docName, script)], schema, catalog);

    public static CompiledNarrativeBundle CompileOrThrow(
        IEnumerable<NarrativeSourceDocument> documents,
        NarrativeSchemaRegistry? schema = null,
        IReferenceCatalog? catalog = null)
    {
        var result = schema is null
            ? NarrativeCompiler.Compile(documents)
            : NarrativeCompiler.Compile(documents, schema, catalog);

        Assert.True(
            result.IsSuccess,
            $"Compile failed: {string.Join(" | ", result.Diagnostics.Select(d => $"{d.Code}@{d.DocumentName}:{d.Line}:{d.Message}"))}");
        return result.Bundle!;
    }
}
