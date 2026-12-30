using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeDynamicBindingPolicyTests
{
    private static readonly NarrativeContextId Exploration = new("Exploration");
    private static readonly NarrativeContextId Battle = new("Battle");

    private static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    private static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    private static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    private static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");

    private static NarrativeSchemaRegistry CreateSchema() =>
        new NarrativeSchemaRegistryBuilder()
            .RegisterContext(Exploration)
            .RegisterContext(Battle)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(ItemDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(FlagDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(ActorDomain, "scene"))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.ScopedByHeader(WaypointDomain, "scene"))
            .RegisterCommand(new NarrativeCommandSchema(
                "face",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("direction", NarrativeValueType.String),
                ],
                [Exploration],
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
                "grant_buff",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("tier", NarrativeValueType.Int),
                ],
                [Exploration, Battle],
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
                "actor_hp_below",
                [
                    new NarrativeParameterSpec("actor", NarrativeValueType.Reference(ActorDomain)),
                    new NarrativeParameterSpec("threshold", NarrativeValueType.Int),
                ],
                NarrativeScalarType.Bool,
                [Exploration, Battle]))
            .RegisterQuery(new NarrativeQuerySchema(
                "check_tier",
                [new NarrativeParameterSpec("tier", NarrativeValueType.Int)],
                NarrativeScalarType.Bool,
                [Exploration, Battle]))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$self", NarrativeValueType.Reference(ActorDomain)))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$party_leader", NarrativeValueType.Reference(ActorDomain)))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$difficulty_tier", NarrativeValueType.Int))
            .Build();

    private static InMemoryReferenceCatalog CreateCatalog() =>
        new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket"])
            .AddGlobalRange(FlagDomain, ["after_skip_cmd", "after_exec"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero", "ally"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .Build();

    private static CompiledNarrativeBundle CompileOrThrow(string script, string docName = "bindings.yarn")
    {
        var result = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument(docName, script)],
            CreateSchema(),
            CreateCatalog());
        Assert.True(
            result.IsSuccess,
            $"Compile failed: {string.Join(" | ", result.Diagnostics.Select(d => $"{d.Code}@{d.DocumentName}:{d.Line}:{d.Message}"))}");
        return result.Bundle!;
    }

    [Fact]
    public void Options_DefaultPolicyIsFailLoud_AndInvalidEnumThrows()
    {
        var bundle = CompileOrThrow("""
            title: Simple
            context: Exploration
            scene: ferry_dock
            ---
            Hello. #line:hi
            ===
            """);

        using (var stepper = new NarrativeStepper(bundle, "Simple"))
        {
            Assert.Equal(NarrativeDynamicBindingFailurePolicy.FailLoud, stepper.DynamicBindingFailurePolicy);
            Assert.Empty(stepper.Diagnostics);
        }

        Assert.Throws<ArgumentException>(() => new NarrativeStepper(
            bundle,
            "Simple",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = (NarrativeDynamicBindingFailurePolicy)999,
            }));
    }

    [Theory]
    [InlineData("<<face $self east>>")]
    [InlineData("<<face {$self} east>>")]
    public void MissingDynamicBinding_InSkipCommand_FailLoudFaults_SafeFallbackLogsAndSkipsCommand(string commandLine)
    {
        var script = $$"""
            title: SkipCmdBinding
            context: Exploration
            scene: ferry_dock
            ---
            {{commandLine}}
            Boatman: Still talking after presentation fallback. #line:after_face
            <<set_flag after_skip_cmd true>>
            ===
            """;

        var bundle = CompileOrThrow(script, "ferry_dock.yarn");

        // 1. FailLoud: immediately Faulted with exact doc name, line 5, and binding name $self.
        using (var loud = new NarrativeStepper(
            bundle,
            "SkipCmdBinding",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var step = loud.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.NotNull(step.FaultDiagnostic);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic.Code);
            Assert.Equal("ferry_dock.yarn", step.FaultDiagnostic.DocumentName);
            Assert.Equal(5, step.FaultDiagnostic.Line);
            Assert.Equal("SkipCmdBinding", step.FaultDiagnostic.NodeTitle);
            Assert.Contains("$self", step.FaultDiagnostic.Message, StringComparison.Ordinal);
            Assert.Single(loud.Diagnostics);
            Assert.Equal(step.FaultDiagnostic, loud.Diagnostics[0]);
        }

        // 2. SafeFallback: records structured diagnostic, skips pure-presentation `face`, continues to line + set_flag + Completed.
        using (var safe = new NarrativeStepper(
            bundle,
            "SkipCmdBinding",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback,
            }))
        {
            var lineStep = safe.Step();
            Assert.Equal(NarrativeStepKind.Line, lineStep.Kind);
            Assert.Equal("line:after_face", lineStep.Line!.LineId);

            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal(NarrativeDiagnosticSeverity.Warning, diag.Severity);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, diag.Code);
            Assert.Equal("ferry_dock.yarn", diag.DocumentName);
            Assert.Equal(5, diag.Line);
            Assert.Equal("SkipCmdBinding", diag.NodeTitle);
            Assert.Contains("$self", diag.Message, StringComparison.Ordinal);

            Assert.True(safe.AdvanceLine());
            var flagStep = safe.Step();
            Assert.Equal(NarrativeStepKind.Command, flagStep.Kind);
            Assert.Equal("set_flag", flagStep.Command!.CommandName);
            Assert.True(safe.CompleteCommand(flagStep.Command.Token).IsAccepted);

            var done = safe.Step();
            Assert.Equal(NarrativeStepKind.Completed, done.Kind);
        }
    }

    [Theory]
    [InlineData("<<walk_to $self pier 2.5>>", "$self")]
    [InlineData("<<walk_to {$self} pier 2.5>>", "$self")]
    [InlineData("<<grant_buff $party_leader 2>>", "$party_leader")]
    [InlineData("<<grant_buff {$party_leader} 2>>", "$party_leader")]
    public void MissingDynamicBinding_InExecuteOrSnapToFinalCommand_FailLoudFaults_SafeFallbackGracefullyAborts(
        string commandLine,
        string expectedBinding)
    {
        var script = $$"""
            title: CriticalCmdBinding
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Before critical command. #line:before
            {{commandLine}}
            Boatman: Should not be reached. #line:unreachable
            ===
            """;

        var bundle = CompileOrThrow(script, "critical_cmd.yarn");

        // 1. FailLoud -> Faulted at line 6 with exact doc and binding name.
        using (var loud = new NarrativeStepper(
            bundle,
            "CriticalCmdBinding",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            Assert.Equal(NarrativeStepKind.Line, loud.Step().Kind);
            Assert.True(loud.AdvanceLine());

            var fault = loud.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.NotNull(fault.FaultDiagnostic);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic.Code);
            Assert.Equal("critical_cmd.yarn", fault.FaultDiagnostic.DocumentName);
            Assert.Equal(6, fault.FaultDiagnostic.Line);
            Assert.Contains(expectedBinding, fault.FaultDiagnostic.Message, StringComparison.Ordinal);
        }

        // 2. SafeFallback -> records structured diagnostic and gracefully transitions to Aborted.
        using (var safe = new NarrativeStepper(
            bundle,
            "CriticalCmdBinding",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback,
            }))
        {
            Assert.Equal(NarrativeStepKind.Line, safe.Step().Kind);
            Assert.True(safe.AdvanceLine());

            var aborted = safe.Step();
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.True(aborted.IsTerminal);
            Assert.Null(aborted.FaultDiagnostic);
            Assert.NotNull(aborted.AbortReason);
            Assert.Contains(expectedBinding, aborted.AbortReason, StringComparison.Ordinal);

            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, diag.Code);
            Assert.Equal("critical_cmd.yarn", diag.DocumentName);
            Assert.Equal(6, diag.Line);
            Assert.Contains(expectedBinding, diag.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MissingOrInvalidDynamicBinding_InQueryEvaluation_ReportsExactQueryLineAndBindingNameUnderBothPolicies()
    {
        var bundle = CompileOrThrow("""
            title: QueryBinding
            context: Exploration
            scene: ferry_dock
            ---
            <<if actor_hp_below($self, 50)>>
                Self is healthy or hurt. #line:q1
            <<endif>>
            <<if actor_hp_below($party_leader, 25)>>
                Leader is low. #line:q2
            <<endif>>
            ===
            """, "query_scene.yarn");

        var queryCalls = 0;
        var handlers = new Dictionary<string, NarrativeQueryHandler>
        {
            ["actor_hp_below"] = args =>
            {
                queryCalls++;
                return NarrativeValue.FromBool(false);
            },
        };

        // $self is valid, but $party_leader on line 8 is missing!
        var partialBindings = new Dictionary<string, NarrativeValue>
        {
            ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
        };

        // 1. FailLoud: 1st query ($self) succeeds, 2nd query ($party_leader) faults at line 8!
        using (var loud = new NarrativeStepper(
            bundle,
            "QueryBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = partialBindings,
                QueryHandlers = handlers,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var fault = loud.Step();
            Assert.Equal(1, queryCalls);
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.NotNull(fault.FaultDiagnostic);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic.Code);
            Assert.Equal("query_scene.yarn", fault.FaultDiagnostic.DocumentName);
            Assert.Equal(8, fault.FaultDiagnostic.Line);
            Assert.Contains("$party_leader", fault.FaultDiagnostic.Message, StringComparison.Ordinal);
        }

        // 2. SafeFallback: 1st query ($self) succeeds, 2nd query ($party_leader) records diagnostic & gracefully aborts!
        queryCalls = 0;
        using (var safe = new NarrativeStepper(
            bundle,
            "QueryBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = partialBindings,
                QueryHandlers = handlers,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback,
            }))
        {
            var aborted = safe.Step();
            Assert.Equal(1, queryCalls);
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.NotNull(aborted.AbortReason);
            Assert.Contains("$party_leader", aborted.AbortReason, StringComparison.Ordinal);

            var diag = Assert.Single(safe.Diagnostics);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, diag.Code);
            Assert.Equal("query_scene.yarn", diag.DocumentName);
            Assert.Equal(8, diag.Line);
            Assert.Contains("$party_leader", diag.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InvalidDynamicBindingValues_WhitespaceWrongTypeWrongDomainOrUnknownCatalogRef_AreDetectedUnderBothPolicies()
    {
        var bundle = CompileOrThrow("""
            title: InvalidValues
            context: Exploration
            scene: ferry_dock
            ---
            <<face $self north>>
            <<if actor_hp_below($party_leader, 50)>>
                Low HP! #line:low_hp
            <<endif>>
            Done. #line:done
            ===
            """, "invalid_vals.yarn");

        var catalog = CreateCatalog();
        var handlers = new Dictionary<string, NarrativeQueryHandler>
        {
            ["actor_hp_below"] = _ => NarrativeValue.FromBool(false),
        };

        // Case A: $self is whitespace (in Skip command), $party_leader is valid.
        // SafeFallback skips `face` with diagnostic and completes!
        using (var safeWhitespace = new NarrativeStepper(
            bundle,
            "InvalidValues",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromString("   "),
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
                QueryHandlers = handlers,
                ReferenceCatalog = catalog,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback,
            }))
        {
            var line = safeWhitespace.Step();
            Assert.Equal(NarrativeStepKind.Line, line.Kind);
            Assert.Equal("line:done", line.Line!.LineId);
            var diag = Assert.Single(safeWhitespace.Diagnostics);
            Assert.Equal(5, diag.Line);
            Assert.Contains("$self", diag.Message, StringComparison.Ordinal);
        }

        // Case B: $self has wrong type (Int instead of Actor reference), $party_leader is wrong domain (Item instead of Actor).
        // Under FailLoud, line 5 ($self) faults immediately.
        using (var loudWrongType = new NarrativeStepper(
            bundle,
            "InvalidValues",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromInt(42),
                    ["$party_leader"] = NarrativeValue.FromReference(ItemDomain, "ferry_ticket"),
                },
                QueryHandlers = handlers,
                ReferenceCatalog = catalog,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var fault = loudWrongType.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic?.Code);
            Assert.Equal(5, fault.FaultDiagnostic?.Line);
            Assert.Contains("$self", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }

        // Under SafeFallback, line 5 ($self wrong type on Skip cmd) is skipped with diagnostic, then line 6 ($party_leader wrong domain on Query) aborts with 2nd diagnostic!
        using (var safeWrongDomain = new NarrativeStepper(
            bundle,
            "InvalidValues",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromInt(42),
                    ["$party_leader"] = NarrativeValue.FromReference(ItemDomain, "ferry_ticket"),
                },
                QueryHandlers = handlers,
                ReferenceCatalog = catalog,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback,
            }))
        {
            var aborted = safeWrongDomain.Step();
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.Equal(2, safeWrongDomain.Diagnostics.Count);
            Assert.Equal(5, safeWrongDomain.Diagnostics[0].Line);
            Assert.Contains("$self", safeWrongDomain.Diagnostics[0].Message, StringComparison.Ordinal);
            Assert.Equal(6, safeWrongDomain.Diagnostics[1].Line);
            Assert.Contains("$party_leader", safeWrongDomain.Diagnostics[1].Message, StringComparison.Ordinal);
        }

        // Case C: $self is syntactically valid Actor reference, but does NOT exist in runtime ReferenceCatalog for scene=ferry_dock!
        using (var loudMissingInCatalog = new NarrativeStepper(
            bundle,
            "InvalidValues",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "ghost_npc"),
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
                QueryHandlers = handlers,
                ReferenceCatalog = catalog,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var fault = loudMissingInCatalog.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic?.Code);
            Assert.Equal(5, fault.FaultDiagnostic?.Line);
            Assert.Contains("$self", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
            Assert.Contains("ghost_npc", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void MissingScalarDynamicBinding_IsDetectedDespiteYarnDefaultZero_WhileExplicitZeroSucceeds()
    {
        var bundle = CompileOrThrow("""
            title: ScalarBinding
            context: Exploration
            scene: ferry_dock
            ---
            <<if check_tier($difficulty_tier)>>
                High tier. #line:high
            <<endif>>
            <<grant_buff $self $difficulty_tier>>
            ===
            """, "scalar_binding.yarn");

        var handlers = new Dictionary<string, NarrativeQueryHandler>
        {
            ["check_tier"] = args => NarrativeValue.FromBool(args[0].AsInt() > 0),
        };

        // 1. $difficulty_tier omitted -> Yarn Program.InitialValues has 0f, yet stepper detects it was never bound!
        using (var missing = new NarrativeStepper(
            bundle,
            "ScalarBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
                QueryHandlers = handlers,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var fault = missing.Step();
            Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, fault.FaultDiagnostic?.Code);
            Assert.Equal(5, fault.FaultDiagnostic?.Line);
            Assert.Contains("$difficulty_tier", fault.FaultDiagnostic?.Message, StringComparison.Ordinal);
        }

        // 2. $difficulty_tier explicitly bound to 0 -> succeeds cleanly!
        using (var boundZero = new NarrativeStepper(
            bundle,
            "ScalarBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                    ["$difficulty_tier"] = NarrativeValue.FromInt(0),
                },
                QueryHandlers = handlers,
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
            }))
        {
            var cmd = boundZero.Step();
            Assert.Equal(NarrativeStepKind.Command, cmd.Kind);
            Assert.Equal("grant_buff", cmd.Command!.CommandName);
            Assert.Equal(0, cmd.Command.Arguments[1].AsInt());
            Assert.Empty(boundZero.Diagnostics);
        }
    }
}
