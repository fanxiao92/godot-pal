using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeCompilerTests
{
    [Fact]
    public void Compile_MultiDocumentBatchWithCrossDocumentJump_SucceedsAndReturnsImmutableBundle()
    {
        const string dockDoc = """
            title: FerryDock_Intro
            context: Exploration
            scene: ferry_dock
            tags: intro_cutscene unskippable
            ---
            Boatman: Ticket, please. #line:dock_001
            <<walk_to hero "pier" 2>>
            <<jump FerryDock_Board>>
            ===
            """;

        const string boardDoc = """
            title: FerryDock_Board
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: All aboard! #line:board_001
            <<fade_out 0.5>>
            ===
            """;

        var result = NarrativeCompiler.Compile(
        [
            new NarrativeSourceDocument("dock.yarn", dockDoc),
            new NarrativeSourceDocument("board.yarn", boardDoc),
        ]);

        Assert.True(result.IsSuccess);
        Assert.False(result.HasErrors);
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == NarrativeDiagnosticSeverity.Error);

        Assert.NotNull(result.Bundle);
        var bundle = result.Bundle!;
        Assert.Equal(["dock.yarn", "board.yarn"], bundle.DocumentNames);
        Assert.Equal(2, bundle.Nodes.Count);
        Assert.True(bundle.TryGetNode("FerryDock_Intro", out var intro));
        Assert.True(bundle.TryGetNode("FerryDock_Board", out var board));

        Assert.Equal("dock.yarn", intro.DocumentName);
        Assert.Equal("board.yarn", board.DocumentName);
        Assert.Contains("FerryDock_Board", intro.JumpTargets);

        // String table contains both explicit stable text keys
        Assert.True(bundle.StringTable.TryGetValue("line:dock_001", out var dockLine));
        Assert.Equal("Boatman: Ticket, please.", dockLine.Text);
        Assert.Equal("FerryDock_Intro", dockLine.NodeTitle);
        Assert.Equal("dock.yarn", dockLine.DocumentName);
        Assert.Equal(6, dockLine.Line);
        Assert.False(dockLine.IsImplicitTag);

        Assert.True(bundle.StringTable.TryGetValue("line:board_001", out var boardLine));
        Assert.Equal("Boatman: All aboard!", boardLine.Text);
        Assert.Equal("FerryDock_Board", boardLine.NodeTitle);
        Assert.Equal("board.yarn", boardLine.DocumentName);
        Assert.Equal(5, boardLine.Line);

        // Program is populated and defensively cloned so mutating a copy cannot corrupt the bundle
        var firstCopy = bundle.Program;
        Assert.True(firstCopy.Nodes.ContainsKey("FerryDock_Intro"));
        Assert.True(firstCopy.Nodes.ContainsKey("FerryDock_Board"));
        firstCopy.Nodes.Clear();

        var secondCopy = bundle.Program;
        Assert.True(secondCopy.Nodes.ContainsKey("FerryDock_Intro"));
        Assert.True(secondCopy.Nodes.ContainsKey("FerryDock_Board"));
        Assert.False(bundle.ProgramBytes.IsEmpty);
    }

    [Fact]
    public void Compile_ExportsNodeHeadersTagsCommandsAndLineNumbersAccurately()
    {
        const string explorationDoc = """
            title: Dock_Event
            context: Exploration
            scene: ferry_dock
            tags: cutscene unskippable
            author: writer_a
            ---
            <<declare $actor = "hero">>
            <<walk_to $actor "pier" 2>>
            Boatman: Ready? #line:dock_q
            -> Yes #line:dock_yes
                <<give_item "ferry_ticket" -1>>
                <<face {$actor} "north">>
            -> No #line:dock_no
                <<emote $actor "shake">>
            <<detour Dock_Outro>>
            ===
            title: Dock_Outro
            context: Battle
            map: ch03_harbor
            ---
            <<battle_vfx "slash" "enemy_01">>
            ===
            """;

        var result = NarrativeCompiler.Compile([new NarrativeSourceDocument("ferry.yarn", explorationDoc)]);

        Assert.True(result.IsSuccess, string.Join(" | ", result.Diagnostics));
        Assert.NotNull(result.Bundle);
        var bundle = result.Bundle!;
        Assert.Equal(2, bundle.Nodes.Count);

        var dockEvent = bundle.NodesByTitle["Dock_Event"];
        Assert.Equal("Dock_Event", dockEvent.Title);
        Assert.Equal("ferry.yarn", dockEvent.DocumentName);
        Assert.Equal("Exploration", dockEvent.Context);
        Assert.Equal("Exploration", dockEvent.Headers["context"]);
        Assert.Equal("ferry_dock", dockEvent.Headers["scene"]);
        Assert.Equal("writer_a", dockEvent.Headers["author"]);
        Assert.Equal(["cutscene", "unskippable"], dockEvent.Tags);
        Assert.Equal(["Dock_Outro"], dockEvent.JumpTargets);
        Assert.Equal(1, dockEvent.TitleLine);

        Assert.Equal(4, dockEvent.Commands.Count);

        Assert.Equal("walk_to", dockEvent.Commands[0].CommandName);
        Assert.Equal("walk_to $actor \"pier\" 2", dockEvent.Commands[0].RawText);
        Assert.Equal("ferry.yarn", dockEvent.Commands[0].DocumentName);
        Assert.Equal(8, dockEvent.Commands[0].Line);

        Assert.Equal("give_item", dockEvent.Commands[1].CommandName);
        Assert.Equal("give_item \"ferry_ticket\" -1", dockEvent.Commands[1].RawText);
        Assert.Equal(11, dockEvent.Commands[1].Line);

        Assert.Equal("face", dockEvent.Commands[2].CommandName);
        Assert.Contains("face", dockEvent.Commands[2].RawText, StringComparison.Ordinal);
        Assert.Equal(12, dockEvent.Commands[2].Line);
        Assert.Empty(dockEvent.Commands[2].Tags);

        Assert.Equal("emote", dockEvent.Commands[3].CommandName);
        Assert.Equal("emote $actor \"shake\"", dockEvent.Commands[3].RawText);
        Assert.Equal(14, dockEvent.Commands[3].Line);

        var dockOutro = bundle.NodesByTitle["Dock_Outro"];
        Assert.Equal("Battle", dockOutro.Context);
        Assert.Equal("ch03_harbor", dockOutro.Headers["map"]);
        Assert.Empty(dockOutro.Tags);
        Assert.Single(dockOutro.Commands);
        Assert.Equal("battle_vfx", dockOutro.Commands[0].CommandName);
        Assert.Equal(21, dockOutro.Commands[0].Line);
    }

    [Fact]
    public void Compile_SyntaxError_ReturnsDiagnosticWithDocumentNameAndExactOneBasedLine()
    {
        const string validDoc = """
            title: ValidNode
            ---
            Hello! #line:ok_1
            ===
            """;

        const string brokenDoc = """
            title: BrokenSyntax
            ---
            Line one. #line:b_1
            <<if $flag ==>>
            Line two. #line:b_2
            ===
            """;

        var result = NarrativeCompiler.Compile(
        [
            new NarrativeSourceDocument("valid.yarn", validDoc),
            new NarrativeSourceDocument("broken.yarn", brokenDoc),
        ]);

        Assert.False(result.IsSuccess);
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == NarrativeDiagnosticSeverity.Error && d.DocumentName == "broken.yarn" && d.Line == 4);
        Assert.False(string.IsNullOrWhiteSpace(error.Code));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Compile_DuplicateNodeTitlesAcrossDocuments_ReturnsErrorDiagnosticWithLocation()
    {
        const string docA = """
            title: SharedTitle
            ---
            First copy. #line:dup_1
            ===
            """;

        const string docB = """
            title: UniqueNode
            ---
            Ok. #line:dup_2
            ===
            title: SharedTitle
            ---
            Second copy. #line:dup_3
            ===
            """;

        var result = NarrativeCompiler.Compile(
        [
            new NarrativeSourceDocument("a.yarn", docA),
            new NarrativeSourceDocument("b.yarn", docB),
        ]);

        Assert.False(result.IsSuccess);
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);

        var errors = result.Diagnostics.Where(d => d.Severity == NarrativeDiagnosticSeverity.Error).ToArray();
        Assert.NotEmpty(errors);
        Assert.Contains(errors, e => e.DocumentName == "b.yarn" && e.Line == 5);
    }

    [Fact]
    public void Compile_BrokenJumpTarget_ReturnsErrorDiagnosticWithDocumentNameAndExactOneBasedLine()
    {
        const string doc = """
            title: Start
            ---
            Line before jump. #line:j_1
            <<jump MissingDestination>>
            ===
            """;

        var result = NarrativeCompiler.Compile([new NarrativeSourceDocument("jump.yarn", doc)]);

        Assert.False(result.IsSuccess, "Diagnostics: " + string.Join(" | ", result.Diagnostics));
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == NarrativeDiagnosticSeverity.Error);
        Assert.Equal("jump.yarn", error.DocumentName);
        Assert.Equal(4, error.Line);
        Assert.Contains("MissingDestination", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_BrokenDetourTarget_ReturnsErrorDiagnosticWithDocumentNameAndExactOneBasedLine()
    {
        const string doc = """
            title: Start
            ---
            Line before detour. #line:d_1
            <<detour MissingDetour>>
            ===
            """;

        var result = NarrativeCompiler.Compile([new NarrativeSourceDocument("detour.yarn", doc)]);

        Assert.False(result.IsSuccess);
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == NarrativeDiagnosticSeverity.Error);
        Assert.Equal("detour.yarn", error.DocumentName);
        Assert.Equal(4, error.Line);
        Assert.Contains("MissingDetour", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Compile_DuplicateNodeTitlesWithinSameDocument_ReturnsErrorDiagnosticWithExactLine()
    {
        const string doc = """
            title: DupNode
            ---
            First. #line:sdup_1
            ===
            title: DupNode
            ---
            Second. #line:sdup_2
            ===
            """;

        var result = NarrativeCompiler.Compile([new NarrativeSourceDocument("same.yarn", doc)]);

        Assert.False(result.IsSuccess);
        Assert.True(result.HasErrors);
        Assert.Null(result.Bundle);
        Assert.Contains(result.Diagnostics, d => d.Severity == NarrativeDiagnosticSeverity.Error && d.DocumentName == "same.yarn" && d.Line == 5);
    }

    [Fact]
    public void Compile_CrlfLineEndings_PreservesExactLineNumbersAndMetadata()
    {
        var doc = "title: CrlfNode\r\ncontext: Exploration\r\nscene: dock\r\n---\r\nHero: Hi! #line:crlf_1\r\n<<walk_to hero \"pier\">>\r\n===\r\n";

        var result = NarrativeCompiler.Compile([new NarrativeSourceDocument("crlf.yarn", doc)]);

        Assert.True(result.IsSuccess);
        Assert.NotNull(result.Bundle);
        var node = result.Bundle!.NodesByTitle["CrlfNode"];
        Assert.Equal("Exploration", node.Context);
        Assert.Equal("dock", node.Headers["scene"]);
        var cmd = Assert.Single(node.Commands);
        Assert.Equal("walk_to", cmd.CommandName);
        Assert.Equal(6, cmd.Line);
        Assert.Equal(5, result.Bundle.StringTable["line:crlf_1"].Line);
    }

    [Fact]
    public void Compile_InvalidInputs_ThrowExpectedArgumentExceptions()
    {
        Assert.Throws<ArgumentNullException>(() => NarrativeCompiler.Compile(null!));
        Assert.Throws<ArgumentException>(() => NarrativeCompiler.Compile([]));
        Assert.Throws<ArgumentNullException>(() => NarrativeCompiler.Compile([null!]));
        Assert.Throws<ArgumentException>(() => NarrativeCompiler.Compile(
        [
            new NarrativeSourceDocument("dup.yarn", "title: A\n---\nHi\n===\n"),
            new NarrativeSourceDocument("dup.yarn", "title: B\n---\nBye\n===\n"),
        ]));
        Assert.Throws<ArgumentException>(() => new NarrativeSourceDocument("   ", "title: A\n---\nHi\n===\n"));
        Assert.Throws<ArgumentNullException>(() => new NarrativeSourceDocument("a.yarn", null!));
    }
}
