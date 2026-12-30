using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class TableDataTextConvTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void GitAttributes_MarksXlsxAsBinaryWithXlsxDiffDriver_AndNoShadowSnapshotsExist()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var gitAttributesPath = Path.Combine(repoRoot, ".gitattributes");
        Assert.True(File.Exists(gitAttributesPath), $"Expected .gitattributes at {gitAttributesPath}");

        var lines = File.ReadAllLines(gitAttributesPath, Utf8NoBom);
        Assert.Contains(
            lines,
            line => string.Equals(line.Trim(), "*.xlsx binary diff=xlsx", StringComparison.Ordinal));

        var dataDir = Path.Combine(repoRoot, "tabledata", "data");
        if (Directory.Exists(dataDir))
        {
            var shadowFiles = Directory.EnumerateFiles(dataDir, "*", SearchOption.AllDirectories)
                .Where(f => Path.GetFileName(f).Contains(".xlsx.", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            Assert.Empty(shadowFiles);
        }
    }

    [Fact]
    public async Task TextConv_MultiSheetFormulaAndCommentFixture_OutputsDeterministicLfTextAndClearDiffs()
    {
        using var fixture = new FixtureDirectory();
        var xlsxPath = Path.Combine(fixture.Root, "balance.xlsx");
        WriteMinimalXlsx(xlsxPath, formulaExpr: "B2*1.5", cachedValue: "150", commentText: "初始平衡备注");

        var run1 = await RunCliInProcessAsync(["tabledata", "textconv", xlsxPath]);
        var run2 = await RunCliInProcessAsync(["tabledata", "textconv", xlsxPath]);

        Assert.Equal(0, run1.ExitCode);
        Assert.Equal(0, run2.ExitCode);
        Assert.Equal(string.Empty, run1.StdErr);
        Assert.Equal(string.Empty, run2.StdErr);
        Assert.Equal(run1.StdOut, run2.StdOut);
        Assert.DoesNotContain("\r", run1.StdOut, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(fixture.Root, ".artifacts")), "textconv must not write .artifacts outside repo.");

        var expected = string.Join('\n',
        [
            "=== Sheet: A_Meta ===",
            "R1\tkey\tvalue\tflag\t#comment",
            "R2\tversion\t\tTRUE\t元数据注释",
            "",
            "=== Sheet: Z_Balance ===",
            "R1\t##var\tbase_atk\tscaled_atk\t#comment\tnote",
            "R2\t\t100\t=B2*1.5 [cached=150]\t初始平衡备注\tRichText",
            "R4\t\t\t=SUM(B2:B2)\t\tFALSE",
        ]) + "\n";

        Assert.Equal(expected, run1.StdOut);

        // Modify formula, cached value, and comment — diff must clearly highlight only the changed line.
        WriteMinimalXlsx(xlsxPath, formulaExpr: "B2*2.0", cachedValue: "200", commentText: "调整后备注");
        var runUpdated = await RunCliInProcessAsync(["tabledata", "textconv", xlsxPath]);
        Assert.Equal(0, runUpdated.ExitCode);
        Assert.Equal(string.Empty, runUpdated.StdErr);
        Assert.NotEqual(run1.StdOut, runUpdated.StdOut);

        var oldLines = run1.StdOut.Split('\n');
        var newLines = runUpdated.StdOut.Split('\n');
        Assert.Equal(oldLines.Length, newLines.Length);
        var changedIndices = Enumerable.Range(0, oldLines.Length)
            .Where(i => !string.Equals(oldLines[i], newLines[i], StringComparison.Ordinal))
            .ToArray();
        Assert.Single(changedIndices);
        Assert.Contains("=B2*1.5 [cached=150]", oldLines[changedIndices[0]], StringComparison.Ordinal);
        Assert.Contains("初始平衡备注", oldLines[changedIndices[0]], StringComparison.Ordinal);
        Assert.Contains("=B2*2.0 [cached=200]", newLines[changedIndices[0]], StringComparison.Ordinal);
        Assert.Contains("调整后备注", newLines[changedIndices[0]], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextConv_RealCommittedTextsWorkbook_RendersAlignedHeaderRowsAndComments()
    {
        var repoRoot = PalCliProcessRunner.FindRepositoryRoot();
        var realXlsx = Path.Combine(repoRoot, "tabledata", "data", "l10n", "texts.xlsx");
        Assert.True(File.Exists(realXlsx), $"Expected committed workbook at {realXlsx}");

        var run1 = await RunCliInProcessAsync(["tabledata", "textconv", realXlsx]);
        var run2 = await RunCliInProcessAsync(["tabledata", "textconv", realXlsx]);

        Assert.Equal(0, run1.ExitCode);
        Assert.Equal(string.Empty, run1.StdErr);
        Assert.Equal(run1.StdOut, run2.StdOut);
        Assert.DoesNotContain("\r", run1.StdOut, StringComparison.Ordinal);
        Assert.Contains("=== Sheet: texts ===\n", run1.StdOut, StringComparison.Ordinal);
        Assert.Contains("R1\t##var\tkey\tzh_cn\t#comment\n", run1.StdOut, StringComparison.Ordinal);
        Assert.Contains("R4\t\ttag.state.status.poison.name\t中毒\t中毒状态标签显示名\n", run1.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TextConv_MissingCorruptOrMalformedWorkbook_FailsClosedWithStderrDiagnostic()
    {
        using var fixture = new FixtureDirectory();

        // 1. Missing file (and verify stderr redacts worktree/host paths via LogPathRedactor)
        var missingPath = Path.Combine(fixture.Root, "does-not-exist.xlsx");
        var missingRes = await RunCliInProcessAsync(["tabledata", "textconv", missingPath]);
        Assert.Equal(1, missingRes.ExitCode);
        Assert.Equal(string.Empty, missingRes.StdOut);
        Assert.Contains("not found", missingRes.StdErr, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.RepositoryRoot, missingRes.StdErr, StringComparison.OrdinalIgnoreCase);

        // 2. Non-zip / corrupt bytes
        var corruptPath = Path.Combine(fixture.Root, "corrupt.xlsx");
        await File.WriteAllBytesAsync(corruptPath, "not-a-zip-archive"u8.ToArray());
        var corruptRes = await RunCliInProcessAsync(["tabledata", "textconv", corruptPath]);
        Assert.Equal(1, corruptRes.ExitCode);
        Assert.Equal(string.Empty, corruptRes.StdOut);
        Assert.Contains("Invalid XLSX", corruptRes.StdErr, StringComparison.Ordinal);

        // 3. Valid ZIP but missing xl/workbook.xml
        var noWorkbookPath = Path.Combine(fixture.Root, "no-workbook.xlsx");
        using (var archive = ZipFile.Open(noWorkbookPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "dummy.txt", "hello");
        }

        var noWorkbookRes = await RunCliInProcessAsync(["tabledata", "textconv", noWorkbookPath]);
        Assert.Equal(1, noWorkbookRes.ExitCode);
        Assert.Equal(string.Empty, noWorkbookRes.StdOut);
        Assert.Contains("xl/workbook.xml", noWorkbookRes.StdErr, StringComparison.Ordinal);

        // 4. Malformed XML in xl/workbook.xml
        var badXmlPath = Path.Combine(fixture.Root, "bad-xml.xlsx");
        using (var archive = ZipFile.Open(badXmlPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "xl/workbook.xml", "<workbook><sheets><unclosed>");
            WriteZipEntry(archive, "xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");
        }

        var badXmlRes = await RunCliInProcessAsync(["tabledata", "textconv", badXmlPath]);
        Assert.Equal(1, badXmlRes.ExitCode);
        Assert.Equal(string.Empty, badXmlRes.StdOut);
        Assert.Contains("xl/workbook.xml", badXmlRes.StdErr, StringComparison.Ordinal);

        // 5. Out-of-range shared string index
        var badSharedStringPath = Path.Combine(fixture.Root, "bad-sst.xlsx");
        using (var archive = ZipFile.Open(badSharedStringPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "xl/workbook.xml",
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"S1\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            WriteZipEntry(archive, "xl/_rels/workbook.xml.rels",
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/sheet1.xml\"/></Relationships>");
            WriteZipEntry(archive, "xl/sharedStrings.xml",
                "<sst xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><si><t>only-zero</t></si></sst>");
            WriteZipEntry(archive, "xl/worksheets/sheet1.xml",
                "<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData><row r=\"1\"><c r=\"A1\" t=\"s\"><v>99</v></c></row></sheetData></worksheet>");
        }

        var badSstRes = await RunCliInProcessAsync(["tabledata", "textconv", badSharedStringPath]);
        Assert.Equal(1, badSstRes.ExitCode);
        Assert.Equal(string.Empty, badSstRes.StdOut);
        Assert.Contains("shared string", badSstRes.StdErr, StringComparison.OrdinalIgnoreCase);

        // 6. Missing worksheet target entry
        var missingSheetPath = Path.Combine(fixture.Root, "missing-sheet.xlsx");
        using (var archive = ZipFile.Open(missingSheetPath, ZipArchiveMode.Create))
        {
            WriteZipEntry(archive, "xl/workbook.xml",
                "<workbook xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\" xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\"><sheets><sheet name=\"MissingSheet\" sheetId=\"1\" r:id=\"rId1\"/></sheets></workbook>");
            WriteZipEntry(archive, "xl/_rels/workbook.xml.rels",
                "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId1\" Type=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet\" Target=\"worksheets/ghost.xml\"/></Relationships>");
        }

        var missingSheetRes = await RunCliInProcessAsync(["tabledata", "textconv", missingSheetPath]);
        Assert.Equal(1, missingSheetRes.ExitCode);
        Assert.Equal(string.Empty, missingSheetRes.StdOut);
        Assert.Contains("worksheets/ghost.xml", missingSheetRes.StdErr, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SetupGitDiff_WritesLocalConfigOnly_EnablesReadableGitDiff_AndLeavesAffectedGitUnaffected()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var repoDir = fixture.RepoDir;
        var globalConfigPath = Path.Combine(fixture.RootDir, "isolated-global.gitconfig");
        var gitEnv = new Dictionary<string, string?>(FakeRepoFixture.CreateGitEnvironment(repoDir), StringComparer.OrdinalIgnoreCase)
        {
            ["GIT_CONFIG_GLOBAL"] = globalConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };

        await RunGitCheckedAsync(repoDir, gitEnv, "init", "-b", "main");
        await RunGitCheckedAsync(repoDir, gitEnv, "config", "--local", "user.name", "Pal Test");
        await RunGitCheckedAsync(repoDir, gitEnv, "config", "--local", "user.email", "pal-test@example.invalid");

        FakeRepoFixture.WriteFile(Path.Combine(repoDir, ".gitattributes"), "*.xlsx binary diff=xlsx\n");
        var xlsxPath = Path.Combine(repoDir, "balance.xlsx");
        WriteMinimalXlsx(xlsxPath, formulaExpr: "B2*1.5", cachedValue: "150", commentText: "初始平衡备注");

        await RunGitCheckedAsync(repoDir, gitEnv, "add", ".gitattributes", "balance.xlsx");
        await RunGitCheckedAsync(repoDir, gitEnv, "commit", "-m", "initial workbook");

        // Run setup-git-diff via the compiled CLI process against the isolated repo.
        var setupOutDir = fixture.CreateArtifactDir("setup-git-diff");
        var setupRes = await PalCliProcessRunner.RunInProcessAsync(
            ["tabledata", "setup-git-diff", "--repo-root", repoDir, "--out", setupOutDir, "--json"],
            workingDirectory: repoDir,
            environmentOverrides: gitEnv);

        Assert.Equal(0, setupRes.ExitCode);
        Assert.Contains("PASS tabledata-setup-git-diff:", setupRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("PAL_SUMMARY_JSON=", setupRes.StdOut, StringComparison.Ordinal);
        Assert.Equal(string.Empty, setupRes.StdErr);

        // Must NEVER touch global git config.
        Assert.False(File.Exists(globalConfigPath), "setup-git-diff must write only local repo config, never global config.");

        // Local git config must point to prebuilt Pal.Build.dll (not dotnet run) and enable cachetextconv.
        var textConvCfg = await RunGitCheckedAsync(repoDir, gitEnv, "config", "--local", "--get", "diff.xlsx.textconv");
        var configuredCmd = textConvCfg.StdOut.Trim();
        Assert.Contains("Pal.Build.dll", configuredCmd, StringComparison.Ordinal);
        Assert.Contains("tabledata textconv", configuredCmd, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet run", configuredCmd, StringComparison.OrdinalIgnoreCase);

        var cacheCfg = await RunGitCheckedAsync(repoDir, gitEnv, "config", "--local", "--get", "diff.xlsx.cachetextconv");
        Assert.Equal("true", cacheCfg.StdOut.Trim());

        // Edit workbook formula, cached value, and #comment, then verify real `git diff` renders readable text diff.
        WriteMinimalXlsx(xlsxPath, formulaExpr: "B2*2.0", cachedValue: "200", commentText: "调整后备注");
        var diffRes = await RunGitCheckedAsync(repoDir, gitEnv, "diff", "--", "balance.xlsx");
        Assert.DoesNotContain("Binary files", diffRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("=== Sheet: Z_Balance ===", diffRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("-R2\t\t100\t=B2*1.5 [cached=150]\t初始平衡备注\tRichText", diffRes.StdOut, StringComparison.Ordinal);
        Assert.Contains("+R2\t\t100\t=B2*2.0 [cached=200]\t调整后备注\tRichText", diffRes.StdOut, StringComparison.Ordinal);

        // Verify AffectedGit (--no-textconv) via an isolated verification repository and CLI process
        // (stripping host GITHUB_* PR env vars so CI pull_request runs do not hijack local Git comparison).
        using var affectedFixture = new FakeRepoFixture();
        await affectedFixture.InitializeVerificationRepositoryAsync();
        var affectedRepo = affectedFixture.RepoDir;
        var affectedEnv = affectedFixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["GIT_CONFIG_GLOBAL"] = Path.Combine(affectedFixture.RootDir, "affected-global.gitconfig"),
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        });

        FakeRepoFixture.WriteFile(Path.Combine(affectedRepo, ".gitattributes"), "*.xlsx binary diff=xlsx\n");
        var affectedXlsx = Path.Combine(affectedRepo, "tabledata", "data", "balance.xlsx");
        Directory.CreateDirectory(Path.GetDirectoryName(affectedXlsx)!);
        WriteMinimalXlsx(affectedXlsx, formulaExpr: "B2*1.5", cachedValue: "150", commentText: "初始平衡备注");
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "config", "--local", "user.name", "Pal Test");
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "config", "--local", "user.email", "pal-test@example.invalid");
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "add", ".gitattributes", "tabledata/data/balance.xlsx");
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "commit", "-m", "add xlsx workbook");
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "config", "--local", "diff.xlsx.textconv", configuredCmd);
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "config", "--local", "diff.xlsx.cachetextconv", "true");

        WriteMinimalXlsx(affectedXlsx, formulaExpr: "B2*2.0", cachedValue: "200", commentText: "调整后备注");
        var affectedOutDir = affectedFixture.CreateArtifactDir("affected-with-textconv");
        var affected = await RunAffectedExplainAsync(affectedRepo, affectedEnv, affectedOutDir);
        Assert.False(string.IsNullOrWhiteSpace(affected.BaseCommit));
        Assert.Contains("tabledata/data/balance.xlsx", affected.Files);

        // Even if diff.xlsx.textconv were broken, AffectedGit (--no-textconv) must still succeed without invoking it.
        await RunGitCheckedAsync(affectedRepo, affectedEnv, "config", "--local", "diff.xlsx.textconv", "nonexistent-textconv-command-must-not-run");
        var brokenOutDir = affectedFixture.CreateArtifactDir("affected-with-broken-textconv");
        var affectedWithBrokenTextconv = await RunAffectedExplainAsync(affectedRepo, affectedEnv, brokenOutDir);
        Assert.False(string.IsNullOrWhiteSpace(affectedWithBrokenTextconv.BaseCommit));
        Assert.Contains("tabledata/data/balance.xlsx", affectedWithBrokenTextconv.Files);
    }

    private static async Task<(string BaseCommit, string[] Files)> RunAffectedExplainAsync(
        string repoDir,
        IReadOnlyDictionary<string, string?> gitEnv,
        string outDir)
    {
        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["test", "affected", "--base", "HEAD", "--explain", "--repo-root", repoDir, "--out", outDir],
            workingDirectory: repoDir,
            environmentOverrides: gitEnv);

        Assert.True(
            result.ExitCode == 0,
            $"test affected --explain failed (exit {result.ExitCode}).\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");

        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "run-summary.json"), Utf8NoBom));
        var plan = doc.RootElement.GetProperty("verification").GetProperty("plan");
        var baseCommit = plan.GetProperty("baseCommit").GetString() ?? string.Empty;
        var files = plan.GetProperty("changes").GetProperty("changedFiles").EnumerateArray().Select(static x => x.GetString() ?? string.Empty).ToArray();
        return (baseCommit, files);
    }

    [Fact]
    public async Task SetupGitDiff_NonGitDirectory_FailsClosed()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var outDir = fixture.CreateArtifactDir("setup-nongit");
        var env = FakeRepoFixture.CreateGitEnvironment(fixture.RepoDir);

        var res = await PalCliProcessRunner.RunInProcessAsync(
            ["tabledata", "setup-git-diff", "--repo-root", fixture.RepoDir, "--out", outDir],
            workingDirectory: fixture.RepoDir,
            environmentOverrides: env);

        Assert.Equal(1, res.ExitCode);
        Assert.Contains("not a Git", res.StdErr, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SetupGitDiff_LinkedWorktree_ConfiguresDiffAndRendersReadableDiff()
    {
        using var fixture = new FakeRepoFixture(createMinimalRepo: true);
        var mainRepo = fixture.RepoDir;
        var worktreeDir = Path.Combine(fixture.RootDir, "wt-linked");
        var globalConfigPath = Path.Combine(fixture.RootDir, "isolated-wt-global.gitconfig");
        var gitEnv = new Dictionary<string, string?>(FakeRepoFixture.CreateGitEnvironment(mainRepo), StringComparer.OrdinalIgnoreCase)
        {
            ["GIT_CONFIG_GLOBAL"] = globalConfigPath,
            ["GIT_CONFIG_NOSYSTEM"] = "1",
        };

        await RunGitCheckedAsync(mainRepo, gitEnv, "init", "-b", "main");
        await RunGitCheckedAsync(mainRepo, gitEnv, "config", "--local", "user.name", "Pal Test");
        await RunGitCheckedAsync(mainRepo, gitEnv, "config", "--local", "user.email", "pal-test@example.invalid");

        FakeRepoFixture.WriteFile(Path.Combine(mainRepo, ".gitattributes"), "*.xlsx binary diff=xlsx\n");
        WriteMinimalXlsx(Path.Combine(mainRepo, "balance.xlsx"), formulaExpr: "B2*1.5", cachedValue: "150", commentText: "初始平衡备注");
        await RunGitCheckedAsync(mainRepo, gitEnv, "add", ".gitattributes", "balance.xlsx");
        await RunGitCheckedAsync(mainRepo, gitEnv, "commit", "-m", "initial");
        await RunGitCheckedAsync(mainRepo, gitEnv, "worktree", "add", "-b", "wt-branch", worktreeDir);

        var setupOutDir = fixture.CreateArtifactDir("setup-wt");
        var setupRes = await PalCliProcessRunner.RunInProcessAsync(
            ["tabledata", "setup-git-diff", "--repo-root", worktreeDir, "--out", setupOutDir],
            workingDirectory: worktreeDir,
            environmentOverrides: gitEnv);

        Assert.Equal(0, setupRes.ExitCode);
        Assert.False(File.Exists(globalConfigPath));

        WriteMinimalXlsx(Path.Combine(worktreeDir, "balance.xlsx"), formulaExpr: "B2*3.0", cachedValue: "300", commentText: "工作树注释");
        var diffRes = await RunGitCheckedAsync(worktreeDir, gitEnv, "diff", "--", "balance.xlsx");
        Assert.Contains("+R2\t\t100\t=B2*3.0 [cached=300]\t工作树注释\tRichText", diffRes.StdOut, StringComparison.Ordinal);
    }

    private static async Task<ProcessRunResult> RunGitCheckedAsync(
        string workingDirectory,
        IReadOnlyDictionary<string, string?> env,
        params string[] args)
    {
        var result = await PalCliProcessRunner.RunProcessAsync("git", args, workingDirectory, env);
        Assert.True(
            result.ExitCode == 0,
            $"git {string.Join(' ', args)} failed (exit {result.ExitCode}).\nSTDOUT:\n{result.StdOut}\nSTDERR:\n{result.StdErr}");
        return result;
    }

    private static void WriteMinimalXlsx(string path, string formulaExpr, string cachedValue, string commentText)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);

        WriteZipEntry(archive, "[Content_Types].xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
              <Override PartName="/xl/sharedStrings.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sharedStrings+xml"/>
              <Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
              <Override PartName="/xl/worksheets/sheet2.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
            </Types>
            """);

        WriteZipEntry(archive, "_rels/.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </Relationships>
            """);

        // Intentionally list Z_Balance before A_Meta to verify deterministic sheet-name sorting.
        WriteZipEntry(archive, "xl/workbook.xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
              <sheets>
                <sheet name="Z_Balance" sheetId="1" r:id="rId1"/>
                <sheet name="A_Meta" sheetId="2" r:id="rId2"/>
              </sheets>
            </workbook>
            """);

        WriteZipEntry(archive, "xl/_rels/workbook.xml.rels",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
              <Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="/xl/worksheets/sheet2.xml"/>
            </Relationships>
            """);

        WriteZipEntry(archive, "xl/sharedStrings.xml",
            $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <sst xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" count="4" uniqueCount="4">
              <si><t>##var</t></si>
              <si><t>{System.Security.SecurityElement.Escape(commentText)}</t></si>
              <si><r><t>Rich</t></r><r><t>Text</t></r><rPh sb="0" eb="1"><t>PHONETIC_IGNORED</t></rPh></si>
              <si><t>元数据注释</t></si>
            </sst>
            """);

        // Sheet 1: Z_Balance (includes shared strings, numeric, formula+cached, formula-only, sparse row, #comment)
        WriteZipEntry(archive, "xl/worksheets/sheet1.xml",
            $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="s"><v>0</v></c>
                  <c r="B1" t="inlineStr"><is><t>base_atk</t></is></c>
                  <c r="C1" t="inlineStr"><is><t>scaled_atk</t></is></c>
                  <c r="D1" t="inlineStr"><is><t>#comment</t></is></c>
                  <c r="E1" t="inlineStr"><is><t>note</t></is></c>
                </row>
                <row r="2">
                  <c r="B2"><v>100</v></c>
                  <c r="C2"><f>{System.Security.SecurityElement.Escape(formulaExpr)}</f><v>{System.Security.SecurityElement.Escape(cachedValue)}</v></c>
                  <c r="D2" t="s"><v>1</v></c>
                  <c r="E2" t="s"><v>2</v></c>
                </row>
                <row r="3"/>
                <row r="4">
                  <c r="C4"><f>SUM(B2:B2)</f></c>
                  <c r="E4" t="b"><v>0</v></c>
                </row>
              </sheetData>
            </worksheet>
            """);

        // Sheet 2: A_Meta (includes sparse cell B2 empty, C2 boolean TRUE, D2 shared string comment)
        WriteZipEntry(archive, "xl/worksheets/sheet2.xml",
            """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
              <sheetData>
                <row r="1">
                  <c r="A1" t="inlineStr"><is><t>key</t></is></c>
                  <c r="B1" t="inlineStr"><is><t>value</t></is></c>
                  <c r="C1" t="inlineStr"><is><t>flag</t></is></c>
                  <c r="D1" t="inlineStr"><is><t>#comment</t></is></c>
                </row>
                <row r="2">
                  <c r="A2" t="inlineStr"><is><t>version</t></is></c>
                  <c r="C2" t="b"><v>1</v></c>
                  <c r="D2" t="s"><v>3</v></c>
                </row>
              </sheetData>
            </worksheet>
            """);
    }

    private static void WriteZipEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
        using var writer = new StreamWriter(entry.Open(), Utf8NoBom);
        writer.Write(content);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunCliInProcessAsync(string[] args)
    {
        using var stdOut = new StringWriter();
        using var stdErr = new StringWriter();
        var redactor = Pal.Core.Logging.LogPathRedactor.CreateFromEnvironment(PalCliProcessRunner.FindRepositoryRoot());
        var io = new PalCliIo(TextReader.Null, stdOut, stdErr, PalCliIo.Null.LoggerFactory, redactor);
        var exitCode = await PalCliApp.RunAsync(args, io);
        return (exitCode, stdOut.ToString(), stdErr.ToString());
    }
}
