using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class InventoryValidationReportTests
{
    [Fact]
    public void Valid_WithNoDiagnostics_ProducesValidEmptyReport()
    {
        var report = InventoryValidationReport.Valid();

        Assert.True(report.IsValid);
        Assert.False(report.IsUnverified);
        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
        Assert.Equal(InventoryValidationStatus.Valid, report.Status);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(0, report.InfoCount);
        Assert.Empty(report.Diagnostics);
    }

    [Fact]
    public void Unverified_WithoutErrors_ReportsUnverifiedStatusAndIsNotValid()
    {
        var info = new InventoryValidationDiagnostic(
            InventoryValidationSeverity.Info,
            "INV_CATALOG_MISSING",
            "ExternalRefs",
            "Catalog was not supplied; external references could not be verified.");

        var report = InventoryValidationReport.Unverified([info]);

        Assert.False(report.IsValid);
        Assert.True(report.IsUnverified);
        Assert.False(report.HasErrors);
        Assert.False(report.HasWarnings);
        Assert.Equal(InventoryValidationStatus.Unverified, report.Status);
        Assert.Equal(0, report.ErrorCount);
        Assert.Equal(0, report.WarningCount);
        Assert.Equal(1, report.InfoCount);
        Assert.Single(report.Diagnostics, info);
    }

    [Fact]
    public void Errors_TakePrecedenceOverUnverifiedAndWarnings()
    {
        var source = new List<InventoryValidationDiagnostic>
        {
            new(InventoryValidationSeverity.Info, "INV_INFO", "Catalog", "Informational note."),
            new(InventoryValidationSeverity.Warning, "INV_WARN", "ItemId(10)", "Unused category."),
            new(InventoryValidationSeverity.Error, "INV_DUP_ID", "ItemId(10)", "Duplicate item id."),
        };

        var report = new InventoryValidationReport(source, isUnverified: true);
        source.Clear();

        Assert.False(report.IsValid);
        Assert.True(report.IsUnverified);
        Assert.True(report.HasErrors);
        Assert.True(report.HasWarnings);
        Assert.Equal(InventoryValidationStatus.Invalid, report.Status);
        Assert.Equal(1, report.ErrorCount);
        Assert.Equal(1, report.WarningCount);
        Assert.Equal(1, report.InfoCount);
        Assert.Equal(3, report.Diagnostics.Count);
    }

    [Fact]
    public void Merge_CombinesDiagnosticsInOrderAndPropagatesUnverifiedFlag()
    {
        var first = InventoryValidationReport.Valid([
            new InventoryValidationDiagnostic(InventoryValidationSeverity.Warning, "INV_W1", "ItemId(1)", "Warn 1."),
        ]);
        var second = InventoryValidationReport.Unverified([
            new InventoryValidationDiagnostic(InventoryValidationSeverity.Info, "INV_U1", "RefList", "Unverified."),
        ]);

        var merged = InventoryValidationReport.Merge(first, second);

        Assert.True(merged.IsUnverified);
        Assert.False(merged.IsValid);
        Assert.Equal(InventoryValidationStatus.Unverified, merged.Status);
        Assert.Equal(0, merged.ErrorCount);
        Assert.Equal(1, merged.WarningCount);
        Assert.Equal(1, merged.InfoCount);
        Assert.Equal(["INV_W1", "INV_U1"], merged.Diagnostics.Select(d => d.Code).ToArray());
    }

    [Fact]
    public void DiagnosticAndReport_RejectInvalidArguments()
    {
        Assert.Throws<ArgumentException>(() => new InventoryValidationDiagnostic((InventoryValidationSeverity)99, "CODE", "Target", "Msg"));
        Assert.Throws<ArgumentException>(() => new InventoryValidationDiagnostic(InventoryValidationSeverity.Error, "", "Target", "Msg"));
        Assert.Throws<ArgumentException>(() => new InventoryValidationDiagnostic(InventoryValidationSeverity.Error, " ", "Target", "Msg"));
        Assert.Throws<ArgumentException>(() => new InventoryValidationDiagnostic(InventoryValidationSeverity.Error, "CODE", "", "Msg"));
        Assert.Throws<ArgumentException>(() => new InventoryValidationDiagnostic(InventoryValidationSeverity.Error, "CODE", "Target", " "));

        Assert.Throws<ArgumentException>(() => new InventoryValidationReport([null!]));
        Assert.Throws<ArgumentNullException>(() => InventoryValidationReport.Merge(null!));
        Assert.Throws<ArgumentException>(() => InventoryValidationReport.Merge(InventoryValidationReport.Valid(), null!));
    }
}