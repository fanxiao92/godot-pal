using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeStepperScenarioTests
{
    private static readonly NarrativeContextId Exploration = new("Exploration");
    private static readonly NarrativeContextId Battle = new("Battle");

    private static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    private static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    private static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    private static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");
    private static readonly NarrativeReferenceDomainId BattleVfxDomain = new("BattleVfx");

    private static NarrativeSchemaRegistry CreateScenarioSchema() =>
        new NarrativeSchemaRegistryBuilder()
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
                "play_sfx",
                [
                    new NarrativeParameterSpec("cue", NarrativeValueType.String),
                ],
                [Exploration, Battle],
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

    private static InMemoryReferenceCatalog CreateScenarioCatalog() =>
        new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket", "healing_herb"])
            .AddGlobalRange(FlagDomain, ["boarded_ferry", "boss_taunted"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero", "boss"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .AddScopedRange(BattleVfxDomain, "map", "ch03_harbor", ["slash", "thunder"])
            .Build();

    private const string FerryTicketScript = """
        title: FerryDock_Entry
        context: Exploration
        scene: ferry_dock
        ---
        <<declare $ticket_checked = false>>
        <<face boatman west>>
        Boatman: Evening, traveler. The night ferry leaves soon. #line:ferry_01
        <<if has_item("ferry_ticket")>>
            Boatman: Ah, I see you brought a pass. #line:ferry_02
        <<else>>
            Boatman: No ticket, no passage. #line:ferry_03
        <<endif>>
        -> Hand over the ferry ticket <<if has_item("ferry_ticket")>> #line:ferry_opt_give
            <<set $ticket_checked = true>>
            <<play_sfx "paper_rustle">>
            <<give_item ferry_ticket -1>>
            <<walk_to $self pier 2.5>>
            <<face {$party_leader} east>>
            <<set_flag boarded_ferry true>>
            <<jump FerryDock_Boarded>>
        -> Sneak onto the boat <<if false>> #line:ferry_opt_sneak
            Boatman: Hey! #line:ferry_04
        -> Leave for now #line:ferry_opt_leave
            Boatman: Come back when you are ready. #line:ferry_05
        ===
        title: FerryDock_Boarded
        context: Exploration
        scene: ferry_dock
        ---
        <<if has_item("ferry_ticket")>>
            Boatman: Wait, you still have a ticket? #line:ferry_06
        <<else>>
            Boatman: Welcome aboard! #line:ferry_07
        <<endif>>
        <<walk_to {$party_leader} gangplank 1.5>>
        ===
        """;

    private const string BattleStagingScript = """
        title: Battle_BossPhaseTwo
        context: Battle
        scene: ferry_dock
        map: ch03_harbor
        tags: unskippable
        ---
        <<declare $hero_name = "Xiaoyao">>
        <<declare $enraged = false>>
        <<if actor_hp_below($self, 30) and $enraged == false>>
            <<set $enraged = true>>
            <<play_sfx "thunder_crack">>
            <<battle_vfx thunder $self>>
            Boss: You dare push me this far, [b]{$hero_name}[/b]?! #line:battle_01
            <<set_flag boss_taunted true>>
        <<else>>
            <<battle_vfx slash $self>>
            Boss: Is that all you have? #line:battle_02
        <<endif>>
        ===
        """;

    private static CompiledNarrativeBundle CompileBundle(params NarrativeSourceDocument[] docs)
    {
        var result = NarrativeCompiler.Compile(docs, CreateScenarioSchema(), CreateScenarioCatalog());
        Assert.True(
            result.IsSuccess,
            $"Expected scenario compilation to succeed, got: {string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}@{d.Line}: {d.Message}"))}");
        return result.Bundle!;
    }

    private sealed class PureMemoryNarrativeHost
    {
        private static readonly HashSet<string> InstantCommands = new(StringComparer.Ordinal)
        {
            "face",
            "play_sfx",
            "battle_vfx",
        };

        public Dictionary<string, int> Inventory { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, bool> Flags { get; } = new(StringComparer.Ordinal);

        public Dictionary<string, int> ActorHp { get; } = new(StringComparer.Ordinal);

        public List<string> Transcript { get; } = [];

        public List<NarrativeCommandToken> IssuedTokens { get; } = [];

        public NarrativeStepperOptions CreateOptions(
            IReadOnlyDictionary<string, NarrativeValue>? dynamicBindings = null)
        {
            return new NarrativeStepperOptions
            {
                InitialVariables = dynamicBindings,
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>(StringComparer.Ordinal)
                {
                    ["has_item"] = args =>
                    {
                        var itemId = args[0].AsString();
                        var has = Inventory.TryGetValue(itemId, out var qty) && qty > 0;
                        return NarrativeValue.FromBool(has);
                    },
                    ["actor_hp_below"] = args =>
                    {
                        var actorId = args[0].AsString();
                        var threshold = args[1].AsInt();
                        var hp = ActorHp.TryGetValue(actorId, out var current) ? current : 100;
                        return NarrativeValue.FromBool(hp < threshold);
                    },
                },
            };
        }

        public NarrativeStep DriveToCompletion(
            NarrativeStepper stepper,
            Func<IReadOnlyList<NarrativeOption>, int>? optionSelector = null,
            Func<NarrativeCommandPayload, string?>? abortBeforeCommand = null)
        {
            while (true)
            {
                var step = stepper.Step();
                switch (step.Kind)
                {
                    case NarrativeStepKind.Line:
                        var line = step.Line!;
                        Transcript.Add($"LINE:{line.LineId}:{line.Speaker ?? "-"}:{line.Text}");
                        Assert.True(stepper.AdvanceLine());
                        break;

                    case NarrativeStepKind.Options:
                        Transcript.Add(
                            $"OPTIONS:{string.Join(",", step.Options.Select(static o => $"{o.OptionIndex}={o.LineId}"))}");
                        var chosenIndex = optionSelector is null ? 0 : optionSelector(step.Options);
                        Assert.True(stepper.SelectOption(chosenIndex));
                        break;

                    case NarrativeStepKind.Command:
                        var cmd = step.Command!;
                        IssuedTokens.Add(cmd.Token);

                        var abortReason = abortBeforeCommand?.Invoke(cmd);
                        if (abortReason is not null)
                        {
                            Transcript.Add($"ABORT_AT:{cmd.CommandName}#{cmd.Token.Value}:{abortReason}");
                            return stepper.Abort(abortReason);
                        }

                        var isInstant = InstantCommands.Contains(cmd.CommandName);
                        ApplyHostCommandEffect(cmd);
                        Transcript.Add(
                            $"CMD:{(isInstant ? "INSTANT" : "BLOCKING")}:{cmd.CommandName}({string.Join(",", cmd.Arguments.Select(FormatValue))})#{cmd.Token.Value}");

                        // Instant commands are immediately acknowledged by host; blocking commands simulate
                        // completing on a later tick (both follow the exact same explicit CompleteCommand contract).
                        var receipt = stepper.CompleteCommand(cmd.Token);
                        Assert.True(receipt.IsAccepted);
                        break;

                    case NarrativeStepKind.Completed:
                    case NarrativeStepKind.Aborted:
                    case NarrativeStepKind.Faulted:
                        Transcript.Add($"END:{step.Kind}");
                        return step;

                    default:
                        throw new InvalidOperationException($"Unexpected step kind: {step.Kind}");
                }
            }
        }

        private void ApplyHostCommandEffect(NarrativeCommandPayload cmd)
        {
            switch (cmd.CommandName)
            {
                case "give_item":
                {
                    var item = cmd.NamedArguments["item"].AsString();
                    var delta = cmd.NamedArguments["delta"].AsInt();
                    Inventory[item] = (Inventory.TryGetValue(item, out var cur) ? cur : 0) + delta;
                    break;
                }
                case "set_flag":
                {
                    var flag = cmd.NamedArguments["flag"].AsString();
                    var val = cmd.NamedArguments["value"].AsBool();
                    Flags[flag] = val;
                    break;
                }
            }
        }

        private static string FormatValue(NarrativeValue value) =>
            value.ValueType.IsReferenceDomain
                ? $"{value.ValueType.ReferenceDomain.Value}:{value.AsString()}"
                : value.ValueType.ScalarType switch
                {
                    NarrativeScalarType.Bool => value.AsBool() ? "true" : "false",
                    NarrativeScalarType.Int => value.AsInt().ToString(System.Globalization.CultureInfo.InvariantCulture),
                    NarrativeScalarType.Float => value.AsFloat().ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
                    _ => value.AsString(),
                };
    }

    [Fact]
    public void FerryTicketScenario_WithTicket_InterleavesQueriesOptionsBlockingAndInstantCommandsToCompletion()
    {
        var bundle = CompileBundle(new NarrativeSourceDocument("ferry_dock.yarn", FerryTicketScript));
        var host = new PureMemoryNarrativeHost();
        host.Inventory["ferry_ticket"] = 1;

        var bindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
            ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        using var stepper = new NarrativeStepper(bundle, "FerryDock_Entry", host.CreateOptions(bindings));
        var end = host.DriveToCompletion(stepper, options =>
        {
            // "Hand over the ferry ticket" and "Leave for now" are available; "Sneak" is filtered out.
            Assert.Equal(2, options.Count);
            Assert.Equal("line:ferry_opt_give", options[0].LineId);
            Assert.Equal("line:ferry_opt_leave", options[1].LineId);
            return 0;
        });

        Assert.Equal(NarrativeStepKind.Completed, end.Kind);
        Assert.Equal(0, host.Inventory["ferry_ticket"]);
        Assert.True(host.Flags["boarded_ferry"]);
        Assert.True(stepper.TryGetVariable("$ticket_checked", out var checkedVal));
        Assert.True(checkedVal.AsBool());

        // Tokens strictly monotonically increasing 1..7.
        Assert.Equal([1L, 2L, 3L, 4L, 5L, 6L, 7L], host.IssuedTokens.Select(static t => t.Value).ToArray());

        Assert.Equal(
            [
                "CMD:INSTANT:face(Actor:boatman,west)#1",
                "LINE:line:ferry_01:Boatman:Evening, traveler. The night ferry leaves soon.",
                "LINE:line:ferry_02:Boatman:Ah, I see you brought a pass.",
                "OPTIONS:0=line:ferry_opt_give,1=line:ferry_opt_leave",
                "CMD:INSTANT:play_sfx(paper_rustle)#2",
                "CMD:BLOCKING:give_item(Item:ferry_ticket,-1)#3",
                "CMD:BLOCKING:walk_to(Actor:hero,Waypoint:pier,2.5)#4",
                "CMD:INSTANT:face(Actor:hero,east)#5",
                "CMD:BLOCKING:set_flag(Flag:boarded_ferry,true)#6",
                "LINE:line:ferry_07:Boatman:Welcome aboard!",
                "CMD:BLOCKING:walk_to(Actor:hero,Waypoint:gangplank,1.5)#7",
                "END:Completed",
            ],
            host.Transcript);
    }

    [Fact]
    public void FerryTicketScenario_WithoutTicket_FiltersTicketOptionAndLeavesWorldUnchanged()
    {
        var bundle = CompileBundle(new NarrativeSourceDocument("ferry_dock.yarn", FerryTicketScript));
        var host = new PureMemoryNarrativeHost();
        // No ferry_ticket in inventory.

        using var stepper = new NarrativeStepper(bundle, "FerryDock_Entry", host.CreateOptions());
        var end = host.DriveToCompletion(stepper, options =>
        {
            var only = Assert.Single(options);
            Assert.Equal("line:ferry_opt_leave", only.LineId);
            return 0;
        });

        Assert.Equal(NarrativeStepKind.Completed, end.Kind);
        Assert.False(host.Flags.ContainsKey("boarded_ferry"));
        Assert.Equal(
            [
                "CMD:INSTANT:face(Actor:boatman,west)#1",
                "LINE:line:ferry_01:Boatman:Evening, traveler. The night ferry leaves soon.",
                "LINE:line:ferry_03:Boatman:No ticket, no passage.",
                "OPTIONS:0=line:ferry_opt_leave",
                "LINE:line:ferry_05:Boatman:Come back when you are ready.",
                "END:Completed",
            ],
            host.Transcript);
    }

    [Fact]
    public void FerryTicketScenario_HostAbortMidBlockingCommand_StopsCleanlyAndRejectsLateReceipt()
    {
        var bundle = CompileBundle(new NarrativeSourceDocument("ferry_dock.yarn", FerryTicketScript));
        var host = new PureMemoryNarrativeHost();
        host.Inventory["ferry_ticket"] = 1;

        var bindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
            ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        NarrativeCommandToken abortedToken = default;
        using var stepper = new NarrativeStepper(bundle, "FerryDock_Entry", host.CreateOptions(bindings));
        var end = host.DriveToCompletion(
            stepper,
            optionSelector: _ => 0,
            abortBeforeCommand: cmd =>
            {
                if (cmd.CommandName == "walk_to")
                {
                    abortedToken = cmd.Token;
                    return "combat_interrupt";
                }

                return null;
            });

        Assert.Equal(NarrativeStepKind.Aborted, end.Kind);
        Assert.Equal("combat_interrupt", end.AbortReason);
        Assert.False(host.Flags.ContainsKey("boarded_ferry"));
        Assert.True(abortedToken.IsValid);

        // Late completion for aborted walk_to is rejected.
        var lateReceipt = stepper.CompleteCommand(abortedToken);
        Assert.False(lateReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.NotAwaitingCommand, lateReceipt.Status);
    }

    [Fact]
    public void BattleRestrictedStagingScenario_RunsDeterministicallyAcrossTwoIsolatedRuns()
    {
        var bundle = CompileBundle(new NarrativeSourceDocument("battle_boss.yarn", BattleStagingScript));

        List<string> RunOnce()
        {
            var host = new PureMemoryNarrativeHost();
            host.ActorHp["boss"] = 20;

            var bindings = new Dictionary<string, NarrativeValue>
            {
                ["$self"] = NarrativeValue.FromReference(ActorDomain, "boss"),
            };

            using var stepper = new NarrativeStepper(bundle, "Battle_BossPhaseTwo", host.CreateOptions(bindings));
            var end = host.DriveToCompletion(stepper);

            Assert.True(
                end.Kind == NarrativeStepKind.Completed,
                $"Expected Completed, got {end.Kind}: {end.FaultDiagnostic?.Code} - {end.FaultDiagnostic?.Message}");
            Assert.True(host.Flags["boss_taunted"]);
            Assert.True(stepper.TryGetVariable("$enraged", out var enraged));
            Assert.True(enraged.AsBool());
            return host.Transcript;
        }

        var run1 = RunOnce();
        var run2 = RunOnce();

        Assert.Equal(run1, run2);
        Assert.Equal(
            [
                "CMD:INSTANT:play_sfx(thunder_crack)#1",
                "CMD:INSTANT:battle_vfx(BattleVfx:thunder,Actor:boss)#2",
                "LINE:line:battle_01:Boss:You dare push me this far, Xiaoyao?!",
                "CMD:BLOCKING:set_flag(Flag:boss_taunted,true)#3",
                "END:Completed",
            ],
            run1);
    }
}
