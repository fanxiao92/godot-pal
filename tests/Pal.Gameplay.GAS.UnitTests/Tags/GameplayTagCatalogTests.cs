using System.Reflection;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GameplayTagCatalogTests
{
    private static readonly GameplayTag Status = new("Status");
    private static readonly GameplayTag StatusDebuff = new("Status.Debuff");
    private static readonly GameplayTag StatusDebuffPoison = new("Status.Debuff.Poison");
    private static readonly GameplayTag StatusDebuffBurn = new("Status.Debuff.Burn");
    private static readonly GameplayTag StatusDebuffCurse = new("Status.Debuff.Curse");
    private static readonly GameplayTag StatusBuffShield = new("Status.Buff.Shield");
    private static readonly GameplayTag InputBlockExploration = new("Input.Block.Exploration");

    [Fact]
    public void Constructor_WithValidDeclarations_BuildsReadOnlyCatalogWithCaseInsensitiveLookupAndAncestors()
    {
        var input = new List<string> { "Status.Debuff.Poison", "Status.Debuff.Burn", "Input.Block.Exploration" };
        var catalog = new GameplayTagCatalog(input);

        // Mutating caller input must not affect catalog
        input.Add("Status.Buff.Shield");

        Assert.Equal(3, catalog.Count);
        Assert.Equal(
            ["Status.Debuff.Poison", "Status.Debuff.Burn", "Input.Block.Exploration"],
            catalog.DeclaredTags.Select(t => t.Value).ToArray());

        Assert.True(catalog.Contains(StatusDebuffPoison));
        Assert.True(catalog.Contains(new GameplayTag("status.debuff.poison")));
        Assert.True(catalog.Contains("STATUS.DEBUFF.BURN"));
        Assert.False(catalog.Contains(StatusDebuff));
        Assert.False(catalog.Contains("Status.Debuff.Unknown"));
        Assert.False(catalog.Contains("Status..Invalid"));
        Assert.False(catalog.Contains((string?)null));
        Assert.False(catalog.Contains(GameplayTag.Invalid));

        Assert.True(catalog.IsKnownOrAncestor(StatusDebuffPoison));
        Assert.True(catalog.IsKnownOrAncestor(StatusDebuff));
        Assert.True(catalog.IsKnownOrAncestor(Status));
        Assert.True(catalog.IsKnownOrAncestor(new GameplayTag("input.block")));
        Assert.False(catalog.IsKnownOrAncestor(StatusBuffShield));
        Assert.False(catalog.IsKnownOrAncestor(GameplayTag.Invalid));

        Assert.True(catalog.TryGetCanonicalTag(new GameplayTag("status.debuff.poison"), out var canonical));
        Assert.Equal("Status.Debuff.Poison", canonical.Value);
        Assert.False(catalog.TryGetCanonicalTag(StatusDebuff, out _));
        Assert.False(catalog.TryGetCanonicalTag(GameplayTag.Invalid, out _));
    }

    [Fact]
    public void ConstructorAndDeclarationValidation_DetectDuplicateAndInvalidTagDeclarations()
    {
        string?[] rawWithErrors =
        [
            "Status.Debuff.Poison",
            "status.debuff.poison", // case-insensitive duplicate
            "Status..Invalid",      // syntax error
            null,                   // null syntax error
        ];

        var rawReport = GameplayTagCatalog.ValidateDeclarations(rawWithErrors);
        Assert.Equal(GasValidationStatus.Invalid, rawReport.Status);
        Assert.False(rawReport.IsUnverified);
        Assert.Equal(3, rawReport.ErrorCount);
        Assert.Equal(GameplayTagValidationCodes.DuplicateTag, rawReport.Diagnostics[0].Code);
        Assert.Equal("status.debuff.poison", rawReport.Diagnostics[0].TargetId);
        Assert.Equal(GameplayTagValidationCodes.InvalidSyntax, rawReport.Diagnostics[1].Code);
        Assert.Equal("declaredTags[2]", rawReport.Diagnostics[1].TargetId);
        Assert.Equal(GameplayTagValidationCodes.InvalidSyntax, rawReport.Diagnostics[2].Code);
        Assert.Equal("declaredTags[3]", rawReport.Diagnostics[2].TargetId);

        Assert.False(GameplayTagCatalog.TryCreate(rawWithErrors, out var failedCatalog, out var tryReport));
        Assert.Null(failedCatalog);
        Assert.Equal(3, tryReport.ErrorCount);

        var ctorRawEx = Assert.Throws<ArgumentException>(() => new GameplayTagCatalog(rawWithErrors!));
        Assert.Equal("declaredTags", ctorRawEx.ParamName);

        GameplayTag[] tagsWithErrors =
        [
            StatusDebuffPoison,
            GameplayTag.Invalid,
            new GameplayTag("STATUS.DEBUFF.POISON"),
        ];

        var tagReport = GameplayTagCatalog.ValidateDeclarations(tagsWithErrors);
        Assert.Equal(GasValidationStatus.Invalid, tagReport.Status);
        Assert.Equal(2, tagReport.ErrorCount);
        Assert.Equal(GameplayTagValidationCodes.InvalidTag, tagReport.Diagnostics[0].Code);
        Assert.Equal("declaredTags[1]", tagReport.Diagnostics[0].TargetId);
        Assert.Equal(GameplayTagValidationCodes.DuplicateTag, tagReport.Diagnostics[1].Code);
        Assert.Equal("STATUS.DEBUFF.POISON", tagReport.Diagnostics[1].TargetId);

        Assert.False(GameplayTagCatalog.TryCreate(tagsWithErrors, out var failedTagCatalog, out _));
        Assert.Null(failedTagCatalog);
        Assert.Throws<ArgumentException>(() => new GameplayTagCatalog(tagsWithErrors));

        // Valid TryCreate produces both catalog and Valid report
        Assert.True(GameplayTagCatalog.TryCreate([StatusDebuffPoison, StatusDebuffBurn], out var created, out var okReport));
        Assert.NotNull(created);
        Assert.Equal(GasValidationStatus.Valid, okReport.Status);
        Assert.Empty(okReport.Diagnostics);
        Assert.Equal(2, created!.Count);
    }

    [Fact]
    public void ValidateTags_WithCatalog_ReportsValidImplicitParentWarningAndUnknownOrInvalidErrors()
    {
        var catalog = new GameplayTagCatalog([StatusDebuffPoison, StatusDebuffBurn, InputBlockExploration]);

        // Valid exact and case-insensitive declared tags
        var validReport = catalog.ValidateTags([StatusDebuffPoison, new GameplayTag("input.block.exploration")]);
        Assert.Equal(GasValidationStatus.Valid, validReport.Status);
        Assert.False(validReport.IsUnverified);
        Assert.False(validReport.HasWarnings);
        Assert.Empty(validReport.Diagnostics);

        // Mixed raw tags: valid + implicit parent warning + unknown error + syntax error
        string?[] mixedRaw =
        [
            "status.debuff.burn",
            "Status.Debuff",
            "Status.Debuff.Curse",
            "Bad..Tag",
        ];

        var mixedReport = catalog.ValidateTags(mixedRaw);
        Assert.Equal(GasValidationStatus.Invalid, mixedReport.Status);
        Assert.False(mixedReport.IsUnverified);
        Assert.Equal(2, mixedReport.ErrorCount);
        Assert.Equal(1, mixedReport.WarningCount);

        var warning = Assert.Single(mixedReport.Diagnostics, d => d.Severity == GasValidationSeverity.Warning);
        Assert.Equal(GameplayTagValidationCodes.ImplicitParent, warning.Code);
        Assert.Equal("Status.Debuff", warning.TargetId);

        var errors = mixedReport.Diagnostics.Where(d => d.Severity == GasValidationSeverity.Error).ToArray();
        Assert.Equal(GameplayTagValidationCodes.UnknownTag, errors[0].Code);
        Assert.Equal("Status.Debuff.Curse", errors[0].TargetId);
        Assert.Equal(GameplayTagValidationCodes.InvalidSyntax, errors[1].Code);
        Assert.Equal("tags[3]", errors[1].TargetId);

        // Single tag validation & invalid GameplayTag
        var singleUnknown = catalog.ValidateTag(StatusBuffShield);
        Assert.Equal(GasValidationStatus.Invalid, singleUnknown.Status);
        Assert.Equal(GameplayTagValidationCodes.UnknownTag, Assert.Single(singleUnknown.Diagnostics).Code);

        var invalidTagReport = catalog.ValidateTags([StatusDebuffPoison, GameplayTag.Invalid]);
        Assert.Equal(GasValidationStatus.Invalid, invalidTagReport.Status);
        var invalidDiag = Assert.Single(invalidTagReport.Diagnostics);
        Assert.Equal(GameplayTagValidationCodes.InvalidTag, invalidDiag.Code);
        Assert.Equal("tags[1]", invalidDiag.TargetId);
    }

    [Fact]
    public void ValidateQuery_WithCatalog_PinpointsUnknownInvalidExactImplicitParentAndEmptyNodes()
    {
        var catalog = new GameplayTagCatalog([StatusDebuffPoison, StatusDebuffBurn, InputBlockExploration]);

        // Hierarchical ancestor in query is valid without warnings
        var validQuery = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(StatusDebuff),
            GameplayTagQuery.NoTags(InputBlockExploration),
            GameplayTagQuery.Or(
                GameplayTagQuery.AnyTagsExact(new GameplayTag("status.debuff.poison"), StatusDebuffBurn)));

        var validReport = catalog.ValidateQuery(validQuery);
        Assert.Equal(GasValidationStatus.Valid, validReport.Status);
        Assert.False(validReport.IsUnverified);
        Assert.Empty(validReport.Diagnostics);

        // Complex query with unknown tag, invalid GameplayTag, exact match on implicit parent, and empty node
        var problematicQuery = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(StatusDebuffPoison, GameplayTag.Invalid),
            GameplayTagQuery.Not(GameplayTagQuery.AnyTags(StatusDebuffCurse)),
            GameplayTagQuery.AllTagsExact(StatusDebuff),
            GameplayTagQuery.Or());

        var report = GameplayTagCatalog.ValidateQuery(problematicQuery, catalog);
        Assert.Equal(GasValidationStatus.Invalid, report.Status);
        Assert.False(report.IsUnverified);
        Assert.Equal(2, report.ErrorCount);
        Assert.Equal(2, report.WarningCount);

        Assert.Contains(
            report.Diagnostics,
            d => d.Severity == GasValidationSeverity.Error
                 && d.Code == GameplayTagValidationCodes.InvalidTag
                 && d.TargetId == "And[0].AllTags[1]");

        Assert.Contains(
            report.Diagnostics,
            d => d.Severity == GasValidationSeverity.Error
                 && d.Code == GameplayTagValidationCodes.UnknownTag
                 && d.TargetId == "And[1].Not.AnyTags[0]:Status.Debuff.Curse");

        Assert.Contains(
            report.Diagnostics,
            d => d.Severity == GasValidationSeverity.Warning
                 && d.Code == GameplayTagValidationCodes.ImplicitParentExactMatch
                 && d.TargetId == "And[2].AllTags[Exact][0]:Status.Debuff");

        Assert.Contains(
            report.Diagnostics,
            d => d.Severity == GasValidationSeverity.Warning
                 && d.Code == GameplayTagValidationCodes.EmptyQueryNode
                 && d.TargetId == "And[3].Or");
    }

    [Fact]
    public void ValidateWithoutCatalog_EmitsExplicitUnverifiedStatus_AndStillCatchesSyntaxAndInvalidTagErrors()
    {
        // Valid tags without catalog -> Unverified (never silently Valid)
        var tagsReport = GameplayTagCatalog.ValidateTags([StatusDebuffPoison, StatusBuffShield]);
        Assert.Equal(GasValidationStatus.Unverified, tagsReport.Status);
        Assert.False(tagsReport.IsValid);
        Assert.True(tagsReport.IsUnverified);
        Assert.False(tagsReport.HasErrors);
        Assert.Single(tagsReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.CatalogUnverified && d.Severity == GasValidationSeverity.Info);

        var singleRawReport = GameplayTagCatalog.ValidateTag("Status.Debuff.Poison");
        Assert.Equal(GasValidationStatus.Unverified, singleRawReport.Status);
        Assert.False(singleRawReport.IsValid);
        Assert.False(singleRawReport.HasErrors);
        Assert.True(singleRawReport.IsUnverified);

        var query = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(StatusDebuff),
            GameplayTagQuery.NoTags(InputBlockExploration));
        var queryReport = GameplayTagCatalog.ValidateQuery(query);
        Assert.Equal(GasValidationStatus.Unverified, queryReport.Status);
        Assert.False(queryReport.IsValid);
        Assert.True(queryReport.IsUnverified);
        Assert.False(queryReport.HasErrors);
        Assert.Contains(queryReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.CatalogUnverified);

        // Invalid raw string without catalog -> Invalid + IsUnverified preserved
        var invalidRawReport = GameplayTagCatalog.ValidateTags(["Status.Debuff.Poison", "Bad Tag!"]);
        Assert.Equal(GasValidationStatus.Invalid, invalidRawReport.Status);
        Assert.True(invalidRawReport.HasErrors);
        Assert.True(invalidRawReport.IsUnverified);
        Assert.Contains(invalidRawReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.InvalidSyntax && d.TargetId == "tags[1]");
        Assert.Contains(invalidRawReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.CatalogUnverified);

        // Invalid GameplayTag inside query without catalog -> Invalid + IsUnverified preserved
        var invalidQuery = GameplayTagQuery.Not(GameplayTagQuery.AllTags(GameplayTag.Invalid));
        var invalidQueryReport = GameplayTagCatalog.ValidateQuery(invalidQuery);
        Assert.Equal(GasValidationStatus.Invalid, invalidQueryReport.Status);
        Assert.True(invalidQueryReport.HasErrors);
        Assert.True(invalidQueryReport.IsUnverified);
        Assert.Contains(invalidQueryReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.InvalidTag && d.TargetId == "Not.AllTags[0]");
        Assert.Contains(invalidQueryReport.Diagnostics, d => d.Code == GameplayTagValidationCodes.CatalogUnverified);
    }

    [Fact]
    public void MultipleCatalogInstances_AreCompletelyIsolated_AndExposeZeroStaticState()
    {
        var combatCatalog = new GameplayTagCatalog([StatusDebuffPoison, StatusBuffShield]);
        var explorationCatalog = new GameplayTagCatalog([InputBlockExploration]);
        var emptyCatalog = new GameplayTagCatalog(Array.Empty<GameplayTag>());

        Assert.Equal(GasValidationStatus.Valid, combatCatalog.ValidateTag(StatusDebuffPoison).Status);
        Assert.Equal(GasValidationStatus.Invalid, combatCatalog.ValidateTag(InputBlockExploration).Status);

        Assert.Equal(GasValidationStatus.Valid, explorationCatalog.ValidateTag(InputBlockExploration).Status);
        Assert.Equal(GasValidationStatus.Invalid, explorationCatalog.ValidateTag(StatusDebuffPoison).Status);

        // Empty catalog is a real catalog (not unverified): any tag is UnknownTag error
        var emptyReport = emptyCatalog.ValidateTag(StatusDebuffPoison);
        Assert.Equal(GasValidationStatus.Invalid, emptyReport.Status);
        Assert.False(emptyReport.IsUnverified);
        Assert.Equal(GameplayTagValidationCodes.UnknownTag, Assert.Single(emptyReport.Diagnostics).Code);

        // Verify GameplayTagCatalog defines zero static fields (no global singleton or shared registry)
        var staticFields = typeof(GameplayTagCatalog).GetFields(
            BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        Assert.Empty(staticFields);
    }

    [Fact]
    public void NullArguments_ThrowArgumentNullException()
    {
        var catalog = new GameplayTagCatalog([StatusDebuffPoison]);

        Assert.Throws<ArgumentNullException>(() => new GameplayTagCatalog((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => new GameplayTagCatalog((IEnumerable<string>)null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.ValidateDeclarations((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.ValidateDeclarations((IEnumerable<string?>)null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.TryCreate((IEnumerable<GameplayTag>)null!, out _, out _));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.TryCreate((IEnumerable<string?>)null!, out _, out _));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.ValidateTags((IEnumerable<GameplayTag>)null!, catalog));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.ValidateTags((IEnumerable<string?>)null!, catalog));
        Assert.Throws<ArgumentNullException>(() => GameplayTagCatalog.ValidateQuery(null!, catalog));
        Assert.Throws<ArgumentNullException>(() => catalog.ValidateTags((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => catalog.ValidateTags((IEnumerable<string?>)null!));
        Assert.Throws<ArgumentNullException>(() => catalog.ValidateQuery(null!));
    }
}