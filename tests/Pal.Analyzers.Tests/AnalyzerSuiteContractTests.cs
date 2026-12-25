using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class AnalyzerSuiteContractTests
{
    private static ImmutableArray<DiagnosticAnalyzer> CreateAllExportedAnalyzers() =>
        typeof(ArchitectureBoundaryAnalyzer).Assembly
            .GetTypes()
            .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToImmutableArray();

    [Fact]
    public void Legacy_monolithic_PalArchitectureAnalyzer_is_removed()
    {
        Type? legacy = typeof(ArchitectureBoundaryAnalyzer).Assembly.GetType("Pal.Analyzers.PalArchitectureAnalyzer");
        Assert.Null(legacy);
    }

    [Fact]
    public void Themed_analyzers_expose_exact_PAL0001_to_PAL0017_contracts_with_no_duplicate_ids()
    {
        Assert.Equal(
            ["PAL0001", "PAL0002", "PAL0003"],
            new ArchitectureBoundaryAnalyzer().SupportedDiagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            ["PAL0004", "PAL0005", "PAL0006", "PAL0007", "PAL0008", "PAL0009", "PAL0012", "PAL0013", "PAL0014"],
            new GodotRuntimeAnalyzer().SupportedDiagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            ["PAL0010"],
            new ReliabilityGuardAnalyzer().SupportedDiagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            ["PAL0015", "PAL0016"],
            new LoggingContractAnalyzer().SupportedDiagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        Assert.Equal(
            ["PAL0017"],
            new PureBoundarySuppressionAnalyzer().SupportedDiagnostics.Select(d => d.Id).OrderBy(id => id, StringComparer.Ordinal).ToArray());

        ImmutableArray<DiagnosticAnalyzer> allAnalyzers = CreateAllExportedAnalyzers();
        DiagnosticDescriptor[] allDescriptors = allAnalyzers.SelectMany(a => a.SupportedDiagnostics).ToArray();
        Assert.Equal(allDescriptors.Length, allDescriptors.Select(d => d.Id).Distinct(StringComparer.Ordinal).Count());

        Assert.All(allDescriptors, descriptor =>
        {
            Assert.Equal(DiagnosticSeverity.Error, descriptor.DefaultSeverity);
            Assert.True(descriptor.IsEnabledByDefault);
            string format = descriptor.MessageFormat.ToString();
            Assert.Contains("违规事实", format);
            Assert.Contains("自修复指引", format);
        });

        var pal0002 = Assert.Single(allDescriptors, d => d.Id == "PAL0002");
        Assert.Contains(WellKnownDiagnosticTags.CompilationEnd, pal0002.CustomTags);

        var pal0017 = Assert.Single(allDescriptors, d => d.Id == "PAL0017");
        Assert.Contains(WellKnownDiagnosticTags.NotConfigurable, pal0017.CustomTags);
        Assert.Contains(WellKnownDiagnosticTags.Compiler, pal0017.CustomTags);
    }

    [Fact]
    public async Task Combined_analyzer_suite_reports_distinct_diagnostics_without_cross_analyzer_overlap()
    {
        ImmutableArray<DiagnosticAnalyzer> allAnalyzers = CreateAllExportedAnalyzers();
        var diags = await AnalyzerTestHarness.AnalyzeAsync(
            "Pal.Game",
            allAnalyzers,
            "namespace System.Text.Json { public sealed class JsonDocument {} }",
            "namespace Pal.Game.Editor { public sealed class PrepTool {} }",
            """
            using System.Text.Json;
            using Pal.Game.Editor;
            namespace Pal.Game.Battle;
            public sealed class BadView
            {
                public void Run() { try { } catch { } }
            }
            """);

        Assert.Single(diags, d => d.Id == "PAL0001");
        Assert.Single(diags, d => d.Id == "PAL0008");
        Assert.Single(diags, d => d.Id == "PAL0010");
    }
}
