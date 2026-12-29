using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasValidationReportTests
{
    [Fact]
    public void Diagnostic_WithValidFields_PreservesPropertiesAndValueEquality()
    {
        var first = new GasValidationDiagnostic(
            GasValidationSeverity.Error,
            "GAS_ATTR_CYCLE",
            "HP",
            "Dynamic upper bound forms a cycle: HP -> MaxHP -> HP.");
        var same = new GasValidationDiagnostic(
            GasValidationSeverity.Error,
            "GAS_ATTR_CYCLE",
            "HP",
            "Dynamic upper bound forms a cycle: HP -> MaxHP -> HP.");

        Assert.Equal(GasValidationSeverity.Error, first.Severity);
        Assert.Equal("GAS_ATTR_CYCLE", first.Code);
        Assert.Equal("HP", first.TargetId);
        Assert.Equal("Dynamic upper bound forms a cycle: HP -> MaxHP -> HP.", first.Message);
        Assert.Equal(first, same);
    }

    [Theory]
    [InlineData(null, "HP", "msg", "code")]
    [InlineData(" ", "HP", "msg", "code")]
    [InlineData("GAS_001", null, "msg", "targetId")]
    [InlineData("GAS_001", "", "msg", "targetId")]
    [InlineData("GAS_001", "HP", null, "message")]
    [InlineData("GAS_001", "HP", "\t", "message")]
    public void Diagnostic_WithInvalidTextField_ThrowsArgumentException(
        string? code,
        string? targetId,
        string? message,
        string expectedParam)
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            new GasValidationDiagnostic(GasValidationSeverity.Warning, code!, targetId!, message!));
        Assert.Equal(expectedParam, ex.ParamName);
    }

    [Fact]
    public void Diagnostic_WithUndefinedSeverity_ThrowsArgumentException()
    {
        var ex = Assert.Throws<ArgumentException>(() =>
            new GasValidationDiagnostic((GasValidationSeverity)42, "GAS_001", "HP", "bad severity"));
        Assert.Equal("severity", ex.ParamName);
    }

    [Fact]
    public void Report_ValidAndWarningOnly_ComputesStatusAndCounts()
    {
        var empty = GasValidationReport.Valid();
        Assert.Equal(GasValidationStatus.Valid, empty.Status);
        Assert.True(empty.IsValid);
        Assert.False(empty.IsUnverified);
        Assert.False(empty.HasErrors);
        Assert.False(empty.HasWarnings);
        Assert.Empty(empty.Diagnostics);

        var sourceList = new List<GasValidationDiagnostic>
        {
            new(GasValidationSeverity.Info, "GAS_INFO", "TagSet", "Checked 2 tags."),
            new(GasValidationSeverity.Warning, "GAS_WARN", "Status.Legacy", "Deprecated tag prefix."),
        };

        var report = GasValidationReport.Valid(sourceList);
        sourceList.Clear();

        Assert.Equal(GasValidationStatus.Valid, report.Status);
        Assert.True(report.IsValid);
        Assert.False(report.IsUnverified);
        Assert.False(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal(1, report.InfoCount);
        Assert.Equal(2, report.Diagnostics.Count);
    }

    [Fact]
    public void Report_UnverifiedWithoutErrors_ReportsUnverifiedStatusAndIsValidFalse()
    {
        var report = GasValidationReport.Unverified(
        [
            new GasValidationDiagnostic(
                GasValidationSeverity.Info,
                "GAS_TAG_CATALOG_UNVERIFIED",
                "Status.Debuff.Poison",
                "No GameplayTagCatalog was supplied; syntax validated only."),
        ]);

        Assert.Equal(GasValidationStatus.Unverified, report.Status);
        Assert.True(report.IsUnverified);
        Assert.False(report.IsValid);
        Assert.False(report.HasErrors);
        Assert.Equal(1, report.InfoCount);
    }

    [Fact]
    public void Report_ErrorsTakePrecedenceOverUnverifiedWhilePreservingUnverifiedFlag()
    {
        var report = new GasValidationReport(
            diagnostics:
            [
                new GasValidationDiagnostic(GasValidationSeverity.Error, "GAS_ATTR_BOUNDS", "HP", "MinValue exceeds MaxValue."),
                new GasValidationDiagnostic(GasValidationSeverity.Info, "GAS_TAG_UNVERIFIED", "Status.Poison", "Unverified against catalog."),
            ],
            isUnverified: true);

        Assert.Equal(GasValidationStatus.Invalid, report.Status);
        Assert.False(report.IsValid);
        Assert.True(report.HasErrors);
        Assert.True(report.IsUnverified);
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.InfoCount);
    }

    [Fact]
    public void Report_NullDiagnosticEntry_ThrowsArgumentException()
    {
        GasValidationDiagnostic[] entries = [null!];

        Assert.Throws<ArgumentException>(() => new GasValidationReport(entries));
    }

    [Fact]
    public void Report_Merge_PreservesOrderAndAggregatesStatusAndUnverifiedFlag()
    {
        var first = GasValidationReport.Valid(
        [
            new GasValidationDiagnostic(GasValidationSeverity.Warning, "GAS_W1", "AttrA", "warn"),
        ]);
        var second = GasValidationReport.Unverified(
        [
            new GasValidationDiagnostic(GasValidationSeverity.Info, "GAS_I1", "TagA", "unverified"),
        ]);

        var merged = GasValidationReport.Merge(first, second);
        Assert.Equal(GasValidationStatus.Unverified, merged.Status);
        Assert.False(merged.IsValid);
        Assert.False(merged.HasErrors);
        Assert.True(merged.IsUnverified);
        Assert.True(merged.HasWarnings);
        Assert.Equal(["GAS_W1", "GAS_I1"], merged.Diagnostics.Select(d => d.Code).ToArray());

        var third = new GasValidationReport(
        [
            new GasValidationDiagnostic(GasValidationSeverity.Error, "GAS_E1", "AttrB", "error"),
        ]);
        var mergedWithError = GasValidationReport.Merge(merged, third);
        Assert.Equal(GasValidationStatus.Invalid, mergedWithError.Status);
        Assert.False(mergedWithError.IsValid);
        Assert.True(mergedWithError.HasErrors);
        Assert.True(mergedWithError.IsUnverified);
        Assert.Equal(["GAS_W1", "GAS_I1", "GAS_E1"], mergedWithError.Diagnostics.Select(d => d.Code).ToArray());

        Assert.Throws<ArgumentNullException>(() => GasValidationReport.Merge(null!));
        Assert.Throws<ArgumentException>(() => GasValidationReport.Merge(first, null!));
    }

    [Fact]
    public void Report_DiagnosticsCollection_CannotBeMutatedViaArrayOrIListCast()
    {
        var original = new GasValidationDiagnostic(GasValidationSeverity.Warning, "GAS_W1", "HP", "warn");
        var report = GasValidationReport.Valid([original]);

        Assert.False(report.Diagnostics is GasValidationDiagnostic[]);
        var list = Assert.IsAssignableFrom<IList<GasValidationDiagnostic>>(report.Diagnostics);
        Assert.True(list.IsReadOnly);
        Assert.Throws<NotSupportedException>(() => list[0] = new GasValidationDiagnostic(GasValidationSeverity.Error, "GAS_E9", "MP", "tampered"));
        Assert.Throws<NotSupportedException>(() => list.Clear());
        Assert.Equal(original, report.Diagnostics[0]);

        var empty = GasValidationReport.Valid();
        Assert.False(empty.Diagnostics is GasValidationDiagnostic[]);
    }
}
