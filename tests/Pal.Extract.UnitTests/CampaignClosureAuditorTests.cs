using System.Buffers.Binary;
using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class CampaignClosureAuditorTests
{
    [Fact]
    public void AuditFromChunks_passes_with_zero_missing_across_300_scenes_and_all_domains()
    {
        var fixture = BuildSynthetic300SceneFixture();

        CampaignClosureReport report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects,
            fixture.Scenes,
            fixture.Objects,
            fixture.Scripts,
            fixture.Stores,
            fixture.Enemies,
            fixture.EnemyTeams,
            fixture.Roles,
            fixture.Magics,
            fixture.BattleFields,
            hasDataEffectSprite: true,
            fixture.CompleteAvailability,
            isArchiveChunkPresentAndEmpty: (arch, id) => arch == "mus.mkf" && id == 3,
            isArchiveChunkNonEmpty: (arch, id) => (arch == "mgo.mkf" && id == 71) || (arch == "fbp.mkf" && id is 0 or 1 or 3 or 4 or 5));

        Assert.True(report.Passed, CampaignClosureAuditor.FormatSummary(report));
        Assert.Equal(2, report.FormatVersion);
        Assert.Equal(300, report.SceneCount);
        Assert.Equal(0, report.TotalMissing);
        Assert.Equal(report.TotalRequired, report.TotalFound);

        var byCat = report.Categories.ToDictionary(c => c.Category, StringComparer.Ordinal);
        Assert.Equal(3, byCat["maps"].RequiredCount);             // maps 1, 2, plus 0x0099 dynamic map 99
        Assert.True(byCat["sprites"].RequiredCount >= 9);         // event 10, roles 1..6, follower 20, override 21
        Assert.Equal(7, byCat["palettes"].RequiredCount);         // 0, 2 (0x008B), intro 1/3, plus ending 0, 4, 5, 8
        Assert.Equal(3, byCat["portraits"].RequiredCount);        // 0x003C=5, 0x003D=6, role avatar=3
        Assert.Equal(2, byCat["dialogueMessages"].RequiredCount); // 100, 200
        Assert.Equal(3, byCat["audioBgm"].RequiredCount);         // 2, 14, 17 (BGM 3 skipped as empty chunk)
        Assert.Equal(4, byCat["audioSfx"].RequiredCount);         // 7, 8, 9, 10
        Assert.Equal(1, byCat["cutsceneRng"].RequiredCount);      // 1
        Assert.Equal(5, byCat["cutsceneFbp"].RequiredCount);      // 0, 1, 3, 4, 5
        Assert.Equal(1, byCat["cutsceneMgo"].RequiredCount);      // ending MGO 71
        Assert.Equal(1, byCat["battleEnemySprites"].RequiredCount);
        Assert.Equal(7, byCat["battleFighterSprites"].RequiredCount); // 0..5 + summon 12
        Assert.Equal(1, byCat["battleFireEffects"].RequiredCount);
        Assert.Equal(1, byCat["battleEffectSprite"].RequiredCount);
        Assert.Equal(1, byCat["itemIcons"].RequiredCount);
        Assert.Equal(2, byCat["stores"].RequiredCount);           // store 0 (0x0034) and store 1 (0x0026)

        string jsonText = CampaignClosureAuditor.ToJson(report).ToJsonString();
        string summaryText = CampaignClosureAuditor.FormatSummary(report);
        Assert.Contains("\"formatVersion\":2", jsonText);
        Assert.DoesNotContain("\"scope\":", jsonText);
        Assert.Contains("\"sceneCount\":300", jsonText);
        Assert.Contains("\"totalMissing\":0", jsonText);
        Assert.Contains("PASS", summaryText);
    }

    [Theory]
    [InlineData(5, true, false)]
    [InlineData(5, false, false)]
    [InlineData(5, false, true)]
    [InlineData(0, true, false)]
    public void AuditFromChunks_reports_missing_nonzero_dialogue_portraits_even_for_empty_chunks(
        ushort portrait, bool empty, bool prepared)
    {
        var fixture = BuildSynthetic300SceneFixture(upperPortrait: portrait);
        var availability = fixture.CompleteAvailability with { HasPortrait = id => id is 3 or 6 || (id == 5 && prepared) };
        var report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects, fixture.Scenes, fixture.Objects, fixture.Scripts, fixture.Stores, fixture.Enemies,
            fixture.EnemyTeams, fixture.Roles, fixture.Magics, fixture.BattleFields, true, availability,
            isArchiveChunkPresentAndEmpty: (arch, id) => (arch == "mus.mkf" && id == 3) || (arch == "rgm.mkf" && id == portrait && empty),
            isArchiveChunkNonEmpty: (arch, id) => (arch == "mgo.mkf" && id == 71) || (arch == "fbp.mkf" && id is 0 or 1 or 3 or 4 or 5)
                || (arch == "rgm.mkf" && availability.HasPortrait(id)));
        var portraits = report.Categories.Single(c => c.Category == "portraits");
        Assert.Equal(portrait == 0 || prepared ? Array.Empty<int>() : new[] { 5 }, portraits.MissingIds);
        Assert.Equal(portrait == 0 ? 2 : 3, portraits.RequiredCount);
        Assert.Equal(portrait == 0 || prepared, report.Passed);
    }

    [Theory]
    [InlineData(0, 0, 3, 0)] // Role only.
    [InlineData(5, 6, 7, 3)] // Unreferenced.
    [InlineData(5, 6, 6, 3)] // Lower dialogue.
    [InlineData(0, 3, 3, 1)] // Lower and role.
    [InlineData(3, 3, 3, 1)] // Both dialogues and role, counted once.
    public void AuditFromChunks_only_exempts_empty_portraits_without_dialogue_references(
        ushort upper, ushort lower, int emptyId, int required)
    {
        var fixture = BuildSynthetic300SceneFixture(upper, lower);
        var availability = fixture.CompleteAvailability with { HasPortrait = id => id != emptyId && fixture.CompleteAvailability.HasPortrait(id) };
        var report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects, fixture.Scenes, fixture.Objects, fixture.Scripts, fixture.Stores, fixture.Enemies,
            fixture.EnemyTeams, fixture.Roles, fixture.Magics, fixture.BattleFields, true, availability,
            isArchiveChunkPresentAndEmpty: (arch, id) => (arch == "mus.mkf" && id == 3) || (arch == "rgm.mkf" && id == emptyId));
        var portraits = report.Categories.Single(c => c.Category == "portraits");
        Assert.Equal(required, portraits.RequiredCount);
        Assert.Equal(emptyId == upper || emptyId == lower ? new[] { emptyId } : Array.Empty<int>(), portraits.MissingIds);
    }

    [Theory]
    [InlineData(0, false, false)]
    [InlineData(0, false, true)]
    [InlineData(0, true, false)]
    [InlineData(3, false, false)]
    [InlineData(3, false, true)]
    [InlineData(3, true, false)]
    public void AuditFromChunks_requires_nonempty_fire_effects_including_zero(ushort effect, bool empty, bool prepared)
    {
        var fixture = BuildSynthetic300SceneFixture();
        WriteWord(fixture.Magics, 0, effect);
        var availability = fixture.CompleteAvailability with { HasBattleFireEffect = id => id == 1 || (id == effect && prepared) };
        var report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects, fixture.Scenes, fixture.Objects, fixture.Scripts, fixture.Stores, fixture.Enemies,
            fixture.EnemyTeams, fixture.Roles, fixture.Magics, fixture.BattleFields, true, availability,
            isArchiveChunkPresentAndEmpty: (arch, id) => (arch == "mus.mkf" && id == 3) || (arch == "fire.mkf" && id == effect && empty),
            isArchiveChunkNonEmpty: (arch, id) => (arch == "mgo.mkf" && id == 71) || (arch == "fbp.mkf" && id is 0 or 1 or 3 or 4 or 5)
                || (arch == "fire.mkf" && id == effect && !empty));
        Assert.Equal(empty || prepared, report.Passed);
        var fire = report.Categories.Single(c => c.Category == "battleFireEffects");
        Assert.Equal(empty ? 0 : 1, fire.RequiredCount);
        Assert.Equal(prepared ? 1 : 0, fire.FoundCount);
        Assert.Equal(empty || prepared ? Array.Empty<int>() : new[] { (int)effect }, fire.MissingIds);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(0, false)]
    [InlineData(65535, true)] // Only the summon row references zero; it uses a fighter sprite.
    public void AuditFromChunks_skips_fire_zero_without_a_known_nonempty_ordinary_effect(ushort effect, bool? nonempty)
    {
        var fixture = BuildSynthetic300SceneFixture();
        WriteWord(fixture.Magics, 0, effect);
        var report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects, fixture.Scenes, fixture.Objects, fixture.Scripts, fixture.Stores, fixture.Enemies,
            fixture.EnemyTeams, fixture.Roles, fixture.Magics, fixture.BattleFields, true, fixture.CompleteAvailability,
            isArchiveChunkNonEmpty: nonempty.HasValue ? (arch, id) => arch == "fire.mkf" && id == 0 && nonempty.Value : null);
        var fire = report.Categories.Single(c => c.Category == "battleFireEffects");
        Assert.Equal((0, 0), (fire.RequiredCount, fire.FoundCount));
        Assert.Empty(fire.MissingIds);
    }

    [Theory]
    [InlineData(12, 9, "byte length 168 is divisible by both")]
    [InlineData(15, 7, "object 7 is referenced both as item")]
    [InlineData(8, 0, "enemy view evidence object 8 is outside the 8-record table")]
    public void AuditFromChunks_rejects_invalid_object_evidence_before_claiming_closure(
        int records, ushort learned, string reason)
    {
        var fixture = BuildSynthetic300SceneFixture();
        WriteWord(fixture.Roles, 192 * 2, learned);
        var error = Assert.Throws<InvalidDataException>(() => CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects, fixture.Scenes, fixture.Objects[..(records * 14)], fixture.Scripts,
            fixture.Stores, fixture.Enemies, fixture.EnemyTeams, fixture.Roles, fixture.Magics,
            fixture.BattleFields, true, fixture.CompleteAvailability));
        Assert.Contains(reason, error.Message);
    }

    [Fact]
    public void AuditFromChunks_detects_missing_references_across_domains()
    {
        var fixture = BuildSynthetic300SceneFixture();
        var missingAvailability = fixture.CompleteAvailability with
        {
            HasMap = id => id is 1 or 2,                    // missing dynamic 0x0099 map 99
            HasPalette = id => id is 0 or 1 or 2 or 3 or 4 or 5, // missing ending palette 8
            HasPortrait = id => id is 3 or 6,               // missing portrait 5
            HasAudioBgm = id => id is 2 or 17,              // missing BGM 14
            HasBattleEnemySprite = _ => false,              // missing enemy sprite 0
            HasItemIcon = _ => false,                       // missing item icon 42
        };

        CampaignClosureReport report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects,
            fixture.Scenes,
            fixture.Objects,
            fixture.Scripts,
            fixture.Stores,
            fixture.Enemies,
            fixture.EnemyTeams,
            fixture.Roles,
            fixture.Magics,
            fixture.BattleFields,
            hasDataEffectSprite: true,
            missingAvailability,
            isArchiveChunkPresentAndEmpty: (arch, id) => arch == "mus.mkf" && id == 3,
            isArchiveChunkNonEmpty: (arch, id) => (arch == "mgo.mkf" && id == 71) || (arch == "fbp.mkf" && id is 0 or 1 or 3 or 4 or 5));

        Assert.False(report.Passed);
        Assert.Equal(6, report.TotalMissing);

        var byCat = report.Categories.ToDictionary(c => c.Category, StringComparer.Ordinal);
        Assert.Equal([99], byCat["maps"].MissingIds);
        Assert.Equal([8], byCat["palettes"].MissingIds);
        Assert.Equal([5], byCat["portraits"].MissingIds);
        Assert.Equal([14], byCat["audioBgm"].MissingIds);
        Assert.Equal([0], byCat["battleEnemySprites"].MissingIds);
        Assert.Equal([42], byCat["itemIcons"].MissingIds);

        string summary = CampaignClosureAuditor.FormatSummary(report);
        Assert.Contains("FAIL", summary);
        Assert.Contains("MISSING", summary);
    }

    [Fact]
    public void AuditFromChunks_includes_all_engine_hardcoded_global_assets_when_non_empty()
    {
        var fixture = BuildSynthetic300SceneFixture();
        var missingHardcoded = fixture.CompleteAvailability with
        {
            HasAudioBgm = id => id is 2 or 14 or 17,
            HasAudioSfx = id => id is 7 or 8 or 9 or 10,
            HasCutsceneRng = id => id == 1,
            HasCutsceneFbp = id => id is 0 or 1 or 3 or 4 or 5,
            HasCutsceneMgo = id => id == 71,
        };

        CampaignClosureReport report = CampaignClosureAuditor.AuditFromChunks(
            fixture.EventObjects,
            fixture.Scenes,
            fixture.Objects,
            fixture.Scripts,
            fixture.Stores,
            fixture.Enemies,
            fixture.EnemyTeams,
            fixture.Roles,
            fixture.Magics,
            fixture.BattleFields,
            hasDataEffectSprite: true,
            missingHardcoded,
            isArchiveChunkPresentAndEmpty: (_, _) => false,
            isArchiveChunkNonEmpty: (_, _) => true);

        Assert.False(report.Passed);
        var byCat = report.Categories.ToDictionary(c => c.Category, StringComparer.Ordinal);
        foreach (int id in Win95AssetBaseline.HardcodedBgmIds.Where(i => i is not (2 or 17)))
            Assert.Contains(id, byCat["audioBgm"].MissingIds);
        foreach (int id in Win95AssetBaseline.HardcodedSfxIds)
            Assert.Contains(id, byCat["audioSfx"].MissingIds);
        foreach (int id in Win95AssetBaseline.HardcodedRngIds)
            Assert.Contains(id, byCat["cutsceneRng"].MissingIds);
        Assert.Contains(2, byCat["cutsceneFbp"].MissingIds);
        Assert.Contains(59, byCat["cutsceneFbp"].MissingIds);
        Assert.Contains(73, byCat["cutsceneMgo"].MissingIds);
        Assert.Contains(635, byCat["cutsceneMgo"].MissingIds);
    }



    [Fact]
    public void EvaluateFixedArchive_passes_for_exact_win95_declarations_and_fails_closed_on_undeclared_non_empty_or_missing_audited_chunk()
    {
        FixedArchiveDeclaration dataDecl = Win95AssetBaseline.GetFixedArchive("data.mkf");
        uint[] validLengths = Enumerable.Range(0, 15).Select(i => i is 7 or 8 ? 0u : 16u).ToArray();
        FixedArchiveAuditReport ok = CampaignClosureAuditor.EvaluateFixedArchive(dataDecl, validLengths);
        Assert.True(ok.Passed);
        Assert.Empty(ok.UndeclaredNonEmptyChunks);
        Assert.Equal(15, ok.Chunks.Count);
        Assert.Equal("Exempt", ok.Chunks[7].Status);
        Assert.Equal("Exempt", ok.Chunks[8].Status);
        Assert.Equal("Ok", ok.Chunks[9].Status);

        // Undeclared non-empty chunk at index 15 -> fail-closed
        uint[] extraNonEmpty = [.. validLengths, 4u];
        FixedArchiveAuditReport extraFail = CampaignClosureAuditor.EvaluateFixedArchive(dataDecl, extraNonEmpty);
        Assert.False(extraFail.Passed);
        Assert.Equal([15], extraFail.UndeclaredNonEmptyChunks);

        // Undeclared empty chunk at index 15 -> does not trigger undeclared non-empty failure
        uint[] extraEmpty = [.. validLengths, 0u];
        FixedArchiveAuditReport extraEmptyOk = CampaignClosureAuditor.EvaluateFixedArchive(dataDecl, extraEmpty);
        Assert.True(extraEmptyOk.Passed);
        Assert.Empty(extraEmptyOk.UndeclaredNonEmptyChunks);

        // Missing audited chunk (truncated archive with only 14 chunks) -> fail-closed
        uint[] truncated = validLengths[..14];
        FixedArchiveAuditReport truncatedFail = CampaignClosureAuditor.EvaluateFixedArchive(dataDecl, truncated);
        Assert.False(truncatedFail.Passed);
        Assert.Equal("Missing", truncatedFail.Chunks[14].Status);
    }



    private sealed record SyntheticFixture(
        byte[] EventObjects,
        byte[] Scenes,
        byte[] Objects,
        byte[] Scripts,
        byte[] Stores,
        byte[] Enemies,
        byte[] EnemyTeams,
        byte[] Roles,
        byte[] Magics,
        byte[] BattleFields,
        CampaignClosureAvailability CompleteAvailability);

    private static SyntheticFixture BuildSynthetic300SceneFixture(ushort upperPortrait = 5, ushort lowerPortrait = 6)
    {
        byte[] eventObjects = new byte[2 * 32];
        WriteWord(eventObjects, 0 * 32 + 16, 10);

        byte[] scenes = new byte[301 * 8];
        for (int s = 0; s < 300; s++)
        {
            WriteWord(scenes, s * 8 + 0, (ushort)(s % 2 == 0 ? 1 : 2));
            WriteWord(scenes, s * 8 + 6, (ushort)(s == 0 ? 0 : 2));
        }
        WriteWord(scenes, 300 * 8 + 6, 2);

        byte[] objects = new byte[15 * 14];
        WriteWord(objects, (7 * 7 + 0) * 2, 42);
        WriteWord(objects, (8 * 7 + 0) * 2, 0);

        var scripts = new (ushort Op, ushort P0, ushort P1, ushort P2)[]
        {
            (0x0099, 1, 99, 0),
            (0x0098, 20, 0, 0),
            (0x0065, 0, 21, 0),
            (0x008B, 2, 0, 0),
            (0x003C, upperPortrait, 0, 0),
            (0x003D, lowerPortrait, 0, 0),
            (0xFFFF, 100, 0, 0),
            (0xFFFF, 200, 0, 0),
            (0x0043, 2, 0, 0),
            (0x0045, 14, 0, 0),
            (0x00A3, 1, 17, 0),
            (0x0043, 3, 0, 0), // empty in mus.mkf
            (0x0047, 7, 0, 0),
            (0x0036, 1, 0, 0),
            (0x004A, 1, 0, 0),
            (0x0076, 3, 0, 0),
            (0x00A4, 4, 0, 1),
            (0x00A5, 5, 0, 0),
            (0x0007, 0, 0, 0),
            (0x0031, 4, 0, 0),
            (0x0026, 1, 0, 0),
            (0x0034, 0, 0, 0),
            (0x00A0, 0, 0, 0),
        };
        byte[] scriptRaw = new byte[scripts.Length * 8];
        for (int i = 0; i < scripts.Length; i++)
        {
            WriteWord(scriptRaw, i * 8 + 0, scripts[i].Op);
            WriteWord(scriptRaw, i * 8 + 2, scripts[i].P0);
            WriteWord(scriptRaw, i * 8 + 4, scripts[i].P1);
            WriteWord(scriptRaw, i * 8 + 6, scripts[i].P2);
        }

        byte[] stores = new byte[2 * 18];
        WriteWord(stores, 0, 7);
        byte[] enemies = new byte[1 * 70];
        WriteWord(enemies, 6 * 2, 8);     // Enemy.attackSound = word 6
        byte[] teams = new byte[1 * 10];
        WriteWord(teams, 0, 8);
        byte[] roles = new byte[900];
        for (int r = 0; r < 6; r++)
        {
            WriteWord(roles, (0 * 6 + r) * 2, (ushort)(r == 0 ? 3 : 0));
            WriteWord(roles, (1 * 6 + r) * 2, (ushort)r);
            WriteWord(roles, (2 * 6 + r) * 2, (ushort)(r + 1));
            WriteWord(roles, (3 * 6 + r) * 2, (ushort)(r + 1));
        }
        WriteWord(roles, (69 * 6 + 0) * 2, 9); // PlayerRoles.attackSound = row 69

        byte[] magics = new byte[2 * 32];
        WriteWord(magics, 0 * 32 + 0, 3);
        WriteWord(magics, 0 * 32 + 2, 1);
        WriteWord(magics, 0 * 32 + 30, 10);
        WriteWord(magics, 1 * 32 + 2, 9);
        WriteWord(magics, 1 * 32 + 8, 2); // summonEffect 2 -> F chunk 12

        byte[] battleFields = new byte[2 * 12];

        var availability = new CampaignClosureAvailability(
            HasMap: id => id is 1 or 2 or 99,
            HasSprite: id => id is 1 or 2 or 3 or 4 or 5 or 6 or 10 or 20 or 21,
            HasPalette: id => id is 0 or 1 or 2 or 3 or 4 or 5 or 8,
            HasPortrait: id => id is 3 or 5 or 6,
            HasDialogueMessage: id => id is 100 or 200,
            HasAudioBgm: id => id is 2 or 14 or 17,
            HasAudioSfx: id => id is 7 or 8 or 9 or 10,
            HasCutsceneRng: id => id == 1,
            HasCutsceneFbp: id => id is 0 or 1 or 3 or 4 or 5,
            HasCutsceneMgo: id => id == 71,
            HasBattleEnemySprite: id => id == 0,
            HasBattleFighterSprite: id => id is 0 or 1 or 2 or 3 or 4 or 5 or 12,
            HasBattleFireEffect: id => id == 3,
            HasBattleEffectSprite: id => id == 10,
            HasItemIcon: id => id == 42,
            HasStore: id => id is 0 or 1);

        return new SyntheticFixture(eventObjects, scenes, objects, scriptRaw, stores, enemies, teams, roles, magics, battleFields, availability);
    }

    private static void WriteWord(byte[] buffer, int byteOffset, ushort value) =>
        BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(byteOffset), value);
}
