using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class PureBoundarySuppressionAnalyzerTests
{
    [Theory]
    [InlineData("Pal.Core")]
    [InlineData("Pal.BattleSolver")]
    [InlineData("Pal.Gameplay.GAS")]
    [InlineData("Pal.Gameplay.Inventory")]
    [InlineData("Pal.Gameplay.Interaction")]
    [InlineData("Pal.Gameplay.Narrative")]
    [InlineData("Pal.Gameplay.TableData")]
    [InlineData("Pal.Rpg")]
    [InlineData("Pal.Core.UnitTests")]
    [InlineData("Pal.BattleSolver.UnitTests")]
    [InlineData("Pal.Extract.UnitTests")]
    [InlineData("Pal.Gameplay.GAS.UnitTests")]
    [InlineData("Pal.Gameplay.Inventory.UnitTests")]
    [InlineData("Pal.Gameplay.Interaction.UnitTests")]
    [InlineData("Pal.Gameplay.Narrative.UnitTests")]
    [InlineData("Pal.Gameplay.TableData.UnitTests")]
    [InlineData("Pal.Rpg.Tests")]
    public async Task Pragma_warning_disable_RS0030_triggers_PAL0017_in_all_pure_assemblies(string assemblyName)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            assemblyName,
            """
            namespace Sample;
            public sealed class C
            {
            #pragma warning disable RS0030
                public void Run() { }
            #pragma warning restore RS0030
            }
            """);

        Assert.Single(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }

    [Theory]
    [InlineData("#pragma warning disable rs0030")]
    [InlineData("#pragma warning disable CS0168, RS0030")]
    [InlineData("#pragma warning disable")]
    public async Task Pragma_disable_variants_and_blanket_disable_trigger_PAL0017(string pragmaLine)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            $$"""
            namespace Sample;
            public sealed class C
            {
            {{pragmaLine}}
                public void Run() { }
            #pragma warning restore
            }
            """);

        Assert.Single(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }

    [Fact]
    public async Task Assembly_and_module_SuppressMessage_for_RS0030_trigger_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            """
            using System.Diagnostics.CodeAnalysis;

            [assembly: SuppressMessage("BannedApi", "RS0030", Justification = "nope")]
            [module: SuppressMessage("BannedApi", "RS0030:Do not use banned APIs")]

            namespace Sample;
            public sealed class C { }
            """);

        Assert.Equal(2, diags.Count(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId));
    }

    [Theory]
    [InlineData("RS0030")]
    [InlineData("rs0030")]
    [InlineData("RS0030:Do not use banned APIs")]
    [InlineData("BannedApi:RS0030")]
    [InlineData("BannedApi:RS0030:custom reason")]
    [InlineData("  rs0030 : trimmed  ")]
    public async Task Type_and_member_SuppressMessage_for_RS0030_variants_trigger_PAL0017(string checkId)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core.UnitTests",
            $$"""
            using System.Diagnostics.CodeAnalysis;

            namespace Sample;

            [SuppressMessage("BannedApi", "{{checkId}}")]
            public sealed class TypeTarget
            {
                [SuppressMessage("BannedApi", "{{checkId}}")]
                public int FieldTarget;

                [SuppressMessage("BannedApi", "{{checkId}}")]
                public int PropertyTarget { get; set; }

                [SuppressMessage("BannedApi", "{{checkId}}")]
                public void MethodTarget() { }
            }
            """);

        Assert.Equal(4, diags.Count(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId));
    }

    [Fact]
    public async Task SuppressMessage_with_named_checkId_constant_alias_and_fully_qualified_attribute_triggers_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.BattleSolver",
            """
            using System.Diagnostics.CodeAnalysis;
            using SM = System.Diagnostics.CodeAnalysis.SuppressMessageAttribute;

            namespace Sample;

            public sealed class C
            {
                private const string Rule = "RS" + "0030";

                [SuppressMessage(checkId: Rule, category: "BannedApi", Justification = "const")]
                public void WithNamedConst() { }

                [System.Diagnostics.CodeAnalysis.SuppressMessageAttribute("BannedApi", "RS0030:full")]
                public void WithFullName() { }

                [SM("BannedApi", "RS0030")]
                public void WithAlias() { }
            }
            """);

        Assert.Equal(3, diags.Count(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId));
    }

    [Fact]
    public async Task Non_RS0030_pragmas_restore_and_SuppressMessage_do_not_trigger_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            """
            using System.Diagnostics.CodeAnalysis;

            [assembly: SuppressMessage("Style", "IDE0001")]
            [assembly: SuppressMessage("BannedApi", "RS0031")]

            namespace Sample;

            [SuppressMessage("Performance", "CA1822:Mark members as static")]
            [SuppressMessage("BannedApi", "RS00300")]
            public sealed class C
            {
            #pragma warning disable CS0168, CA1822
                public void Run() { }
            #pragma warning restore CS0168, CA1822
            #pragma warning restore RS0030
            #pragma warning restore
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }

    [Theory]
    [InlineData("Pal.Extract")]
    [InlineData("Pal.Build")]
    [InlineData("Pal.BattleSolver.Cli")]
    [InlineData("Pal.Game")]
    [InlineData("Pal.Game.Tests")]
    [InlineData("Pal.Gameplay.GAS.Godot")]
    [InlineData("Pal.Extract.IntegrationTests")]
    [InlineData("Pal.Build.Tests")]
    public async Task Cli_game_and_non_pure_assemblies_may_suppress_RS0030_without_PAL0017(string assemblyName)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            assemblyName,
            """
            using System.Diagnostics.CodeAnalysis;

            [assembly: SuppressMessage("BannedApi", "RS0030")]

            namespace Sample;

            public sealed class ProtocolBoundary
            {
                [SuppressMessage("BannedApi", "RS0030:ADR-0018 gateway")]
                public void Run()
                {
            #pragma warning disable RS0030
                    _ = 1;
            #pragma warning restore RS0030
            #pragma warning disable
                    _ = 2;
            #pragma warning restore
                }
            }
            """);

        Assert.DoesNotContain(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }

    [Fact]
    public async Task Pragma_warning_disable_PAL0017_cannot_self_suppress_and_reports_unsuppressed_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            """
            namespace Sample;
            public sealed class C
            {
            #pragma warning disable PAL0017
            #pragma warning disable RS0030
                public void Run() { }
            #pragma warning restore RS0030
            #pragma warning restore PAL0017
            }
            """);

        var pal0017 = diags.Where(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId).ToArray();
        Assert.Equal(2, pal0017.Length);
        Assert.All(pal0017, d => Assert.False(d.IsSuppressed));
    }

    [Theory]
    [InlineData("#pragma warning disable pal0017")]
    [InlineData("#pragma warning disable CS0168, PAL0017")]
    public async Task Pragma_disable_PAL0017_variants_trigger_unsuppressed_PAL0017(string pragmaLine)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            $$"""
            namespace Sample;
            public sealed class C
            {
            {{pragmaLine}}
                public void Run() { }
            #pragma warning restore
            }
            """);

        var diag = Assert.Single(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
        Assert.False(diag.IsSuppressed);
    }

    [Fact]
    public async Task SuppressMessage_PAL0017_on_assembly_type_and_member_cannot_self_suppress()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            """
            using System.Diagnostics.CodeAnalysis;

            [assembly: SuppressMessage("Architecture", "PAL0017", Justification = "attempt bypass")]

            namespace Sample;

            [SuppressMessage("Architecture", "PAL0017:Do not suppress RS0030")]
            public sealed class C
            {
                [SuppressMessage("Architecture", "pal0017")]
                public void Run()
                {
            #pragma warning disable RS0030
                    _ = 1;
            #pragma warning restore RS0030
                }
            }
            """);

        var pal0017 = diags.Where(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId).ToArray();
        Assert.Equal(4, pal0017.Length);
        Assert.All(pal0017, d => Assert.False(d.IsSuppressed));
    }

    [Fact]
    public async Task UnconditionalSuppressMessage_for_RS0030_and_PAL0017_cannot_suppress_and_triggers_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Core",
            """
            using System.Diagnostics.CodeAnalysis;

            [assembly: UnconditionalSuppressMessage("Architecture", "PAL0017", Justification = "attempt bypass")]

            namespace Sample;

            public sealed class C
            {
                [UnconditionalSuppressMessage("BannedApi", "RS0030", Justification = "attempt bypass")]
                public void Run() { }
            }
            """);

        var pal0017 = diags.Where(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId).ToArray();
        Assert.Equal(2, pal0017.Length);
        Assert.All(pal0017, d => Assert.False(d.IsSuppressed));
    }

    [Theory]
    [InlineData("Pal.Core", "// <auto-generated/>")]
    [InlineData("Pal.Gameplay.TableData", "// <auto-generated>")]
    public async Task Auto_generated_files_cannot_bypass_PAL0017_for_RS0030_or_blanket_pragmas(
        string assemblyName,
        string header)
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            assemblyName,
            $$"""
            {{header}}
            using System.Diagnostics.CodeAnalysis;
            #pragma warning disable
            #pragma warning disable RS0030
            namespace Sample;
            [SuppressMessage("BannedApi", "RS0030")]
            public sealed class GeneratedHelper { }
            """);

        Assert.Equal(3, diags.Count(d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId));
    }

    [Fact]
    public async Task Auto_generated_files_with_specific_unrelated_pragma_do_not_trigger_PAL0017()
    {
        var diags = await AnalyzerTestHarness.AnalyzeAsync<PureBoundarySuppressionAnalyzer>(
            "Pal.Gameplay.TableData",
            """
            // <auto-generated/>
            #pragma warning disable CS0168
            namespace Sample;
            public sealed class GeneratedHelper { }
            """);

        Assert.DoesNotContain(diags, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }
}
