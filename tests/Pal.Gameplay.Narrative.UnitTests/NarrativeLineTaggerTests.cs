using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class NarrativeLineTaggerTests
{
    [Fact]
    public void TagLines_UntaggedDraft_AddsStableTextKeysAndPreservesExistingTags()
    {
        const string draft = """
            title: FerryDraft
            context: Exploration
            scene: ferry_dock
            ---
            Boatman: Keep this existing key. #line:keep_existing_01
            Boatman: This untagged line needs a stable key.
            -> Ask about fare
                Boatman: Two silver coins.
            ===
            """;

        var tagResult = NarrativeLineTagger.TagLines(draft, documentName: "draft.yarn");

        Assert.True(tagResult.IsSuccess);
        Assert.Empty(tagResult.Errors);
        Assert.Contains("#line:keep_existing_01", tagResult.TaggedSource, StringComparison.Ordinal);
        Assert.Equal(3, tagResult.AddedLineTags.Count);
        Assert.Equal(3, tagResult.AddedLineTags.Distinct(StringComparer.Ordinal).Count());
        Assert.DoesNotContain("line:keep_existing_01", tagResult.AddedLineTags);
        Assert.All(tagResult.AddedLineTags, tag =>
        {
            Assert.StartsWith("line:", tag, StringComparison.Ordinal);
            Assert.Contains($"#{tag}", tagResult.TaggedSource, StringComparison.Ordinal);
        });

        // Round-trip: compiling the tagged source yields all 4 lines with zero implicit tags.
        var compiled = NarrativeCompiler.Compile([new NarrativeSourceDocument("draft.yarn", tagResult.TaggedSource)]);
        Assert.True(compiled.IsSuccess);
        Assert.NotNull(compiled.Bundle);
        Assert.Equal(4, compiled.Bundle!.StringTable.Count);
        Assert.All(compiled.Bundle.StringTable.Values, entry => Assert.False(entry.IsImplicitTag));
        Assert.True(compiled.Bundle.StringTable.ContainsKey("line:keep_existing_01"));
    }

    [Fact]
    public void TagLines_DocumentOverloadAndExcludedIds_GeneratesTagWithoutCollidingWithExcludedIds()
    {
        const string draft = """
            title: ExcludedCheck
            ---
            Hello world.
            ===
            """;

        var doc = new NarrativeSourceDocument("excluded.yarn", draft);
        var excluded = new[] { "line:reserved_01", "line:reserved_02" };

        var tagResult = NarrativeLineTagger.TagLines(doc, excluded);

        Assert.True(tagResult.IsSuccess);
        Assert.Empty(tagResult.Errors);
        var generated = Assert.Single(tagResult.AddedLineTags);
        Assert.StartsWith("line:", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(generated, excluded);
        Assert.Contains($"#{generated}", tagResult.TaggedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void TagLines_AlreadyTaggedDocument_PreservesAllExistingTagsWithoutAddingNewOnes()
    {
        const string alreadyTagged = """
            title: AlreadyTagged
            ---
            Line A. #line:a_001
            Line B. #line:b_002
            ===
            """;

        var tagResult = NarrativeLineTagger.TagLines(alreadyTagged);

        Assert.True(tagResult.IsSuccess);
        Assert.Empty(tagResult.Errors);
        Assert.Empty(tagResult.AddedLineTags);
        Assert.Contains("Line A. #line:a_001", tagResult.TaggedSource, StringComparison.Ordinal);
        Assert.Contains("Line B. #line:b_002", tagResult.TaggedSource, StringComparison.Ordinal);
    }

    [Fact]
    public void TagLines_InvalidInputs_ThrowArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => NarrativeLineTagger.TagLines((string)null!));
        Assert.Throws<ArgumentNullException>(() => NarrativeLineTagger.TagLines((NarrativeSourceDocument)null!));
    }
}
