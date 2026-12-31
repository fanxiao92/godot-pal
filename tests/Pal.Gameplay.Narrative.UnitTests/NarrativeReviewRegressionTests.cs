using Xunit;
using static Pal.Gameplay.Narrative.UnitTests.NarrativeTestFixtures;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeReviewRegressionTests
{
    private static NarrativeSchemaRegistry CreateRegressionSchema() =>
        CreateBaseSchemaBuilder(
            includePlaySfx: true,
            includeGrantBuff: true,
            includeActorHpBelow: true,
            includeCheckTier: true)
            .RegisterCommand(new NarrativeCommandSchema(
                "show_toast",
                [new NarrativeParameterSpec("message", NarrativeValueType.String)],
                [Exploration, Battle],
                NarrativeSkipBehavior.Skip))
            .RegisterCommand(new NarrativeCommandSchema(
                "show_toast_tagged",
                [
                    new NarrativeParameterSpec("message", NarrativeValueType.String),
                    new NarrativeParameterSpec("duration", NarrativeValueType.Int),
                ],
                [Exploration, Battle],
                NarrativeSkipBehavior.Execute))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$msg", NarrativeValueType.String))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$difficulty_tier", NarrativeValueType.Int))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$elapsed_sec", NarrativeValueType.Float))
            .Build();

    private static InMemoryReferenceCatalog CreateRegressionCatalog() =>
        CreateBaseCatalogBuilder(
            flags: ["boarded_ferry", "branch_else", "branch_if"],
            dockActors: ["boatman", "hero", "ally"])
            .Build();

    [Fact]
    public void Stepper_UnderCustomQueuingSynchronizationContext_ExecutesPullTransitionsSynchronouslyWithoutPosting()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();
        var bundle = CompileOrThrow("""
            title: SyncContextFlow
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: First line. #line:sc_01
            -> Choose route A #line:sc_opt_a
                <<face $self east>>
                Boatman: After face. #line:sc_02
                <<walk_to $self pier 2.0>>
                Boatman: Skipped tail. #line:sc_03
            -> Choose route B #line:sc_opt_b
                Boatman: Route B. #line:sc_04
            ===
            """, schema, catalog);

        var syncCtx = new QueuingSynchronizationContext();
        var previous = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(syncCtx);
        try
        {
            var options = new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            };

            using var stepper = new NarrativeStepper(bundle, "SyncContextFlow", options);

            var line1 = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, line1.Kind);
            Assert.Equal("line:sc_01", line1.Line!.LineId);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);

            Assert.True(stepper.AdvanceLine());
            var opts = stepper.Step();
            Assert.Equal(NarrativeStepKind.Options, opts.Kind);
            Assert.Equal(2, opts.Options.Count);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);

            Assert.True(stepper.SelectOption(0));
            var cmd1 = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, cmd1.Kind);
            Assert.Equal("face", cmd1.Command!.CommandName);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);

            var receipt1 = stepper.CompleteCommand(cmd1.Command.Token);
            Assert.Equal(NarrativeCommandReceiptStatus.Accepted, receipt1.Status);
            var line2 = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, line2.Kind);
            Assert.Equal("line:sc_02", line2.Line!.LineId);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);

            // RequestSkip must also resume synchronously inline without posting to SynchronizationContext.
            var walkSnap = stepper.RequestSkip();
            Assert.Equal(NarrativeStepKind.Command, walkSnap.Kind);
            Assert.Equal("walk_to", walkSnap.Command!.CommandName);
            Assert.True(walkSnap.Command.IsSkipMode);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);

            var receipt2 = stepper.CompleteCommand(walkSnap.Command.Token);
            Assert.Equal(NarrativeCommandReceiptStatus.Accepted, receipt2.Status);
            var completed = stepper.Step();
            Assert.Equal(NarrativeStepKind.Completed, completed.Kind);
            Assert.Same(syncCtx, SynchronizationContext.Current);
            Assert.Equal(0, syncCtx.PostCount);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        // Cross-context switch test: Step 1 runs under syncCtxA, then Step 2 runs under a DIFFERENT syncCtxB.
        // Without SynchronizationContext suppression inside RunInVm, Yarn's captured awaiter would Post to syncCtxA!
        var syncCtxA = new QueuingSynchronizationContext();
        var syncCtxB = new QueuingSynchronizationContext();
        SynchronizationContext.SetSynchronizationContext(syncCtxA);
        try
        {
            using var stepper = new NarrativeStepper(
                bundle,
                "SyncContextFlow",
                new NarrativeStepperOptions
                {
                    ReferenceCatalog = catalog,
                    InitialVariables = new Dictionary<string, NarrativeValue>
                    {
                        ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                    },
                });

            var first = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, first.Kind);
            Assert.Equal(0, syncCtxA.PostCount);

            SynchronizationContext.SetSynchronizationContext(syncCtxB);
            Assert.True(stepper.AdvanceLine());
            var second = stepper.Step();
            Assert.Equal(NarrativeStepKind.Options, second.Kind);
            Assert.Equal(0, syncCtxA.PostCount);
            Assert.Equal(0, syncCtxB.PostCount);
            Assert.Same(syncCtxB, SynchronizationContext.Current);

            var aborted = stepper.Abort("host-cancel");
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.Equal(0, syncCtxA.PostCount);
            Assert.Equal(0, syncCtxB.PostCount);
            Assert.Same(syncCtxB, SynchronizationContext.Current);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }
    }

    [Fact]
    public void Query_IfElseBranches_WithDistinctAndUnboundDynamicBindings_ResolvesTakenElseBranch()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();
        var bundle = CompileOrThrow("""
            title: QueryBranchDisambiguation
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $flag = false>>
            <<if $flag>>
                <<if actor_hp_below($self, 50)>>
                    <<set_flag branch_if true>>
                <<endif>>
            <<else>>
                <<if actor_hp_below($party_leader, 50)>>
                    <<set_flag branch_else true>>
                <<endif>>
            <<endif>>
            ===
            """, schema, catalog);

        // Case 1: $self and $party_leader bound to distinct values -> else branch must pass $party_leader ("hero").
        var observedActors = new List<string>();
        using (var stepper = new NarrativeStepper(
            bundle,
            "QueryBranchDisambiguation",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "boatman"),
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["actor_hp_below"] = args =>
                    {
                        observedActors.Add(args[0].AsString());
                        return NarrativeValue.FromBool(true);
                    },
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("branch_else", step.Command!.Arguments[0].AsString());
            Assert.Equal(["hero"], observedActors);
        }

        // Case 2: untaken branch's $self is UNBOUND while taken branch's $party_leader is bound -> must NOT false-fault!
        observedActors.Clear();
        using (var stepper = new NarrativeStepper(
            bundle,
            "QueryBranchDisambiguation",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["actor_hp_below"] = args =>
                    {
                        observedActors.Add(args[0].AsString());
                        return NarrativeValue.FromBool(true);
                    },
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("branch_else", step.Command!.Arguments[0].AsString());
            Assert.Equal(["hero"], observedActors);
            Assert.Empty(stepper.Diagnostics);
        }

        // Case 3: taken branch's $party_leader is UNBOUND while untaken $self is bound -> must fault blaming $party_leader at else line!
        using (var stepper = new NarrativeStepper(
            bundle,
            "QueryBranchDisambiguation",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "boatman"),
                },
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["actor_hp_below"] = _ => NarrativeValue.FromBool(true),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.NotNull(step.FaultDiagnostic);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
            Assert.Contains("$party_leader", step.FaultDiagnostic.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("$self", step.FaultDiagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Query_Branch1LiteralVsBranch2UnboundScalarOrActorBinding_DisambiguatesAccurately()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();

        // Scalar literal (0) vs unbound scalar dynamic binding ($difficulty_tier whose Yarn default is also 0f).
        var scalarBundle = CompileOrThrow("""
            title: ScalarBranch
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $flag = false>>
            <<if $flag>>
                <<if check_tier(0)>>
                    <<set_flag branch_if true>>
                <<endif>>
            <<else>>
                <<if check_tier($difficulty_tier)>>
                    <<set_flag branch_else true>>
                <<endif>>
            <<endif>>
            ===
            """, schema, catalog);

        using (var failLoudStepper = new NarrativeStepper(
            scalarBundle,
            "ScalarBranch",
            new NarrativeStepperOptions
            {
                DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud,
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["check_tier"] = args => NarrativeValue.FromBool(args[0].AsInt() == 0),
                },
            }))
        {
            var step = failLoudStepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
            Assert.Contains("$difficulty_tier", step.FaultDiagnostic.Message, StringComparison.Ordinal);
        }

        // When $flag = true, literal check_tier(0) must succeed even when $difficulty_tier is unbound.
        using (var literalBranchStepper = new NarrativeStepper(
            scalarBundle,
            "ScalarBranch",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$flag"] = NarrativeValue.FromBool(true),
                },
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["check_tier"] = args => NarrativeValue.FromBool(args[0].AsInt() == 0),
                },
            }))
        {
            var step = literalBranchStepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("branch_if", step.Command!.Arguments[0].AsString());
        }

        // Actor literal ("boatman") vs unbound actor binding ($party_leader).
        var actorBundle = CompileOrThrow("""
            title: ActorBranch
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $flag = false>>
            <<if $flag>>
                <<if actor_hp_below("boatman", 50)>>
                    <<set_flag branch_if true>>
                <<endif>>
            <<else>>
                <<if actor_hp_below($party_leader, 50)>>
                    <<set_flag branch_else true>>
                <<endif>>
            <<endif>>
            ===
            """, schema, catalog);

        using (var stepper = new NarrativeStepper(
            actorBundle,
            "ActorBranch",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["actor_hp_below"] = _ => NarrativeValue.FromBool(true),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
            Assert.Contains("$party_leader", step.FaultDiagnostic.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Command_BracedIfElseBranches_ResolvesTakenBranchForDistinctAndUnboundBindings()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();
        var bundle = CompileOrThrow("""
            title: BracedCommandBranch
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $flag = false>>
            <<if $flag>>
                <<face {$self} east>>
            <<else>>
                <<face {$party_leader} east>>
            <<endif>>
            ===
            """, schema, catalog);

        // Case 1: distinct bound values -> must resolve $party_leader ("hero") at the <<else>> line.
        using (var stepper = new NarrativeStepper(
            bundle,
            "BracedCommandBranch",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "boatman"),
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("face", step.Command!.CommandName);
            Assert.Equal("hero", step.Command.Arguments[0].AsString());
            Assert.Equal(9, step.Command.SourceLine);
        }

        // Case 2: untaken $self is UNBOUND while taken $party_leader is bound -> must succeed cleanly!
        using (var stepper = new NarrativeStepper(
            bundle,
            "BracedCommandBranch",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("hero", step.Command!.Arguments[0].AsString());
            Assert.Equal(9, step.Command.SourceLine);
        }

        // Case 3: taken $party_leader is UNBOUND while untaken $self is bound -> must fault blaming $party_leader at line 9!
        using (var stepper = new NarrativeStepper(
            bundle,
            "BracedCommandBranch",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "boatman"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
            Assert.Contains("$party_leader", step.FaultDiagnostic.Message, StringComparison.Ordinal);
            Assert.Equal(9, step.FaultDiagnostic.Line);
        }

        // Case 4: equal bound values ($self == $party_leader == "hero") -> still resolves exact <<else>> line 9!
        using (var stepper = new NarrativeStepper(
            bundle,
            "BracedCommandBranch",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                    ["$party_leader"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal("hero", step.Command!.Arguments[0].AsString());
            Assert.Equal(9, step.Command.SourceLine);
        }
    }

    [Theory]
    [InlineData("<<show_toast {$msg}>>", "hello world")]
    [InlineData("<<show_toast {$msg}>>", "say \"hi\" \\ now")]
    [InlineData("<<show_toast {$msg}>>", "")]
    [InlineData("<<show_toast \"{$msg}\">>", "hello world")]
    [InlineData("<<show_toast \"{$msg}\">>", "say \"hi\" \\ now")]
    [InlineData("<<show_toast \"{$msg}\">>", "")]
    public void Command_BracedStringDynamicBinding_PreservesSpacesQuotesAndEmptyString(
        string commandLine,
        string runtimeMessage)
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();
        var bundle = CompileOrThrow($"""
            title: BracedStringToast
            context: Exploration
            scene: ferry_dock
            ---
            {commandLine}
            ===
            """, schema, catalog);

        using var stepper = new NarrativeStepper(
            bundle,
            "BracedStringToast",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$msg"] = NarrativeValue.FromString(runtimeMessage),
                },
            });

        var step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, step.Kind);
        Assert.Equal("show_toast", step.Command!.CommandName);
        Assert.Single(step.Command.Arguments);
        Assert.Equal(runtimeMessage, step.Command.Arguments[0].AsString());
    }

    [Theory]
    [InlineData("<<show_toast_tagged {$msg} 3>>", "two words \"quoted\"")]
    [InlineData("<<show_toast_tagged \"{$msg}\" 3>>", "two words \"quoted\"")]
    [InlineData("<<show_toast_tagged {$msg} 3>>", "")]
    [InlineData("<<show_toast_tagged \"{$msg}\" 3>>", "")]
    public void Command_BracedStringDynamicBindingWithTrailingArg_PreservesArityAndValues(
        string commandLine,
        string runtimeMessage)
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();
        var bundle = CompileOrThrow($"""
            title: BracedStringMultiArg
            context: Exploration
            scene: ferry_dock
            ---
            {commandLine}
            ===
            """, schema, catalog);

        using var stepper = new NarrativeStepper(
            bundle,
            "BracedStringMultiArg",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$msg"] = NarrativeValue.FromString(runtimeMessage),
                },
            });

        var step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, step.Kind);
        Assert.Equal("show_toast_tagged", step.Command!.CommandName);
        Assert.Equal(2, step.Command.Arguments.Count);
        Assert.Equal(runtimeMessage, step.Command.Arguments[0].AsString());
        Assert.Equal(3, step.Command.Arguments[1].AsInt());
    }

    [Fact]
    public void QuotedBracedDynamicBinding_StaticValidationAndRuntimePolicies_EnforceTypeReferenceDomainAndUnboundRules()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();

        // 1. Static validation: "{$self}" for ReferenceDomain(Actor) must PASS, while "{$difficulty_tier}" (Int) for String must FAIL.
        var validRefResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("ref.yarn", """
                title: QuotedRef
                context: Exploration
                scene: ferry_dock
                ---
                <<face "{$self}" east>>
                ===
                """)],
            schema,
            catalog);
        Assert.True(validRefResult.IsSuccess);

        var wrongTypeResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("wrong_type.yarn", """
                title: QuotedWrongType
                context: Exploration
                scene: ferry_dock
                ---
                <<show_toast "{$difficulty_tier}">>
                ===
                """)],
            schema,
            catalog);
        Assert.False(wrongTypeResult.IsSuccess);
        Assert.Contains(
            wrongTypeResult.Diagnostics,
            d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch && d.Message.Contains("$difficulty_tier", StringComparison.Ordinal));

        // 2. Runtime: unbound "{$msg}" must obey FailLoud and SafeFallback instead of silently resolving to "".
        var toastBundle = CompileOrThrow("""
            title: QuotedUnbound
            context: Exploration
            scene: ferry_dock
            ---
            <<show_toast_tagged "{$msg}" 2>>
            ===
            """, schema, catalog);

        using (var failLoud = new NarrativeStepper(
            toastBundle,
            "QuotedUnbound",
            new NarrativeStepperOptions { DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.FailLoud }))
        {
            var step = failLoud.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
            Assert.Contains("$msg", step.FaultDiagnostic.Message, StringComparison.Ordinal);
        }

        using (var safeFallback = new NarrativeStepper(
            toastBundle,
            "QuotedUnbound",
            new NarrativeStepperOptions { DynamicBindingFailurePolicy = NarrativeDynamicBindingFailurePolicy.SafeFallback }))
        {
            var step = safeFallback.Step();
            Assert.Equal(NarrativeStepKind.Aborted, step.Kind);
            var warn = Assert.Single(safeFallback.Diagnostics);
            Assert.Equal(NarrativeDiagnosticSeverity.Warning, warn.Severity);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, warn.Code);
            Assert.Contains("$msg", warn.Message, StringComparison.Ordinal);
        }

        // 3. Runtime: Int supplied for String binding {$msg} -> FailLoud faults.
        using (var wrongRuntimeType = new NarrativeStepper(
            toastBundle,
            "QuotedUnbound",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$msg"] = NarrativeValue.FromInt(42),
                },
            }))
        {
            var step = wrongRuntimeType.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
        }

        // 4. Runtime: "{$self}" ReferenceDomain validates against runtime IReferenceCatalog.
        using (var validRefStepper = new NarrativeStepper(
            validRefResult.Bundle!,
            "QuotedRef",
            new NarrativeStepperOptions
            {
                ReferenceCatalog = catalog,
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            }))
        {
            var step = validRefStepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal(NarrativeValueType.Reference(ActorDomain), step.Command!.Arguments[0].ValueType);
            Assert.Equal("hero", step.Command.Arguments[0].AsString());
        }
    }

    [Fact]
    public void ScriptDeclaredIntegerVariable_PassesStaticValidationAndRuntimeForIntParams_WhileFloatAndSchemaFloatFail()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();

        // Script-declared integer literals ($count = 3, $neg = -2) must pass static validation & runtime for Int params.
        var intBundle = CompileOrThrow("""
            title: ScriptIntVars
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $count = 3>>
            <<declare $neg = -2>>
            <<if check_tier($count)>>
                <<give_item ferry_ticket $count>>
                <<give_item ferry_ticket {$neg}>>
            <<endif>>
            ===
            """, schema, catalog);

        var observedTier = 0;
        using (var stepper = new NarrativeStepper(
            intBundle,
            "ScriptIntVars",
            new NarrativeStepperOptions
            {
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["check_tier"] = args =>
                    {
                        observedTier = args[0].AsInt();
                        return NarrativeValue.FromBool(true);
                    },
                },
            }))
        {
            var cmd1 = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, cmd1.Kind);
            Assert.Equal(3, observedTier);
            Assert.Equal(3, cmd1.Command!.Arguments[1].AsInt());

            Assert.Equal(NarrativeCommandReceiptStatus.Accepted, stepper.CompleteCommand(cmd1.Command.Token).Status);
            var cmd2 = stepper.Step();
            Assert.Equal(NarrativeStepKind.Command, cmd2.Kind);
            Assert.Equal(-2, cmd2.Command!.Arguments[1].AsInt());
        }

        // Script-declared float literal ($rate = 1.5) must FAIL static validation for Int params.
        var floatDeclResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("float_decl.yarn", """
                title: ScriptFloatVar
                context: Exploration
                scene: ferry_dock
                ---
                <<declare $rate = 1.5>>
                <<if check_tier($rate)>>
                    <<give_item ferry_ticket $rate>>
                <<endif>>
                ===
                """)],
            schema,
            catalog);
        Assert.False(floatDeclResult.IsSuccess);
        Assert.Equal(2, floatDeclResult.Diagnostics.Count(d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch));

        // Schema-declared Float dynamic binding ($elapsed_sec) must still FAIL static validation for Int params.
        var schemaFloatResult = NarrativeCompiler.Compile(
            [new NarrativeSourceDocument("schema_float.yarn", """
                title: SchemaFloatVar
                context: Exploration
                scene: ferry_dock
                ---
                <<if check_tier($elapsed_sec)>>
                    <<give_item ferry_ticket $elapsed_sec>>
                <<endif>>
                ===
                """)],
            schema,
            catalog);
        Assert.False(schemaFloatResult.IsSuccess);
        Assert.Equal(2, schemaFloatResult.Diagnostics.Count(d => d.Code == NarrativeDiagnosticCodes.DynamicBindingTypeMismatch));
    }

    [Fact]
    public void FloatToIntConversion_Rejects2147483648fOverflow_AndAcceptsExactInRangeBoundary()
    {
        var schema = CreateRegressionSchema();
        var catalog = CreateRegressionCatalog();

        // 1. Dynamic binding with 2147483648.0f for Int parameter must fault rather than overflow to int.MinValue.
        var bindingBundle = CompileOrThrow("""
            title: OverflowBinding
            context: Exploration
            scene: ferry_dock
            ---
            <<grant_buff hero $difficulty_tier>>
            ===
            """, schema, catalog);

        using (var stepper = new NarrativeStepper(
            bindingBundle,
            "OverflowBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$difficulty_tier"] = NarrativeValue.FromFloat(2147483648.0f),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic!.Code);
        }

        // 2. Query argument with 2147483648.0f via script assignment & schema-less compiled literal -> must fault rather than overflow to int.MinValue.
        var queryBundle = CompileOrThrow("""
            title: OverflowQuery
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $n = 0>>
            <<set $n = 2147483648>>
            <<if check_tier($n)>>
                <<set_flag branch_if true>>
            <<endif>>
            ===
            """, schema, catalog);

        var receivedQueryArgs = new List<int>();
        using (var stepper = new NarrativeStepper(
            queryBundle,
            "OverflowQuery",
            new NarrativeStepperOptions
            {
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["check_tier"] = args =>
                    {
                        receivedQueryArgs.Add(args[0].AsInt());
                        return NarrativeValue.FromBool(true);
                    },
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Empty(receivedQueryArgs);
        }

        // Also exercise NarrativeValue.TryFromYarnValue directly via a runtime-validated query literal 2147483648.0f
        // (compiled against a Float-typed query schema, executed under the Int-typed query schema).
        var floatQuerySchema = CreateBaseSchemaBuilder()
            .RegisterQuery(new NarrativeQuerySchema(
                "check_tier",
                [new NarrativeParameterSpec("tier", NarrativeValueType.Float)],
                NarrativeScalarType.Bool,
                [Exploration]))
            .Build();
        var rawQueryBundle = CompileOrThrow("""
            title: OverflowRawQuery
            context: Exploration
            scene: ferry_dock
            ---
            <<if check_tier(2147483648)>>
                <<set_flag branch_if true>>
            <<endif>>
            ===
            """, floatQuerySchema, catalog);

        using (var stepper = new NarrativeStepper(
            rawQueryBundle,
            "OverflowRawQuery",
            new NarrativeStepperOptions
            {
                Schema = schema,
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["check_tier"] = args =>
                    {
                        receivedQueryArgs.Add(args[0].AsInt());
                        return NarrativeValue.FromBool(true);
                    },
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeQueryFailed, step.FaultDiagnostic!.Code);
            Assert.Empty(receivedQueryArgs);
        }

        // 3. Exact in-range float boundaries (-2147483648.0f = int.MinValue and 2147483520.0f) must succeed cleanly.
        using (var minValueStepper = new NarrativeStepper(
            bindingBundle,
            "OverflowBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$difficulty_tier"] = NarrativeValue.FromFloat(-2147483648.0f),
                },
            }))
        {
            var step = minValueStepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal(int.MinValue, step.Command!.Arguments[1].AsInt());
        }

        using (var maxExactFloatStepper = new NarrativeStepper(
            bindingBundle,
            "OverflowBinding",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$difficulty_tier"] = NarrativeValue.FromFloat(2147483520.0f),
                },
            }))
        {
            var step = maxExactFloatStepper.Step();
            Assert.Equal(NarrativeStepKind.Command, step.Kind);
            Assert.Equal(2147483520, step.Command!.Arguments[1].AsInt());
        }
    }

    private sealed class QueuingSynchronizationContext : SynchronizationContext
    {
        public int PostCount { get; private set; }

        public override void Post(SendOrPostCallback d, object? state)
        {
            PostCount++;
            // Intentionally do NOT execute inline — mimics Godot/UI thread dispatcher queue.
        }
    }
}
