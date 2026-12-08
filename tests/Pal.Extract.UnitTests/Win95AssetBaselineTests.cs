using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class Win95AssetBaselineTests
{
    [Fact]
    public void Engine_hardcoded_global_assets_match_win95_98_specification()
    {
        Assert.Equal([9, 10, 12], Win95AssetBaseline.HardcodedDataSpriteChunks);
        Assert.Equal(9, Win95AssetBaseline.DataUiSpriteChunk);
        Assert.Equal(10, Win95AssetBaseline.DataBattleEffectSpriteChunk);
        Assert.Equal(12, Win95AssetBaseline.DataDialogPromptSpriteChunk);

        int[] expectedFbp = [0, 1, 2, 3, 4, .. Enumerable.Range(59, 19)];
        Assert.Equal(expectedFbp, Win95AssetBaseline.HardcodedFbpIds);

        Assert.Equal([71, 73, 571, 572, 635], Win95AssetBaseline.HardcodedMgoIds);
        Assert.Equal([6, 10, 11], Win95AssetBaseline.HardcodedRngIds);
        Assert.Equal([1, 3], Win95AssetBaseline.IntroPaletteIds);
        Assert.Equal([0, 4, 5, 8], Win95AssetBaseline.EndingPaletteIds);
        Assert.Equal([0, 1, 3, 4, 5, 8], Win95AssetBaseline.HardcodedPaletteIds);

        Assert.Equal([2, 3, 4, 5, 9, 17, 25, 26], Win95AssetBaseline.HardcodedBgmIds);
        Assert.Equal(8, Win95AssetBaseline.HardcodedBgmIds.Count);

        Assert.Equal([0, 28, 29, 45, 47, 78, 212], Win95AssetBaseline.HardcodedSfxIds);
        Assert.Equal(7, Win95AssetBaseline.HardcodedSfxIds.Count);
    }

    [Fact]
    public void Fixed_structure_archives_declare_every_chunk_contiguously_with_exempt_reasons()
    {
        var expectedCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            ["data.mkf"] = 15,
            ["sss.mkf"] = 5,
            ["pat.mkf"] = 9,
            ["rng.mkf"] = 12,
        };

        Assert.Equal(expectedCounts.Count, Win95AssetBaseline.FixedArchives.Count);
        foreach (FixedArchiveDeclaration archive in Win95AssetBaseline.FixedArchives)
        {
            Assert.True(expectedCounts.TryGetValue(archive.ArchiveName, out int expectedCount), $"Unexpected fixed archive {archive.ArchiveName}");
            Assert.Equal(expectedCount, archive.ExpectedChunkCount);
            Assert.Equal(expectedCount, archive.Chunks.Count);

            for (int i = 0; i < expectedCount; i++)
            {
                FixedArchiveChunkDeclaration chunk = archive.Chunks[i];
                Assert.Equal(archive.ArchiveName, chunk.ArchiveName);
                Assert.Equal(i, chunk.ChunkIndex);
                Assert.False(string.IsNullOrWhiteSpace(chunk.Role));
                if (chunk.Policy == FixedChunkAuditPolicy.Exempt)
                    Assert.False(string.IsNullOrWhiteSpace(chunk.ExemptReason));
                else
                    Assert.Null(chunk.ExemptReason);
            }
        }

        // Verify explicit retail/DOS exemptions
        FixedArchiveDeclaration data = Win95AssetBaseline.GetFixedArchive("data.mkf");
        Assert.Equal(FixedChunkAuditPolicy.Exempt, data.Chunks[7].Policy);
        Assert.Equal(FixedChunkAuditPolicy.Exempt, data.Chunks[8].Policy);
        Assert.Equal(FixedChunkAuditPolicy.Audited, data.Chunks[9].Policy);
        Assert.Equal(FixedChunkAuditPolicy.Audited, data.Chunks[10].Policy);
        Assert.Equal(FixedChunkAuditPolicy.Audited, data.Chunks[12].Policy);

        FixedArchiveDeclaration sss = Win95AssetBaseline.GetFixedArchive("sss.mkf");
        Assert.Equal(FixedChunkAuditPolicy.Exempt, sss.Chunks[3].Policy);
        Assert.Equal(FixedChunkAuditPolicy.Audited, sss.Chunks[4].Policy);
    }

    [Fact]
    public void Exporters_consume_single_source_of_truth_without_duplication()
    {
        Assert.Equal(Win95AssetBaseline.EndingPaletteIds, WorldBundleExporter.EndingPaletteIds);
        Assert.Equal(Win95AssetBaseline.IntroPaletteIds, WorldBundleExporter.IntroPaletteIds);
        Assert.Equal(Win95AssetBaseline.HardcodedFbpIds, CutsceneExporter.DefaultCutsceneFbpIds);
        Assert.Equal(Win95AssetBaseline.HardcodedMgoIds, CutsceneExporter.DefaultCutsceneMgoIds);
        Assert.Equal(Win95AssetBaseline.HardcodedRngIds, CutsceneExporter.DefaultCutsceneRngIds);
    }

    [Fact]
    public void ToJson_serializes_sanitized_baseline_declaration()
    {
        var json = Win95AssetBaseline.ToJson();
        Assert.Equal(1, json["formatVersion"]!.GetValue<int>());
        Assert.Equal("pal-98-win95", json["baseline"]!.GetValue<string>());
        Assert.Equal(8, json["hardcoded"]!["bgmIds"]!.AsArray().Count);
        Assert.Equal(7, json["hardcoded"]!["sfxIds"]!.AsArray().Count);
        Assert.Equal(4, json["fixedArchives"]!.AsArray().Count);
        Assert.True(json["registeredRawArchives"]!.AsArray().Count >= 15);
    }

    [Fact]
    public void Registered_raw_archives_cover_all_15_win95_mkfs_companions_and_dos_exemptions()
    {
        var mkfs = Win95AssetBaseline.RegisteredRawArchives
            .Where(a => a.Kind is RawArchiveKind.FixedStructureMkf or RawArchiveKind.IndexPoolMkf)
            .ToArray();
        Assert.Equal(15, mkfs.Length);
        Assert.All(mkfs, m => Assert.True(m.Required));

        string[] expectedFixed = ["data.mkf", "pat.mkf", "rng.mkf", "sss.mkf"];
        Assert.Equal(
            expectedFixed,
            mkfs.Where(m => m.Kind == RawArchiveKind.FixedStructureMkf).Select(m => m.FileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());

        string[] expectedPools = ["abc.mkf", "ball.mkf", "f.mkf", "fbp.mkf", "fire.mkf", "gop.mkf", "map.mkf", "mgo.mkf", "mus.mkf", "rgm.mkf", "sounds.mkf"];
        Assert.Equal(
            expectedPools,
            mkfs.Where(m => m.Kind == RawArchiveKind.IndexPoolMkf).Select(m => m.FileName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray());

        var companions = Win95AssetBaseline.RegisteredRawArchives.Where(a => a.Kind == RawArchiveKind.CompanionFile).ToArray();
        Assert.Contains(companions, c => c.FileName == "m_chs.slf" && c.Required);
        Assert.Contains(companions, c => c.FileName == "m_eng.slf" && !c.Required);

        var dosExempt = Win95AssetBaseline.RegisteredRawArchives.Where(a => a.Kind == RawArchiveKind.DosExempt).ToArray();
        Assert.Contains(dosExempt, d => d.FileName == "voc.mkf" && !string.IsNullOrWhiteSpace(d.ExemptReason));
        Assert.Contains(dosExempt, d => d.FileName == "m.msg" && !string.IsNullOrWhiteSpace(d.ExemptReason));
        Assert.Contains(dosExempt, d => d.FileName == "word.dat" && !string.IsNullOrWhiteSpace(d.ExemptReason));
        Assert.Contains(dosExempt, d => d.FileName == "desc.dat" && !string.IsNullOrWhiteSpace(d.ExemptReason));
        Assert.All(dosExempt, d => Assert.False(d.Required));
    }
}
