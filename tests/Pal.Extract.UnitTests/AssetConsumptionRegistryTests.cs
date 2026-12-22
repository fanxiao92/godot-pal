using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class AssetConsumptionRegistryTests
{
    [Fact]
    public void Entries_align_bidirectionally_with_Win95AssetBaseline_and_cover_all_required_ui_views()
    {
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in AssetConsumptionRegistry.Entries)
        {
            Assert.True(seenIds.Add(entry.Id), $"Duplicate entry id: {entry.Id}");
            if (entry.Status == AssetConsumptionStatus.Consumed)
            {
                Assert.False(string.IsNullOrWhiteSpace(entry.SourceAnchorPath), $"Missing SourceAnchorPath on {entry.Id}");
                Assert.False(string.IsNullOrWhiteSpace(entry.SourceAnchorSymbol), $"Missing SourceAnchorSymbol on {entry.Id}");
            }
        }

        var baselineNames = Win95AssetBaseline.RegisteredRawArchives
            .Select(r => r.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archiveNames = AssetConsumptionRegistry.Entries
            .Where(e => string.Equals(e.Domain, "Archive", StringComparison.Ordinal))
            .Select(e => e.ArchiveOrCategory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        Assert.Equal(baselineNames.Count, archiveNames.Count);
        foreach (string expected in baselineNames)
        {
            Assert.Contains(expected, archiveNames);
        }

        foreach (string viewId in AssetConsumptionRegistry.RequiredUiViewIds)
        {
            var entry = Assert.Single(AssetConsumptionRegistry.Entries, e => string.Equals(e.Id, viewId, StringComparison.Ordinal));
            Assert.Equal(AssetConsumptionStatus.Consumed, entry.Status);
        }
    }

    [Fact]
    public void RenderMarkdown_is_deterministic_LF_only_and_covers_all_entries()
    {
        string first = AssetConsumptionRegistry.RenderMarkdown();
        string second = AssetConsumptionRegistry.RenderMarkdown();

        Assert.Equal(first, second);
        Assert.DoesNotContain("\r\n", first, StringComparison.Ordinal);
        Assert.Contains("# Asset Consumption Ledger (Generated)", first, StringComparison.Ordinal);
        Assert.Contains($"- FormatVersion: `{AssetConsumptionRegistry.FormatVersion}`", first, StringComparison.Ordinal);
        Assert.Contains($"- Total entries: `{AssetConsumptionRegistry.Entries.Count}`", first, StringComparison.Ordinal);

        foreach (var entry in AssetConsumptionRegistry.Entries)
        {
            Assert.Contains($"| `{entry.Id}` |", first, StringComparison.Ordinal);
        }
    }
}
