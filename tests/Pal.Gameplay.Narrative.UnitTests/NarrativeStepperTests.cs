using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeStepperTests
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
                "notify",
                [
                    new NarrativeParameterSpec("message", NarrativeValueType.String),
                    new NarrativeParameterSpec("urgent", NarrativeValueType.Bool),
                ],
                [Exploration, Battle],
                NarrativeSkipBehavior.Skip))
            .RegisterQuery(new NarrativeQuerySchema(
                "has_item",
                [new NarrativeParameterSpec("item", NarrativeValueType.Reference(ItemDomain))],
                NarrativeScalarType.Bool,
                [Exploration]))
            .RegisterQuery(new NarrativeQuerySchema(
                "get_party_size",
                [],
                NarrativeScalarType.Int,
                [Exploration, Battle]))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$self", NarrativeValueType.Reference(ActorDomain)))
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$party_leader", NarrativeValueType.Reference(ActorDomain)))
            .Build();

    private static InMemoryReferenceCatalog CreateCatalog() =>
        new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket", "coin"])
            .AddGlobalRange(FlagDomain, ["boarded_ferry", "quest_done"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .Build();

    private static CompiledNarrativeBundle CompileOrThrow(
        string script,
        NarrativeSchemaRegistry? schema = null,
        IReferenceCatalog? catalog = null,
        string docName = "test.yarn")
    {
        var doc = new NarrativeSourceDocument(docName, script);
        var result = schema is null
            ? NarrativeCompiler.Compile([doc])
            : NarrativeCompiler.Compile([doc], schema, catalog);

        Assert.True(
            result.IsSuccess,
            $"Expected compilation to succeed, got: {string.Join("; ", result.Diagnostics.Select(d => $"{d.Code}@{d.Line}: {d.Message}"))}");
        return result.Bundle!;
    }

    [Fact]
    public void Stepper_PullLifecycle_DeliversLineWithStableKeyMarkupAndIdempotentStep()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: Greeting
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $hero_name = "Xiaoyao">>
            Boatman: Welcome aboard, [b]{$hero_name}[/b]! #line:greet_01 #mood:friendly
            The river is calm today. #line:greet_02
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "Greeting");

        Assert.Equal(NarrativeStepKind.NotStarted, stepper.CurrentStep.Kind);
        Assert.False(stepper.AdvanceLine());
        Assert.False(stepper.SelectOption(0));

        var step1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, step1.Kind);
        Assert.Equal("Greeting", step1.CurrentNodeTitle);
        Assert.NotNull(step1.Line);
        Assert.Equal("line:greet_01", step1.Line.LineId);
        Assert.Equal("Boatman", step1.Line.Speaker);
        Assert.Equal("Welcome aboard, Xiaoyao!", step1.Line.Text);
        Assert.Equal("Boatman: Welcome aboard, [b]Xiaoyao[/b]!", step1.Line.RawText);
        Assert.Equal("Greeting", step1.Line.NodeTitle);
        Assert.Equal("test.yarn", step1.Line.DocumentName);
        Assert.True(step1.Line.SourceLine > 0);
        Assert.Contains("mood:friendly", step1.Line.Metadata);
        var boldAttr = Assert.Single(step1.Line.Attributes);
        Assert.Equal("b", boldAttr.Name);
        Assert.Equal("Welcome aboard, ".Length, boldAttr.Position);
        Assert.Equal("Xiaoyao".Length, boldAttr.Length);

        // Repeated Step() without AdvanceLine() is strictly idempotent.
        var step1Again = stepper.Step();
        Assert.Equal(step1, step1Again);

        // AdvanceLine() succeeds once, duplicate AdvanceLine() before Step() returns false.
        Assert.True(stepper.AdvanceLine());
        Assert.False(stepper.AdvanceLine());

        var step2 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, step2.Kind);
        Assert.NotNull(step2.Line);
        Assert.Equal("line:greet_02", step2.Line.LineId);
        Assert.Null(step2.Line.Speaker);
        Assert.Equal("The river is calm today.", step2.Line.Text);
        Assert.Empty(step2.Line.Attributes);

        Assert.True(stepper.AdvanceLine());
        var completed = stepper.Step();
        Assert.Equal(NarrativeStepKind.Completed, completed.Kind);
        Assert.True(completed.IsTerminal);
        Assert.Equal(completed, stepper.Step());
    }

    [Fact]
    public void Stepper_CommandReceiptToken_EnforcesMonotonicityAndRejectsDuplicateStaleInvalidAndOutOfStateTokens()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: TwoCommands
            context: Exploration
            scene: ferry_dock
            ---
            <<walk_to $self pier 2.5>>
            <<notify "Hello, \"world\"!" true>>
            Boatman: Done. #line:done_01
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(
            bundle,
            "TwoCommands",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
                },
            });

        // Submitting a token while NotStarted must be rejected without advancing.
        var beforeStartReceipt = stepper.CompleteCommand(new NarrativeCommandToken(1));
        Assert.False(beforeStartReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.NotAwaitingCommand, beforeStartReceipt.Status);
        Assert.Equal(NarrativeStepKind.NotStarted, stepper.CurrentStep.Kind);

        // First command: token == 1
        var cmd1Step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmd1Step.Kind);
        var cmd1 = cmd1Step.Command!;
        Assert.Equal(1, cmd1.Token.Value);
        Assert.Equal("walk_to", cmd1.CommandName);
        Assert.Equal(NarrativeSkipBehavior.SnapToFinal, cmd1.SkipBehavior);
        Assert.False(cmd1.StopsSkip);
        Assert.False(cmd1.IsSkipMode);
        Assert.Equal("test.yarn", cmd1.DocumentName);
        Assert.Equal(5, cmd1.SourceLine);
        Assert.Equal(3, cmd1.Arguments.Count);
        Assert.Equal("hero", cmd1.Arguments[0].AsString());
        Assert.Equal(ActorDomain, cmd1.Arguments[0].ValueType.ReferenceDomain);
        Assert.Equal("pier", cmd1.Arguments[1].AsString());
        Assert.Equal(2.5f, cmd1.Arguments[2].AsFloat());
        Assert.Equal("hero", cmd1.NamedArguments["actor"].AsString());

        // Invalid token (default/0) and future token (99) are rejected without advancing.
        var invalidReceipt = stepper.CompleteCommand(NarrativeCommandToken.Invalid);
        Assert.False(invalidReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.InvalidToken, invalidReceipt.Status);

        var futureReceipt = stepper.CompleteCommand(new NarrativeCommandToken(99));
        Assert.False(futureReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.InvalidToken, futureReceipt.Status);
        Assert.Equal(cmd1Step, stepper.Step());

        // Valid completion of token 1.
        var accept1 = stepper.CompleteCommand(cmd1.Token);
        Assert.True(accept1.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.Accepted, accept1.Status);
        Assert.Equal(cmd1.Token, accept1.ExpectedToken);

        // Duplicate submission of token 1 before Step() is explicitly rejected and does not double-advance.
        var dup1 = stepper.CompleteCommand(cmd1.Token);
        Assert.False(dup1.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.DuplicateToken, dup1.Status);

        // Advance to second command: token strictly monotonically increases (2 > 1).
        var cmd2Step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmd2Step.Kind);
        var cmd2 = cmd2Step.Command!;
        Assert.True(cmd2.Token > cmd1.Token);
        Assert.Equal(2, cmd2.Token.Value);
        Assert.Equal("notify", cmd2.CommandName);
        Assert.Equal("Hello, \"world\"!", cmd2.Arguments[0].AsString());
        Assert.True(cmd2.Arguments[1].AsBool());

        // Stale old token (1) submitted while awaiting token 2 is rejected and leaves state intact.
        var stale1 = stepper.CompleteCommand(cmd1.Token);
        Assert.False(stale1.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, stale1.Status);
        Assert.Equal(cmd2.Token, stale1.ExpectedToken);
        Assert.Equal(cmd2Step, stepper.Step());

        // Complete token 2 -> advances to Line.
        Assert.True(stepper.CompleteCommand(cmd2.Token).IsAccepted);
        var lineStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, lineStep.Kind);

        // Submitting any token while awaiting a Line is rejected and leaves state intact.
        var outOfState = stepper.CompleteCommand(cmd2.Token);
        Assert.False(outOfState.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.NotAwaitingCommand, outOfState.Status);
        Assert.Equal(lineStep, stepper.Step());

        Assert.True(stepper.AdvanceLine());
        var done = stepper.Step();
        Assert.Equal(NarrativeStepKind.Completed, done.Kind);

        // Submitting token after Completed is also rejected.
        var afterComplete = stepper.CompleteCommand(cmd2.Token);
        Assert.False(afterComplete.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.NotAwaitingCommand, afterComplete.Status);
    }

    [Fact]
    public void Stepper_WaitlessSelfJumpInfiniteLoop_FaultsPromptlyWithoutHanging()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: LoopForever
            context: Exploration
            scene: ferry_dock
            ---
            <<jump LoopForever>>
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "LoopForever");

        var step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
        Assert.True(step.IsTerminal);
        Assert.NotNull(step.FaultDiagnostic);
        Assert.Equal(NarrativeDiagnosticSeverity.Error, step.FaultDiagnostic.Severity);
        Assert.Equal(NarrativeDiagnosticCodes.InfiniteLoopDetected, step.FaultDiagnostic.Code);
        Assert.Equal("LoopForever", step.FaultDiagnostic.NodeTitle);
        Assert.Equal("test.yarn", step.FaultDiagnostic.DocumentName);
        Assert.Equal(step, stepper.Step());
    }

    [Fact]
    public void Stepper_WaitlessPingPongNodesAndDetourLoop_FaultPromptly()
    {
        var schema = CreateSchema();
        var pingPongBundle = CompileOrThrow("""
            title: Ping
            context: Exploration
            scene: ferry_dock
            ---
            <<jump Pong>>
            ===
            title: Pong
            context: Exploration
            scene: ferry_dock
            ---
            <<jump Ping>>
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(pingPongBundle, "Ping"))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.InfiniteLoopDetected, step.FaultDiagnostic?.Code);
        }

        var detourBundle = CompileOrThrow("""
            title: DetourSpin
            context: Exploration
            scene: ferry_dock
            ---
            <<detour DetourSpin>>
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(detourBundle, "DetourSpin"))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.InfiniteLoopDetected, step.FaultDiagnostic?.Code);
        }
    }

    [Fact]
    public void Stepper_BoundedLoopWithYields_SucceedsWithoutFalseInfiniteLoopFault()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: BoundedLoop
            context: Exploration
            scene: ferry_dock
            ---
            <<declare $count = 0>>
            <<set $count = $count + 1>>
            Tick {$count} #line:tick
            <<if $count < 4>>
                <<jump BoundedLoop>>
            <<endif>>
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "BoundedLoop");
        var lines = new List<string>();
        while (true)
        {
            var step = stepper.Step();
            if (step.Kind == NarrativeStepKind.Line)
            {
                lines.Add(step.Line!.Text);
                Assert.True(stepper.AdvanceLine());
            }
            else
            {
                Assert.Equal(NarrativeStepKind.Completed, step.Kind);
                break;
            }
        }

        Assert.Equal(["Tick 1", "Tick 2", "Tick 3", "Tick 4"], lines);
        Assert.True(stepper.TryGetVariable("$count", out var countVal));
        Assert.Equal(4f, countVal.AsFloat());
    }

    [Fact]
    public void Stepper_Abort_ImmediatelyTransitionsToAbortedAndInvalidatesActiveCommandToken()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: Abortable
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Hold on. #line:hold
            <<walk_to hero pier 1.5>>
            Boatman: You should never see this. #line:never
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "Abortable");

        Assert.Equal(NarrativeStepKind.Line, stepper.Step().Kind);
        Assert.True(stepper.AdvanceLine());

        var cmdStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmdStep.Kind);
        var activeToken = cmdStep.Command!.Token;

        var aborted = stepper.Abort("player_interrupted");
        Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
        Assert.True(aborted.IsTerminal);
        Assert.Equal("player_interrupted", aborted.AbortReason);
        Assert.Equal(aborted, stepper.Step());

        // Active token from before abort is now rejected.
        var lateReceipt = stepper.CompleteCommand(activeToken);
        Assert.False(lateReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.NotAwaitingCommand, lateReceipt.Status);
    }

    [Fact]
    public void Stepper_SingleThreadAndNoReentrancy_EnforcedDuringQueryExecution()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: QueryCheck
            context: Exploration
            scene: ferry_dock
            ---
            <<if get_party_size() >= 2>>
                Party is full. #line:full
            <<endif>>
            ===
            """, schema, CreateCatalog());

        var callerThreadId = Environment.CurrentManagedThreadId;
        var queryThreadId = -1;
        NarrativeStepper? stepperRef = null;
        var reentrantBlocked = false;

        using var stepper = new NarrativeStepper(
            bundle,
            "QueryCheck",
            new NarrativeStepperOptions
            {
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["get_party_size"] = _ =>
                    {
                        queryThreadId = Environment.CurrentManagedThreadId;
                        try
                        {
                            stepperRef!.Step();
                        }
                        catch (InvalidOperationException)
                        {
                            reentrantBlocked = true;
                        }

                        return NarrativeValue.FromInt(3);
                    },
                },
            });
        stepperRef = stepper;

        var step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, step.Kind);
        Assert.Equal("Party is full.", step.Line!.Text);
        Assert.Equal(callerThreadId, queryThreadId);
        Assert.True(reentrantBlocked);
    }

    [Fact]
    public void Stepper_MissingOrThrowingQueryHandler_TransitionsToFaultedCleanly()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: MissingQuery
            context: Exploration
            scene: ferry_dock
            ---
            <<if has_item("ferry_ticket")>>
                Yes #line:yes
            <<endif>>
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(bundle, "MissingQuery"))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeQueryHandlerMissing, step.FaultDiagnostic?.Code);
        }

        using (var stepper = new NarrativeStepper(
            bundle,
            "MissingQuery",
            new NarrativeStepperOptions
            {
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["has_item"] = _ => throw new InvalidOperationException("inventory store offline"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeQueryFailed, step.FaultDiagnostic?.Code);
            Assert.Contains("inventory store offline", step.FaultDiagnostic?.Message);
        }
    }

    [Fact]
    public void Stepper_ConditionalOptions_FiltersUnavailableAndSupportsIndexAndIdSelection()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: OptionChoice
            context: Exploration
            scene: ferry_dock
            ---
            -> Hidden option <<if false>> #line:opt_hidden
                Picked hidden. #line:res_hidden
            -> Visible A <<if true>> #line:opt_a
                Picked A. #line:res_a
            -> Visible B #line:opt_b
                Picked B. #line:res_b
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(bundle, "OptionChoice"))
        {
            var optStep = stepper.Step();
            Assert.Equal(NarrativeStepKind.Options, optStep.Kind);
            Assert.Equal(2, optStep.Options.Count);
            Assert.Equal(3, optStep.AllOptions.Count);

            Assert.False(optStep.AllOptions[0].IsAvailable);
            Assert.Equal(-1, optStep.AllOptions[0].OptionIndex);

            Assert.Equal(0, optStep.Options[0].OptionIndex);
            Assert.Equal("line:opt_a", optStep.Options[0].LineId);
            Assert.Equal("Visible A", optStep.Options[0].Text);

            Assert.Equal(1, optStep.Options[1].OptionIndex);
            Assert.Equal("line:opt_b", optStep.Options[1].LineId);
            Assert.Equal("Visible B", optStep.Options[1].Text);

            // Out-of-range index and unavailable ID are rejected without mutating state.
            Assert.False(stepper.SelectOption(-1));
            Assert.False(stepper.SelectOption(2));
            Assert.False(stepper.SelectOptionById(optStep.AllOptions[0].OptionId));

            // Select second available option ("Visible B") by OptionIndex.
            Assert.True(stepper.SelectOption(1));
            Assert.False(stepper.SelectOption(0)); // duplicate select rejected

            var res = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, res.Kind);
            Assert.Equal("Picked B.", res.Line!.Text);
        }

        // Also verify SelectOptionById selects the matching available option.
        using (var stepper = new NarrativeStepper(bundle, "OptionChoice"))
        {
            var optStep = stepper.Step();
            Assert.True(stepper.SelectOptionById(optStep.Options[0].OptionId));
            var res = stepper.Step();
            Assert.Equal(NarrativeStepKind.Line, res.Kind);
            Assert.Equal("Picked A.", res.Line!.Text);
        }
    }

    [Fact]
    public void Stepper_DetourReturn_RestoresNodeContextAndSourceLocations()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: MainScene
            context: Exploration
            scene: ferry_dock
            ---
            <<detour SideBeat>>
            <<walk_to hero gangplank 3.0>>
            ===
            title: SideBeat
            context: Exploration
            scene: ferry_dock
            ---
            <<face boatman north>>
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "MainScene");

        var cmd1Step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmd1Step.Kind);
        Assert.Equal("SideBeat", cmd1Step.Command!.NodeTitle);
        Assert.Equal("face", cmd1Step.Command.CommandName);
        Assert.Equal(12, cmd1Step.Command.SourceLine);
        Assert.True(stepper.CompleteCommand(cmd1Step.Command.Token).IsAccepted);

        var cmd2Step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmd2Step.Kind);
        Assert.Equal("MainScene", cmd2Step.Command!.NodeTitle);
        Assert.Equal("walk_to", cmd2Step.Command.CommandName);
        Assert.Equal(6, cmd2Step.Command.SourceLine);
        Assert.True(stepper.CompleteCommand(cmd2Step.Command.Token).IsAccepted);

        Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
    }

    [Fact]
    public void Stepper_SchemalessBundle_SupportsLinesCommandsAndVariableInspection()
    {
        var bundle = CompileOrThrow("""
            title: Simple
            ---
            <<declare $score = 10>>
            <<set $score = $score + 5>>
            <<custom_ping "ok" 42 true 1.5>>
            Score is {$score}. #line:score
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "Simple");

        var cmdStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, cmdStep.Kind);
        Assert.Equal("custom_ping", cmdStep.Command!.CommandName);
        Assert.Equal("ok", cmdStep.Command.Arguments[0].AsString());
        Assert.Equal(42, cmdStep.Command.Arguments[1].AsInt());
        Assert.True(cmdStep.Command.Arguments[2].AsBool());
        Assert.Equal(1.5f, cmdStep.Command.Arguments[3].AsFloat());
        Assert.True(stepper.CompleteCommand(cmdStep.Command.Token).IsAccepted);

        var lineStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, lineStep.Kind);
        Assert.Equal("Score is 15.", lineStep.Line!.Text);
        Assert.True(stepper.AdvanceLine());
        Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);

        Assert.True(stepper.TryGetVariable("$score", out var scoreVal));
        Assert.Equal(15f, scoreVal.AsFloat());
    }

    [Fact]
    public void Stepper_ConstructorValidationAndLifecycleEdgeCases_HandledCleanly()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: EdgeNode
            context: Exploration
            scene: ferry_dock
            ---
            Hero: [wave amp=2.5 speed=3 active=true tag="fast"]Hello[/wave]! #line:markup_01
            <<stop>>
            Hero: Unreachable after stop. #line:unreachable
            ===
            """, schema, CreateCatalog());

        Assert.Throws<ArgumentNullException>(() => new NarrativeStepper(null!, "EdgeNode"));
        Assert.Throws<ArgumentException>(() => new NarrativeStepper(bundle, "   "));
        Assert.Throws<ArgumentException>(() => new NarrativeStepper(bundle, "DoesNotExist"));
        Assert.Throws<ArgumentException>(() => new NarrativeStepper(
            bundle,
            "EdgeNode",
            new NarrativeStepperOptions
            {
                InitialVariables = new Dictionary<string, NarrativeValue>
                {
                    ["missing_dollar"] = NarrativeValue.FromBool(true),
                },
            }));

        // Abort before Step() transitions directly to Aborted without executing node.
        using (var abortBeforeStart = new NarrativeStepper(bundle, "EdgeNode"))
        {
            var aborted = abortBeforeStart.Abort("cancelled_early");
            Assert.Equal(NarrativeStepKind.Aborted, aborted.Kind);
            Assert.Equal("cancelled_early", aborted.AbortReason);
            Assert.Equal(aborted, abortBeforeStart.Step());
        }

        // Markup typed properties + built-in <<stop>> + Abort after Completed does not overwrite Completed.
        var stepper = new NarrativeStepper(bundle, "EdgeNode");
        var lineStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, lineStep.Kind);
        Assert.Equal("Hero", lineStep.Line!.Speaker);
        Assert.Equal("Hello!", lineStep.Line.Text);
        var wave = Assert.Single(lineStep.Line.Attributes);
        Assert.Equal("wave", wave.Name);
        Assert.Equal(2.5f, wave.Properties["amp"].AsFloat());
        Assert.Equal(3, wave.Properties["speed"].AsInt());
        Assert.True(wave.Properties["active"].AsBool());
        Assert.Equal("fast", wave.Properties["tag"].AsString());

        Assert.True(stepper.AdvanceLine());
        var completed = stepper.Step();
        Assert.Equal(NarrativeStepKind.Completed, completed.Kind);

        // Calling Abort on an already-Completed stepper preserves Completed.
        var stillCompleted = stepper.Abort("too_late");
        Assert.Equal(NarrativeStepKind.Completed, stillCompleted.Kind);

        // Dispose twice is safe; subsequent Step throws ObjectDisposedException.
        stepper.Dispose();
        stepper.Dispose();
        Assert.Throws<ObjectDisposedException>(() => stepper.Step());
    }

    [Fact]
    public void Stepper_AllOptionsUnavailable_ContinuesWithoutDeadlock()
    {
        var schema = CreateSchema();
        var bundle = CompileOrThrow("""
            title: AllHidden
            context: Exploration
            scene: ferry_dock
            ---
            -> Option A <<if false>> #line:a
                A #line:a_body
            -> Option B <<if false>> #line:b
                B #line:b_body
            Fallback narration. #line:after
            ===
            """, schema, CreateCatalog());

        using var stepper = new NarrativeStepper(bundle, "AllHidden");
        var step = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, step.Kind);
        Assert.Equal("line:after", step.Line!.LineId);
        Assert.Equal("Fallback narration.", step.Line.Text);
        Assert.True(stepper.AdvanceLine());
        Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
    }

    [Fact]
    public void Stepper_QueryReturnTypeMismatchAndUnresolvedDynamicBinding_FaultWithStructuredDiagnostics()
    {
        var schema = CreateSchema();
        var queryBundle = CompileOrThrow("""
            title: BadQueryReturn
            context: Exploration
            scene: ferry_dock
            ---
            <<if has_item("ferry_ticket")>>
                Ok #line:ok
            <<endif>>
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(
            queryBundle,
            "BadQueryReturn",
            new NarrativeStepperOptions
            {
                QueryHandlers = new Dictionary<string, NarrativeQueryHandler>
                {
                    ["has_item"] = _ => NarrativeValue.FromString("not_a_bool"),
                },
            }))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeQueryFailed, step.FaultDiagnostic?.Code);
        }

        var bindingBundle = CompileOrThrow("""
            title: UnboundActor
            context: Exploration
            scene: ferry_dock
            ---
            <<walk_to $self pier 2.0>>
            ===
            """, schema, CreateCatalog());

        using (var stepper = new NarrativeStepper(bindingBundle, "UnboundActor"))
        {
            var step = stepper.Step();
            Assert.Equal(NarrativeStepKind.Faulted, step.Kind);
            Assert.Equal(NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved, step.FaultDiagnostic?.Code);
            Assert.Equal("test.yarn", step.FaultDiagnostic?.DocumentName);
            Assert.Equal(5, step.FaultDiagnostic?.Line);
            Assert.Contains("$self", step.FaultDiagnostic?.Message);
        }
    }
}
