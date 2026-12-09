using Pal.Extract;
using Xunit;

namespace Pal.Extract.IntegrationTests;

public sealed class AssetConsumptionRegistryTests
{
    private static string FindRepoRoot()
    {
        string? dir = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(dir))
        {
            if (File.Exists(Path.Combine(dir, "GodotPal.sln")))
                return dir;
            dir = Path.GetDirectoryName(dir);
        }
        throw new DirectoryNotFoundException("Could not locate GodotPal.sln from test base directory.");
    }

    [Fact]
    public void Registry_passes_validation_with_zero_errors_and_zero_ui_exemptions()
    {
        string root = FindRepoRoot();
        var errors = AssetConsumptionRegistry.Validate(root);
        Assert.Empty(errors);

        foreach (string uiViewId in AssetConsumptionRegistry.RequiredUiViewIds)
        {
            var entry = Assert.Single(AssetConsumptionRegistry.Entries, e => e.Id == uiViewId);
            Assert.Equal(AssetConsumptionStatus.Consumed, entry.Status);
        }
    }

    [Fact]
    public void Registry_rejects_missing_anchor_and_untracked_placeholder_exemption()
    {
        string root = FindRepoRoot();
        var broken = AssetConsumptionRegistry.Entries.ToList();
        broken.Add(new AssetConsumptionEntry(
            "test.missing-anchor", "Test", "TEST", "0", AssetConsumptionStatus.Consumed,
            "src/Pal.Game/DoesNotExist.cs", "NoSymbol", null, "test"));
        broken.Add(new AssetConsumptionEntry(
            "test.untracked-exempt", "Test", "TEST", "1", AssetConsumptionStatus.PlaceholderExempt,
            null, null, null, "test"));

        var errors = AssetConsumptionRegistry.Validate(root, broken);
        Assert.Contains(errors, e => e.Contains("DoesNotExist.cs", StringComparison.Ordinal));
        Assert.Contains(errors, e => e.Contains("test.untracked-exempt", StringComparison.Ordinal));
    }

    [Fact]
    public void RenderMarkdown_is_deterministic_lf_and_copyright_free()
    {
        string md1 = AssetConsumptionRegistry.RenderMarkdown();
        string md2 = AssetConsumptionRegistry.RenderMarkdown();
        Assert.Equal(md1, md2);
        Assert.DoesNotContain("\r\n", md1, StringComparison.Ordinal);
        Assert.Contains("ui.view.exploration-menu", md1, StringComparison.Ordinal);
        Assert.Contains("slice.battle-fx.confused-hit", md1, StringComparison.Ordinal);
        Assert.DoesNotContain("C:\\", md1, StringComparison.Ordinal);
    }
}
