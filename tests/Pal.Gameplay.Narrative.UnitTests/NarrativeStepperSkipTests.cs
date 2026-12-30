using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeStepperSkipTests
{
    private static readonly NarrativeContextId Exploration = new("Exploration");
    private static readonly NarrativeContextId Battle = new("Battle");

    private static readonly NarrativeReferenceDomainId ItemDomain = new("Item");
    private static readonly NarrativeReferenceDomainId FlagDomain = new("Flag");
    private static readonly NarrativeReferenceDomainId ActorDomain = new("Actor");
    private static readonly NarrativeReferenceDomainId WaypointDomain = new("Waypoint");
    private static readonly NarrativeReferenceDomainId SceneDomain = new("Scene");

    private static NarrativeSchemaRegistry CreateSchema() =>
        new NarrativeSchemaRegistryBuilder()
            .RegisterContext(Exploration)
            .RegisterContext(Battle)
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(ItemDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(FlagDomain))
            .RegisterReferenceDomain(NarrativeReferenceDomainSpec.Global(SceneDomain))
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
            .RegisterDynamicBinding(new NarrativeDynamicBindingSchema("$self", NarrativeValueType.Reference(ActorDomain)))
            .Build();

    private static InMemoryReferenceCatalog CreateCatalog() =>
        new InMemoryReferenceCatalogBuilder()
            .AddGlobalRange(ItemDomain, ["ferry_ticket", "coin"])
            .AddGlobalRange(FlagDomain, ["boarded_ferry", "cutscene_done"])
            .AddGlobalRange(SceneDomain, ["harbor_east", "ferry_deck"])
            .AddScopedRange(ActorDomain, "scene", "ferry_dock", ["boatman", "hero"])
            .AddScopedRange(WaypointDomain, "scene", "ferry_dock", ["pier", "gangplank"])
            .Build();

    private static CompiledNarrativeBundle CompileOrThrow(string script, string docName = "skip_test.yarn")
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
    public void RequestSkip_ThreeStateSemantics_SkipsLinesAndSkipCommands_ExecutesMandatory_SnapsSnapToFinal()
    {
        var bundle = CompileOrThrow("""
            title: ThreeStateSkip
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: First line before skip. #line:l1
            <<face boatman east>>
            <<play_sfx "bell">>
            Boatman: Second line should be skipped. #line:l2
            <<walk_to $self pier 2.5>>
            Boatman: Third line should also be skipped. #line:l3
            <<give_item ferry_ticket -1>>
            <<play_sfx "splash">>
            <<set_flag boarded_ferry true>>
            Boatman: Final line skipped too. #line:l4
            ===
            """);

        var options = new NarrativeStepperOptions
        {
            InitialVariables = new Dictionary<string, NarrativeValue>
            {
                ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
            },
        };

        using var stepper = new NarrativeStepper(bundle, "ThreeStateSkip", options);

        var s1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, s1.Kind);
        Assert.False(s1.IsSkipMode);
        Assert.False(stepper.IsSkipMode);
        Assert.Equal("line:l1", s1.Line!.LineId);

        // Trigger Skip mid-line -> skips face, play_sfx, l2 and lands on SnapToFinal walk_to with IsSkipMode=true.
        var s2 = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, s2.Kind);
        Assert.True(s2.IsSkipMode);
        Assert.True(stepper.IsSkipMode);
        Assert.Equal("walk_to", s2.Command!.CommandName);
        Assert.Equal(NarrativeSkipBehavior.SnapToFinal, s2.Command.SkipBehavior);
        Assert.True(s2.Command.IsSkipMode);
        Assert.Equal("hero", s2.Command.Arguments[0].AsString());
        Assert.Equal("pier", s2.Command.Arguments[1].AsString());

        Assert.True(stepper.CompleteCommand(s2.Command.Token).IsAccepted);

        // Next step skips l3 and dispatches Execute command give_item.
        var s3 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, s3.Kind);
        Assert.True(s3.IsSkipMode);
        Assert.Equal("give_item", s3.Command!.CommandName);
        Assert.Equal(NarrativeSkipBehavior.Execute, s3.Command.SkipBehavior);
        Assert.Equal("ferry_ticket", s3.Command.Arguments[0].AsString());
        Assert.Equal(-1, s3.Command.Arguments[1].AsInt());
        Assert.True(s3.Command.Token > s2.Command.Token);

        Assert.True(stepper.CompleteCommand(s3.Command.Token).IsAccepted);

        // Next step skips play_sfx and dispatches Execute command set_flag.
        var s4 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, s4.Kind);
        Assert.True(s4.IsSkipMode);
        Assert.Equal("set_flag", s4.Command!.CommandName);
        Assert.Equal(NarrativeSkipBehavior.Execute, s4.Command.SkipBehavior);
        Assert.True(s4.Command.Token > s3.Command.Token);

        Assert.True(stepper.CompleteCommand(s4.Command.Token).IsAccepted);

        // Final line l4 is skipped and stepper finishes cleanly.
        var end = stepper.Step();
        Assert.Equal(NarrativeStepKind.Completed, end.Kind);
        Assert.False(end.IsSkipMode);
        Assert.False(stepper.IsSkipMode);
    }

    [Fact]
    public void RequestSkip_AutoExitsOnPlayerOptions_AndResumesNormalSteppingAfterChoice()
    {
        var bundle = CompileOrThrow("""
            title: SkipUntilOptions
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Skip me. #line:l1
            <<face boatman east>>
            -> Hidden option <<if false>> #line:opt_hidden
                Hidden branch. #line:h1
            -> Board now #line:opt_board
                <<face boatman north>>
                Boatman: Welcome aboard! #line:l2
            -> Stay behind #line:opt_stay
                Boatman: Maybe later. #line:l3
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "SkipUntilOptions");

        var s1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, s1.Kind);

        var optStep = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Options, optStep.Kind);
        Assert.False(optStep.IsSkipMode);
        Assert.False(stepper.IsSkipMode);
        Assert.Equal(2, optStep.Options.Count);

        // Calling RequestSkip while waiting on Options does not select an option or re-enter skip mode.
        var stillOpts = stepper.RequestSkip();
        Assert.Equal(optStep, stillOpts);
        Assert.False(stepper.IsSkipMode);

        Assert.True(stepper.SelectOption(0));

        // After option selection, normal stepping resumes (face and l2 are NOT skipped).
        var faceStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, faceStep.Kind);
        Assert.False(faceStep.IsSkipMode);
        Assert.Equal("face", faceStep.Command!.CommandName);
        Assert.False(faceStep.Command.IsSkipMode);

        Assert.True(stepper.CompleteCommand(faceStep.Command.Token).IsAccepted);

        var lineStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, lineStep.Kind);
        Assert.False(lineStep.IsSkipMode);
        Assert.Equal("line:l2", lineStep.Line!.LineId);
    }

    [Fact]
    public void RequestSkip_AutoExitsOnStopsSkipCommand_AndRefusesSkipWhileAwaitingIt()
    {
        var bundle = CompileOrThrow("""
            title: SkipUntilBoundary
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Skipped intro. #line:l1
            <<play_sfx "horn">>
            <<goto_scene ferry_deck>>
            <<play_sfx "waves">>
            Boatman: Arrived on deck! #line:l2
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "SkipUntilBoundary");

        Assert.Equal(NarrativeStepKind.Line, stepper.Step().Kind);

        var boundaryStep = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, boundaryStep.Kind);
        Assert.Equal("goto_scene", boundaryStep.Command!.CommandName);
        Assert.True(boundaryStep.Command.StopsSkip);
        Assert.False(boundaryStep.IsSkipMode);
        Assert.False(boundaryStep.Command.IsSkipMode);
        Assert.False(stepper.IsSkipMode);

        // RequestSkip while awaiting a StopsSkip command must not invalidate token or re-enter skip mode.
        var stillBoundary = stepper.RequestSkip();
        Assert.Equal(boundaryStep, stillBoundary);
        Assert.False(stepper.IsSkipMode);

        Assert.True(stepper.CompleteCommand(boundaryStep.Command.Token).IsAccepted);

        // Subsequent presentation command and line execute normally (not skipped).
        var sfxStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, sfxStep.Kind);
        Assert.Equal("play_sfx", sfxStep.Command!.CommandName);
        Assert.False(sfxStep.IsSkipMode);

        Assert.True(stepper.CompleteCommand(sfxStep.Command.Token).IsAccepted);

        var l2 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, l2.Kind);
        Assert.Equal("line:l2", l2.Line!.LineId);
        Assert.False(l2.IsSkipMode);
    }

    [Fact]
    public void RequestSkip_AutoExitsWhenEnteringUnskippableNode_AndBlocksSkipInsideIt()
    {
        var bundle = CompileOrThrow("""
            title: SkippableIntro
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Skippable intro line. #line:intro_1
            <<play_sfx "wind">>
            <<jump CriticalReveal>>
            ===
            title: CriticalReveal
            context: Exploration
            scene: ferry_dock
            tags: unskippable
            ---
            <<face boatman west>>
            Boatman: You must hear this secret! #line:secret_1
            <<jump SkippableOutro>>
            ===
            title: SkippableOutro
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Outro line 1. #line:outro_1
            Boatman: Outro line 2. #line:outro_2
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "SkippableIntro");

        Assert.Equal(NarrativeStepKind.Line, stepper.Step().Kind);

        // Skip fast-forwards through SkippableIntro and automatically exits Skip upon entering CriticalReveal.
        var revealCmd = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, revealCmd.Kind);
        Assert.Equal("CriticalReveal", revealCmd.CurrentNodeTitle);
        Assert.Equal("face", revealCmd.Command!.CommandName);
        Assert.False(revealCmd.IsSkipMode);
        Assert.False(revealCmd.Command.IsSkipMode);
        Assert.False(stepper.IsSkipMode);

        // Calling RequestSkip inside an unskippable node must be a no-op (does not skip or invalidate token).
        Assert.Equal(revealCmd, stepper.RequestSkip());
        Assert.True(stepper.CompleteCommand(revealCmd.Command.Token).IsAccepted);

        var secretLine = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, secretLine.Kind);
        Assert.Equal("line:secret_1", secretLine.Line!.LineId);
        Assert.False(secretLine.IsSkipMode);

        // Calling RequestSkip on a line inside an unskippable node must also be a no-op.
        Assert.Equal(secretLine, stepper.RequestSkip());
        Assert.False(stepper.IsSkipMode);

        Assert.True(stepper.AdvanceLine());

        // Entering SkippableOutro allows RequestSkip again.
        var outro1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, outro1.Kind);
        Assert.Equal("SkippableOutro", outro1.CurrentNodeTitle);
        Assert.Equal("line:outro_1", outro1.Line!.LineId);

        var done = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Completed, done.Kind);
    }

    [Fact]
    public void RequestSkip_DetourReturnIntoUnskippableParent_AutoExitsSkipMode()
    {
        var bundle = CompileOrThrow("""
            title: UnskippableParent
            context: Exploration
            scene: ferry_dock
            tags: unskippable
            ---
            <<detour SkippableChild>>
            Boatman: Back in unskippable parent! #line:parent_after
            ===
            title: SkippableChild
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Child line 1. #line:child_1
            Boatman: Child line 2. #line:child_2
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "UnskippableParent");

        var child1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, child1.Kind);
        Assert.Equal("SkippableChild", child1.CurrentNodeTitle);

        // RequestSkip inside SkippableChild skips child_2, returns to UnskippableParent, and auto-exits Skip!
        var parentLine = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Line, parentLine.Kind);
        Assert.Equal("UnskippableParent", parentLine.CurrentNodeTitle);
        Assert.Equal("line:parent_after", parentLine.Line!.LineId);
        Assert.False(parentLine.IsSkipMode);
        Assert.False(stepper.IsSkipMode);
    }

    [Fact]
    public void RequestSkip_MidSkipCommand_ImmediatelyInvalidatesOldToken_FastForwards_AndRejectsLateReceiptAsStale()
    {
        var bundle = CompileOrThrow("""
            title: MidSkipCommand
            context: Exploration
            scene: ferry_dock
            ---
            <<face boatman east>>
            Boatman: Line skipped after mid-command skip. #line:l1
            <<set_flag cutscene_done true>>
            Boatman: Tail line skipped. #line:l2
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "MidSkipCommand");

        var faceStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, faceStep.Kind);
        Assert.Equal("face", faceStep.Command!.CommandName);
        var staleFaceToken = faceStep.Command.Token;

        // Player triggers Skip while `face` animation is still mid-flight.
        var flagStep = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, flagStep.Kind);
        Assert.True(flagStep.IsSkipMode);
        Assert.Equal("set_flag", flagStep.Command!.CommandName);
        Assert.True(flagStep.Command.Token > staleFaceToken);

        // Late completion receipt from the cancelled `face` animation is rejected as StaleToken and ignored.
        var lateReceipt = stepper.CompleteCommand(staleFaceToken);
        Assert.False(lateReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, lateReceipt.Status);
        Assert.Equal(flagStep.Command.Token, lateReceipt.ExpectedToken);
        Assert.Equal(flagStep, stepper.Step());

        Assert.True(stepper.CompleteCommand(flagStep.Command.Token).IsAccepted);
        Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
    }

    [Fact]
    public void RequestSkip_MidSkipCommandToCompleted_StillRejectsLateReceiptAsStaleToken()
    {
        var bundle = CompileOrThrow("""
            title: MidSkipCommandToEnd
            context: Exploration
            scene: ferry_dock
            ---
            <<play_sfx "long_chime">>
            Boatman: Skipped closing line. #line:end_1
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "MidSkipCommandToEnd");

        var sfxStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, sfxStep.Kind);
        var oldToken = sfxStep.Command!.Token;

        var done = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Completed, done.Kind);

        var lateReceipt = stepper.CompleteCommand(oldToken);
        Assert.False(lateReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, lateReceipt.Status);
    }

    [Fact]
    public void RequestSkip_MidSnapToFinalCommand_InvalidatesOldToken_RedispatchesWithIsSkipModeTrue_AndRejectsLateReceipt()
    {
        var bundle = CompileOrThrow("""
            title: MidWalkSkip
            context: Exploration
            scene: ferry_dock
            ---
            <<walk_to $self pier 2.0>>
            Boatman: Arrived! #line:arrived
            <<set_flag boarded_ferry true>>
            ===
            """);

        var options = new NarrativeStepperOptions
        {
            InitialVariables = new Dictionary<string, NarrativeValue>
            {
                ["$self"] = NarrativeValue.FromReference(ActorDomain, "hero"),
            },
        };

        using var stepper = new NarrativeStepper(bundle, "MidWalkSkip", options);

        var walkNormal = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, walkNormal.Kind);
        Assert.Equal("walk_to", walkNormal.Command!.CommandName);
        Assert.False(walkNormal.IsSkipMode);
        Assert.False(walkNormal.Command.IsSkipMode);
        var oldWalkToken = walkNormal.Command.Token;

        // Player hits Skip while character is halfway to pier.
        // Stepper invalidates old walk token and immediately re-dispatches walk_to with IsSkipMode=true and a new monotonic token.
        var walkSnap = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, walkSnap.Kind);
        Assert.True(walkSnap.IsSkipMode);
        Assert.Equal("walk_to", walkSnap.Command!.CommandName);
        Assert.True(walkSnap.Command.IsSkipMode);
        Assert.True(walkSnap.Command.Token > oldWalkToken);

        // Second RequestSkip while already awaiting SnapToFinal in skip mode is idempotent.
        Assert.Equal(walkSnap, stepper.RequestSkip());

        // Late receipt from the cancelled slow walk animation is rejected as StaleToken.
        var lateReceipt = stepper.CompleteCommand(oldWalkToken);
        Assert.False(lateReceipt.IsAccepted);
        Assert.Equal(NarrativeCommandReceiptStatus.StaleToken, lateReceipt.Status);
        Assert.Equal(walkSnap.Command.Token, lateReceipt.ExpectedToken);

        // Host snaps hero to pier and submits new token -> skips line and dispatches set_flag.
        Assert.True(stepper.CompleteCommand(walkSnap.Command.Token).IsAccepted);
        var flagStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, flagStep.Kind);
        Assert.True(flagStep.IsSkipMode);
        Assert.Equal("set_flag", flagStep.Command!.CommandName);
    }

    [Fact]
    public void RequestSkip_MidExecuteCommand_EnablesSkipWithoutDroppingMandatoryCommand()
    {
        var bundle = CompileOrThrow("""
            title: MidExecuteSkip
            context: Exploration
            scene: ferry_dock
            ---
            <<give_item ferry_ticket -1>>
            Boatman: Skipped line after mandatory execute. #line:after_exec
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "MidExecuteSkip");

        var execStep = stepper.Step();
        Assert.Equal(NarrativeStepKind.Command, execStep.Kind);
        Assert.Equal("give_item", execStep.Command!.CommandName);
        var token = execStep.Command.Token;

        // RequestSkip while awaiting mandatory Execute command enters skip mode but keeps awaiting its receipt.
        var stillExec = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Command, stillExec.Kind);
        Assert.True(stillExec.IsSkipMode);
        Assert.True(stepper.IsSkipMode);
        Assert.Equal(token, stillExec.Command!.Token);

        // Host completes mandatory Execute command -> immediately skips the following line to Completed.
        Assert.True(stepper.CompleteCommand(token).IsAccepted);
        Assert.Equal(NarrativeStepKind.Completed, stepper.Step().Kind);
    }

    [Fact]
    public void RequestSkip_OnWaitlessUnderSkipLineLoop_StillTriggersInfiniteLoopProtection()
    {
        var bundle = CompileOrThrow("""
            title: LineLoop
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Infinite line. #line:inf
            <<jump LineLoop>>
            ===
            """);

        using var stepper = new NarrativeStepper(bundle, "LineLoop");

        var l1 = stepper.Step();
        Assert.Equal(NarrativeStepKind.Line, l1.Kind);

        var fault = stepper.RequestSkip();
        Assert.Equal(NarrativeStepKind.Faulted, fault.Kind);
        Assert.False(fault.IsSkipMode);
        Assert.Equal(NarrativeDiagnosticCodes.InfiniteLoopDetected, fault.FaultDiagnostic?.Code);
    }
}
