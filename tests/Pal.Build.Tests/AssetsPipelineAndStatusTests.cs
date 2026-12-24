using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pal.Build.Assets;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class AssetsPipelineAndStatusTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void AssetsStatus_ValidatesGdpcManifests_OutputsRedactedTextAndPureJson()
    {
        using var fixture = new FakeRepoFixture();
        var packDir = Path.Combine(fixture.RootDir, "packs-secret-dir");
        Directory.CreateDirectory(packDir);

        WriteSyntheticGdpc(
            Path.Combine(packDir, "pal-assets.pck"),
            "res://Assets/Packs/pal-assets.manifest.tres",
            "PackKind = \"assets\"\nPrepareSignature = \"raw:sha256-0123456789abcdef\"\n");
        WriteSyntheticGdpc(
            Path.Combine(packDir, "pal-audio.pck"),
            "res://Assets/Packs/pal-audio.manifest.tres",
            "PackKind = \"audio\"\nPrepareSignature = \"raw:sha256-0123456789abcdef\"\n");

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_CACHE_DIR"] = Path.Combine(fixture.RootDir, "cache"),
        });

        var textResult = PalCliProcessRunner.RunCli(
            ["assets", "status", "--assets-pck-dir", packDir, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, textResult.ExitCode);
        Assert.Contains("status=READY", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("source=cli", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("signature=raw:sha256-0123456789abcdef", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("packs=pal-assets.pck,pal-audio.pck", textResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("packs-secret-dir", textResult.StdOut, StringComparison.OrdinalIgnoreCase);

        var jsonResult = PalCliProcessRunner.RunCli(
            ["assets", "status", "--assets-pck-dir", packDir, "--json", "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, jsonResult.ExitCode);
        Assert.DoesNotContain("PAL_SUMMARY_JSON=", jsonResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("packs-secret-dir", jsonResult.StdOut, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(jsonResult.StdOut.Trim());
        Assert.Equal("READY", doc.RootElement.GetProperty("status").GetString());
        Assert.Equal("cli", doc.RootElement.GetProperty("source").GetString());
        Assert.Equal("raw:sha256-0123456789abcdef", doc.RootElement.GetProperty("signature").GetString());
        Assert.False(doc.RootElement.GetProperty("goldensHit").GetBoolean());
    }

    [Theory]
    [InlineData("missing-dir")]
    [InlineData("bad-magic")]
    [InlineData("wrong-kind")]
    public void AssetsStatus_InvalidPacks_FailClosed(string kind)
    {
        using var fixture = new FakeRepoFixture();
        var packDir = Path.Combine(fixture.RootDir, "bad-packs");
        if (kind != "missing-dir")
        {
            Directory.CreateDirectory(packDir);
            if (kind == "bad-magic")
            {
                File.WriteAllBytes(Path.Combine(packDir, "pal-assets.pck"), Encoding.ASCII.GetBytes("NOPE" + new string('\0', 120)));
                WriteSyntheticGdpc(
                    Path.Combine(packDir, "pal-audio.pck"),
                    "res://Assets/Packs/pal-audio.manifest.tres",
                    "PackKind = \"audio\"\nPrepareSignature = \"sig-1\"\n");
            }
            else if (kind == "wrong-kind")
            {
                WriteSyntheticGdpc(
                    Path.Combine(packDir, "pal-assets.pck"),
                    "res://Assets/Packs/pal-assets.manifest.tres",
                    "PackKind = \"audio\"\nPrepareSignature = \"sig-1\"\n");
                WriteSyntheticGdpc(
                    Path.Combine(packDir, "pal-audio.pck"),
                    "res://Assets/Packs/pal-audio.manifest.tres",
                    "PackKind = \"audio\"\nPrepareSignature = \"sig-1\"\n");
            }
        }

        var result = PalCliProcessRunner.RunCli(
            ["assets", "status", "--assets-pck-dir", packDir, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public void AssetsInspect_RedactsPrivatePaths_AndOutputsPureJsonWhenRequested()
    {
        using var fixture = new FakeRepoFixture();
        var rawDir = Path.Combine(fixture.RootDir, "super-secret-raw-dir");
        Directory.CreateDirectory(rawDir);

        var extractJson = """{"versionHint":"win95","archives":[{"name":"C:\\secret\\SSS.MKF","byteLength":1234,"chunkCount":5,"emptyChunkCount":1}]}""";
        var fakeDotnetWin = $"""
            @echo off
            echo {extractJson}
            exit /b 0
            """;
        var fakeDotnetUnix = $"""
            #!/usr/bin/env sh
            printf '%s\n' '{extractJson}'
            exit 0
            """;
        fixture.WriteFakeExecutable("dotnet", fakeDotnetWin, fakeDotnetUnix);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = Path.Combine(fixture.RootDir, "cache"),
        });

        var jsonResult = PalCliProcessRunner.RunCli(
            ["assets", "inspect", "--json", "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, jsonResult.ExitCode);
        Assert.DoesNotContain("PAL_SUMMARY_JSON=", jsonResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-raw-dir", jsonResult.StdOut, StringComparison.OrdinalIgnoreCase);

        using var doc = JsonDocument.Parse(jsonResult.StdOut.Trim());
        Assert.Equal("<redacted:PAL_RAW_DATA_DIR>", doc.RootElement.GetProperty("source").GetString());
        Assert.Equal("win95", doc.RootElement.GetProperty("versionHint").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("archiveCount").GetInt32());
        var first = doc.RootElement.GetProperty("archives")[0];
        Assert.Equal("SSS.MKF", first.GetProperty("fileName").GetString());
        Assert.Equal(4, first.GetProperty("nonEmptyChunks").GetInt32());
    }

    [Fact]
    public void AssetsAudit_InvokesClosureAudit_AndOutputsPureJsonWhenRequested()
    {
        using var fixture = new FakeRepoFixture();
        var rawDir = Path.Combine(fixture.RootDir, "raw-audit");
        var packDir = Path.Combine(fixture.RootDir, "packs-audit");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(packDir);
        WriteSyntheticGdpc(
            Path.Combine(packDir, "pal-assets.pck"),
            "res://Assets/Packs/pal-assets.manifest.tres",
            "PackKind = \"assets\"\nPrepareSignature = \"raw:sha256-abcdef0123456789\"\n");
        WriteSyntheticGdpc(
            Path.Combine(packDir, "pal-audio.pck"),
            "res://Assets/Packs/pal-audio.manifest.tres",
            "PackKind = \"audio\"\nPrepareSignature = \"raw:sha256-abcdef0123456789\"\n");

        // Fake dotnet that locates --output <file> and writes audit JSON.
        var winScript = """
            @echo off
            setlocal enabledelayedexpansion
            set OUT=
            :loop
            if "%~1"=="" goto done
            if "%~1"=="--output" (
                set OUT=%~2
                shift
                shift
                goto loop
            )
            shift
            goto loop
            :done
            if not "!OUT!"=="" (
                > "!OUT!" echo {"passed":true,"missingCount":0}
            )
            echo Layer A closure audit passed.
            exit /b 0
            """;
        var unixScript = """
            #!/usr/bin/env sh
            out=""
            while [ $# -gt 0 ]; do
                if [ "$1" = "--output" ]; then
                    out="$2"
                    shift 2
                    continue
                fi
                shift
            done
            if [ -n "$out" ]; then
                printf '{"passed":true,"missingCount":0}\n' > "$out"
            fi
            echo "Layer A closure audit passed."
            exit 0
            """;
        fixture.WriteFakeExecutable("dotnet", winScript, unixScript);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = Path.Combine(fixture.RootDir, "cache"),
        });

        var jsonResult = PalCliProcessRunner.RunCli(
            ["assets", "audit", "--assets-pck-dir", packDir, "--json", "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, jsonResult.ExitCode);
        Assert.DoesNotContain("PAL_SUMMARY_JSON=", jsonResult.StdOut, StringComparison.Ordinal);
        using var doc = JsonDocument.Parse(jsonResult.StdOut.Trim());
        Assert.True(doc.RootElement.GetProperty("passed").GetBoolean());
        Assert.Equal(0, doc.RootElement.GetProperty("missingCount").GetInt32());
    }

    [Fact]
    public void AssetsPrepare_Full12DomainPipeline_StagesIncrementally_HitsCacheOnSecondRun_AndAuditsClosure()
    {
        using var fixture = new FakeRepoFixture();
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Assets"));
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"), "<Project />\n");

        var rawDir = Path.Combine(fixture.RootDir, "raw-full");
        Directory.CreateDirectory(rawDir);
        foreach (var archive in new[]
        {
            "sss.mkf", "data.mkf", "map.mkf", "gop.mkf", "mgo.mkf",
            "pat.mkf", "rgm.mkf", "m_chs.slf", "m_eng.slf", "mus.mkf", "sounds.mkf",
        })
        {
            File.WriteAllBytes(Path.Combine(rawDir, archive), Encoding.UTF8.GetBytes("raw-" + archive));
        }

        var cacheDir = Path.Combine(fixture.RootDir, "cache-full");

        // Fake dotnet handles build + Pal.Extract commands (creates --output dirs or audit report).
        var fakeDotnetWin = """
            @echo off
            setlocal enabledelayedexpansion
            >> "%PAL_TEST_CALLS_LOG%" echo dotnet %*
            set CMD=
            set OUT=
            :loop
            if "%~1"=="" goto done
            if "%~1"=="extract-dialogue" set CMD=extract
            if "%~1"=="export-events" set CMD=extract
            if "%~1"=="extract-world" set CMD=extract
            if "%~1"=="export-audio" set CMD=extract
            if "%~1"=="export-cutscenes" set CMD=extract
            if "%~1"=="export-battle-images" set CMD=extract
            if "%~1"=="export-campaign-data" set CMD=campaign
            if "%~1"=="audit-campaign-closure" set CMD=audit
            if "%~1"=="--output" (
                set OUT=%~2
                shift
                shift
                goto loop
            )
            shift
            goto loop
            :done
            if "!CMD!"=="extract" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\marker.txt" echo ok
            )
            if "!CMD!"=="campaign" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\campaign-data.json" echo {}
            )
            if "!CMD!"=="audit" if not "!OUT!"=="" (
                > "!OUT!" echo {"passed":true}
                echo Layer A closure audit passed.
            )
            exit /b 0
            """;
        var fakeDotnetUnix = """
            #!/usr/bin/env sh
            printf 'dotnet %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            cmd=""
            out=""
            while [ $# -gt 0 ]; do
                case "$1" in
                    extract-dialogue|export-events|extract-world|export-audio|export-cutscenes|export-battle-images) cmd="extract" ;;
                    export-campaign-data) cmd="campaign" ;;
                    audit-campaign-closure) cmd="audit" ;;
                    --output) out="$2"; shift 2; continue ;;
                esac
                shift
            done
            if [ "$cmd" = "extract" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo ok > "$out/marker.txt"
            elif [ "$cmd" = "campaign" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo '{}' > "$out/campaign-data.json"
            elif [ "$cmd" = "audit" ] && [ -n "$out" ]; then
                echo '{"passed":true}' > "$out"
                echo "Layer A closure audit passed."
            fi
            exit 0
            """;
        fixture.WriteFakeExecutable("dotnet", fakeDotnetWin, fakeDotnetUnix);

        // Fake godot handles --version and each Prepare*.tscn scene by writing the expected marker file & stdout marker.
        var fakeGodotWin = """
            @echo off
            setlocal enabledelayedexpansion
            if "%~1"=="--version" (
                echo 4.7.2.stable.mono.official.ed1daf0bf
                exit /b 0
            )
            >> "%PAL_TEST_CALLS_LOG%" echo godot %*
            set OUT=
            set SCENE=
            :loop
            if "%~1"=="" goto done
            if "%~1"=="res://Editor/PrepareDialogue.tscn" set SCENE=dialogue
            if "%~1"=="res://Editor/PrepareWorld.tscn" set SCENE=world
            if "%~1"=="res://Editor/PrepareAudio.tscn" set SCENE=audio
            if "%~1"=="res://Editor/PrepareCutscenes.tscn" set SCENE=cutscenes
            if "%~1"=="res://Editor/PrepareFireEffects.tscn" set SCENE=fire
            if "%~1"=="res://Editor/PrepareItemBitmaps.tscn" set SCENE=ball
            if "%~1"=="res://Editor/PrepareCampaignData.tscn" set SCENE=campaign
            if "%~1"=="--prepare-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--world-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--audio-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--cutscene-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--fire-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--effect-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--ui-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--f-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--abc-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--ball-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--campaign-output" ( set OUT=%~2& shift& shift& goto loop )
            shift
            goto loop
            :done
            if "!SCENE!"=="dialogue" (
                mkdir "!OUT!\Dialogue" 2>nul
                > "!OUT!\Dialogue\Font.tres" echo [gd_resource]
                echo PAL_PREPARE_DIALOGUE_NATIVE
            )
            if "!SCENE!"=="world" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\WorldManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_WORLD_NATIVE
            )
            if "!SCENE!"=="audio" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalAudioManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_AUDIO:bgm=1;sfx=1;
            )
            if "!SCENE!"=="cutscenes" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalCutsceneManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;
            )
            if "!SCENE!"=="fire" (
                mkdir "!OUT!\Sprites" 2>nul
                > "!OUT!\Sprites\9.res" echo ok
                > "!OUT!\Sprites\10.res" echo ok
                echo PAL_PREPARE_FIRE_EFFECTS:1
            )
            if "!SCENE!"=="ball" (
                mkdir "!OUT!\Sprites" 2>nul
                > "!OUT!\Sprites\1.res" echo ok
                echo PAL_PREPARE_ITEM_BITMAPS:1
            )
            if "!SCENE!"=="campaign" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalCampaignData.tres" echo [gd_resource]
                echo PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres
            )
            exit /b 0
            """;
        var fakeGodotUnix = """
            #!/usr/bin/env sh
            if [ "$1" = "--version" ]; then
                echo "4.7.2.stable.mono.official.ed1daf0bf"
                exit 0
            fi
            printf 'godot %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            scene=""
            out=""
            while [ $# -gt 0 ]; do
                case "$1" in
                    res://Editor/PrepareDialogue.tscn) scene="dialogue" ;;
                    res://Editor/PrepareWorld.tscn) scene="world" ;;
                    res://Editor/PrepareAudio.tscn) scene="audio" ;;
                    res://Editor/PrepareCutscenes.tscn) scene="cutscenes" ;;
                    res://Editor/PrepareFireEffects.tscn) scene="fire" ;;
                    res://Editor/PrepareItemBitmaps.tscn) scene="ball" ;;
                    res://Editor/PrepareCampaignData.tscn) scene="campaign" ;;
                    --*-output) out="$2"; shift 2; continue ;;
                esac
                shift
            done
            case "$scene" in
                dialogue) mkdir -p "$out/Dialogue"; echo "[gd_resource]" > "$out/Dialogue/Font.tres"; echo "PAL_PREPARE_DIALOGUE_NATIVE" ;;
                world) mkdir -p "$out"; echo "[gd_resource]" > "$out/WorldManifest.tres"; echo "PAL_PREPARE_WORLD_NATIVE" ;;
                audio) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalAudioManifest.tres"; echo "PAL_PREPARE_AUDIO:bgm=1;sfx=1;" ;;
                cutscenes) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalCutsceneManifest.tres"; echo "PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;" ;;
                fire) mkdir -p "$out/Sprites"; echo ok > "$out/Sprites/9.res"; echo ok > "$out/Sprites/10.res"; echo "PAL_PREPARE_FIRE_EFFECTS:1" ;;
                ball) mkdir -p "$out/Sprites"; echo ok > "$out/Sprites/1.res"; echo "PAL_PREPARE_ITEM_BITMAPS:1" ;;
                campaign) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalCampaignData.tres"; echo "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres" ;;
            esac
            exit 0
            """;
        fixture.WriteFakeExecutable("fake-godot", fakeGodotWin, fakeGodotUnix);
        var fakeGodotPath = Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? "fake-godot.cmd" : "fake-godot");

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
        });

        // First run: stages all 12 domains + runs Layer A closure audit.
        var first = PalCliProcessRunner.RunCli(
            ["assets", "prepare", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(120));

        Assert.True(first.ExitCode == 0, first.StdOut + "\n" + first.StdErr);
        Assert.Contains("audit-campaign-closure", string.Join("\n", fixture.ReadCalls()), StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")), "Transient src/Pal.Game/Assets must be cleaned up.");

        var stagingManifestPath = Directory.EnumerateFiles(Path.Combine(cacheDir, "staging"), "cache-manifest.json", SearchOption.AllDirectories).Single();
        using (var manifestDoc = JsonDocument.Parse(File.ReadAllText(stagingManifestPath, Encoding.UTF8)))
        {
            Assert.Equal("res://Assets", manifestDoc.RootElement.GetProperty("assetRootUri").GetString());
        }

        // Second run: cache hit (zero new Godot invocations, still runs Layer A audit).
        File.Delete(fixture.CallsLogPath);
        var second = PalCliProcessRunner.RunCli(
            ["assets", "prepare", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(30));

        Assert.True(second.ExitCode == 0, second.StdOut + "\n" + second.StdErr);
        var secondCalls = fixture.ReadCalls();
        Assert.DoesNotContain(secondCalls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.Contains(secondCalls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));
    }

    [Fact]
    public void SubdomainPlan_RejectsLegacyWorldCacheForCompactMaps()
    {
        var plan = ExternalAssetPackInspector.GetSubdomainPlan(new Dictionary<string, string>());
        var world = Assert.Single(plan, s => s.Name == "world");
        var legacyPayload = string.Join('\n',
        [
            "name=world",
            "root=res://Assets",
            "params=scenes=all;palette=0;lighting=day;no-preview",
            "data.mkf|<absent>", "gop.mkf|<absent>", "map.mkf|<absent>",
            "mgo.mkf|<absent>", "pat.mkf|<absent>", "sss.mkf|<absent>",
        ]);
        var legacyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(legacyPayload)))
            .ToLowerInvariant()[..16];

        Assert.NotEqual(legacyHash, world.Hash);
    }

    [Fact]
    public void SubdomainPlan_IncludesCanonicalVirtualRootInCacheSignature()
    {
        var rawHashes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["data.mkf"] = "data.mkf|10|aaa",
            ["m_chs.slf"] = "m_chs.slf|10|bbb",
            ["m_eng.slf"] = "m_eng.slf|10|ccc",
            ["rgm.mkf"] = "rgm.mkf|10|ddd",
        };

        var plan = ExternalAssetPackInspector.GetSubdomainPlan(rawHashes);
        var dialogue = Assert.Single(plan, s => s.Name == "dialogue");

        var expectedCanonicalPayload = string.Join('\n',
        [
            "name=dialogue",
            "root=res://Assets",
            "params=extract-dialogue-all-portraits-mobile-ui-v2",
            "data.mkf|10|aaa",
            "m_chs.slf|10|bbb",
            "m_eng.slf|10|ccc",
            "rgm.mkf|10|ddd",
        ]);
        var expectedHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(expectedCanonicalPayload)))
            .ToLowerInvariant()[..16];

        Assert.Equal(expectedHash, dialogue.Hash);
        Assert.Equal("res://Assets/Packs", ExternalAssetPackInspector.ExternalPackManifestUriPrefix);
    }

    [Fact]
    public void AssetsStage_Full12DomainPipeline_StagesIncrementally_WritesAuditMarker_HitsCache_AndRebuildsDirtySubdomain()
    {
        using var fixture = new FakeRepoFixture();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // 1. Cold run: stages all 12 domains, cleans transient src/Pal.Game/Assets, runs closure audit, writes audit marker.
        var first = PalCliProcessRunner.RunCli(
            ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(120));

        Assert.True(first.ExitCode == 0, first.StdOut + "\n" + first.StdErr);
        Assert.Contains("closureAudit=PASSED", first.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain(rawDir, first.StdOut, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(cacheDir, first.StdOut, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")), "Transient src/Pal.Game/Assets must be cleaned up.");

        var stagingManifestPath = Directory.EnumerateFiles(Path.Combine(cacheDir, "staging"), "cache-manifest.json", SearchOption.AllDirectories).Single();
        var stagingDir = Path.GetDirectoryName(stagingManifestPath)!;
        using (var manifestDoc = JsonDocument.Parse(File.ReadAllText(stagingManifestPath, Encoding.UTF8)))
        {
            Assert.Equal("res://Assets", manifestDoc.RootElement.GetProperty("assetRootUri").GetString());
        }

        var auditStampPath = Path.Combine(stagingDir, ".stamps", "closure-audit.json");
        Assert.True(File.Exists(auditStampPath), "Expected closure audit ready marker at .stamps/closure-audit.json.");
        using (var auditDoc = JsonDocument.Parse(File.ReadAllText(auditStampPath, Encoding.UTF8)))
        {
            Assert.True(auditDoc.RootElement.GetProperty("passed").GetBoolean());
            Assert.Equal("res://Assets", auditDoc.RootElement.GetProperty("assetRootUri").GetString());
            Assert.False(string.IsNullOrWhiteSpace(auditDoc.RootElement.GetProperty("planHash").GetString()));
        }

        // 2. Warm run: cache hit (zero Godot invocations), still runs closure audit.
        File.Delete(fixture.CallsLogPath);
        var second = PalCliProcessRunner.RunCli(
            ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(30));

        Assert.True(second.ExitCode == 0, second.StdOut + "\n" + second.StdErr);
        Assert.Contains("staging=staging-hit", second.StdOut, StringComparison.Ordinal);
        var secondCalls = fixture.ReadCalls();
        Assert.DoesNotContain(secondCalls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.Contains(secondCalls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));

        // 3. Partial invalidation: tamper with dialogue subdomain stamp hash -> only dialogue rebuilds.
        var dialogueStampPath = Path.Combine(stagingDir, ".stamps", "dialogue.json");
        File.WriteAllText(dialogueStampPath, """{"name":"dialogue","hash":"stale-legacy-hash"}""", Utf8NoBom);
        File.Delete(fixture.CallsLogPath);

        var third = PalCliProcessRunner.RunCli(
            ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(third.ExitCode == 0, third.StdOut + "\n" + third.StdErr);
        Assert.Contains("staged(1 rebuilt)", third.StdOut, StringComparison.Ordinal);
        var thirdGodotCalls = fixture.ReadCalls().Where(line => line.StartsWith("godot ", StringComparison.Ordinal)).ToList();
        Assert.Single(thirdGodotCalls);
        Assert.Contains("PrepareDialogue.tscn", thirdGodotCalls[0], StringComparison.Ordinal);
    }

    [Fact]
    public void AssetsStage_LegacyWorldStamp_RebuildsOnlyWorld_ThenHitsCacheAndStillAudits()
    {
        using var fixture = new FakeRepoFixture();
        var (_, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        IReadOnlyList<string> Stage(int timeoutSeconds, string expectedStatus)
        {
            File.Delete(fixture.CallsLogPath);
            var result = PalCliProcessRunner.RunCli(
                ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
                fixture.RepoDir, env, timeout: TimeSpan.FromSeconds(timeoutSeconds));
            Assert.True(result.ExitCode == 0, result.StdOut + "\n" + result.StdErr);
            Assert.Contains("staging=" + expectedStatus, result.StdOut, StringComparison.Ordinal);
            Assert.Contains("closureAudit=PASSED", result.StdOut, StringComparison.Ordinal);
            var calls = fixture.ReadCalls();
            Assert.Contains(calls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));
            return calls;
        }

        // Reconstruct the pre-compact signature from the six actual fixture archives, not the current plan.
        string WorldHash(string parameters)
        {
            var lines = new List<string> { "name=world", "root=res://Assets", "params=" + parameters };
            foreach (var name in new[] { "data.mkf", "gop.mkf", "map.mkf", "mgo.mkf", "pat.mkf", "sss.mkf" })
            {
                var bytes = File.ReadAllBytes(Path.Combine(rawDir, name));
                lines.Add($"{name}|{bytes.Length}|{Convert.ToHexStringLower(SHA256.HashData(bytes))}");
            }
            return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', lines))))[..16];
        }

        const string legacyParameters = "scenes=all;palette=0;lighting=day;no-preview";
        var legacyHash = WorldHash(legacyParameters);
        var compactHash = WorldHash(legacyParameters + ";map=u32");
        Stage(120, "staged(12 rebuilt)");
        var stagingDir = Directory.EnumerateDirectories(Path.Combine(cacheDir, "staging")).Single();
        var stampPath = Path.Combine(stagingDir, ".stamps", "world.json");
        var stamp = JsonNode.Parse(File.ReadAllText(stampPath, Encoding.UTF8))!.AsObject();
        Assert.Equal(compactHash, stamp["hash"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(stagingDir, "World", "WorldManifest.tres")));
        stamp["hash"] = legacyHash;
        File.WriteAllText(stampPath, stamp.ToJsonString(), Utf8NoBom);

        var rebuilt = Stage(60, "staged(1 rebuilt)");
        var godotCall = Assert.Single(rebuilt, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.Contains("res://Editor/PrepareWorld.tscn", godotCall, StringComparison.Ordinal);
        using var repaired = JsonDocument.Parse(File.ReadAllText(stampPath, Encoding.UTF8));
        Assert.Equal(compactHash, repaired.RootElement.GetProperty("hash").GetString());

        var warm = Stage(30, "staging-hit");
        Assert.DoesNotContain(warm, line => line.StartsWith("godot ", StringComparison.Ordinal));
    }

    [Fact]
    public void AssetsStage_AuditFailure_FailsClosed_AndInvalidatesAuditMarker()
    {
        using var fixture = new FakeRepoFixture();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var envPass = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // First stage succeeds and creates closure-audit.json.
        var initial = PalCliProcessRunner.RunCli(
            ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            envPass,
            timeout: TimeSpan.FromSeconds(120));
        Assert.True(initial.ExitCode == 0, initial.StdOut + "\n" + initial.StdErr);

        var stagingManifestPath = Directory.EnumerateFiles(Path.Combine(cacheDir, "staging"), "cache-manifest.json", SearchOption.AllDirectories).Single();
        var stagingDir = Path.GetDirectoryName(stagingManifestPath)!;
        var auditStampPath = Path.Combine(stagingDir, ".stamps", "closure-audit.json");
        Assert.True(File.Exists(auditStampPath));

        // Now invalidate dialogue and make closure audit fail -> must fail closed and remove stale audit marker.
        File.WriteAllText(Path.Combine(stagingDir, ".stamps", "dialogue.json"), """{"name":"dialogue","hash":"stale-hash"}""", Utf8NoBom);
        var envFail = new Dictionary<string, string?>(envPass, StringComparer.OrdinalIgnoreCase)
        {
            ["PAL_TEST_FAIL_AUDIT"] = "1",
        };
        var outDir = fixture.CreateArtifactDir("stage-audit-fail");
        var failed = PalCliProcessRunner.RunCli(
            ["assets", "stage", "--godot-path", fakeGodotPath, "--out", outDir, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            envFail,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(
            failed.ExitCode == 1,
            $"Expected exit 1, got {failed.ExitCode}.\nSTDOUT:\n{failed.StdOut}\nSTDERR:\n{failed.StdErr}\nCALLS:\n{string.Join("\n", fixture.ReadCalls())}");
        Assert.False(File.Exists(auditStampPath), "Stale closure-audit.json must be removed when rebuild or audit fails.");
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")), "Transient src/Pal.Game/Assets must be cleaned up even on failure.");
        var summaryPath = Path.Combine(outDir, "run-summary.json");
        Assert.True(File.Exists(summaryPath));
        using var summaryDoc = JsonDocument.Parse(File.ReadAllText(summaryPath, Encoding.UTF8));
        Assert.Equal("error", summaryDoc.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void AssetsPack_CanonicalPipeline_ReusesStagedIntermediate_AndWorksOutOfTheBoxOnColdCache()
    {
        using var fixture = new FakeRepoFixture();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // 1. Cold cache: `assets pack` triggers stage + closure audit + pack out-of-the-box.
        var coldPackOut = Path.Combine(fixture.RootDir, "packs-cold");
        var coldPack = PalCliProcessRunner.RunCli(
            ["assets", "pack", "--out-dir", coldPackOut, "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(120));

        Assert.True(coldPack.ExitCode == 0, coldPack.StdOut + "\n" + coldPack.StdErr);
        Assert.True(File.Exists(Path.Combine(coldPackOut, "pal-assets.pck")));
        Assert.True(File.Exists(Path.Combine(coldPackOut, "pal-audio.pck")));
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")), "Transient src/Pal.Game/Assets must be cleaned up.");

        var stagingManifestPath = Directory.EnumerateFiles(Path.Combine(cacheDir, "staging"), "cache-manifest.json", SearchOption.AllDirectories).Single();
        var stagingDir = Path.GetDirectoryName(stagingManifestPath)!;
        Assert.True(File.Exists(Path.Combine(stagingDir, ".stamps", "closure-audit.json")));

        // 2. Warm cache: `assets pack` reuses staged intermediate (zero Prepare*.tscn calls), runs PackExternalAssets.tscn.
        File.Delete(fixture.CallsLogPath);
        var warmPackOut = Path.Combine(fixture.RootDir, "packs-warm");
        var warmPack = PalCliProcessRunner.RunCli(
            ["assets", "pack", "--out-dir", warmPackOut, "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(60));

        Assert.True(warmPack.ExitCode == 0, warmPack.StdOut + "\n" + warmPack.StdErr);
        Assert.Contains("staging=staging-hit", warmPack.StdOut, StringComparison.Ordinal);
        var warmGodotCalls = fixture.ReadCalls().Where(line => line.StartsWith("godot ", StringComparison.Ordinal)).ToList();
        Assert.Single(warmGodotCalls);
        Assert.Contains("PackExternalAssets.tscn", warmGodotCalls[0], StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(warmPackOut, "pal-assets.pck")));
        Assert.True(File.Exists(Path.Combine(warmPackOut, "pal-audio.pck")));
    }

    private static (string GameDir, string RawDir, string CacheDir, string FakeGodotPath) SetupFakeStagingToolchain(FakeRepoFixture fixture)
    {
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(gameDir);
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");
        FakeRepoFixture.WriteFile(Path.Combine(fixture.RepoDir, "tools", "Pal.Extract", "Pal.Extract.csproj"), "<Project />\n");

        var rawDir = Path.Combine(fixture.RootDir, "raw-stage-secret");
        Directory.CreateDirectory(rawDir);
        foreach (var archive in new[]
        {
            "sss.mkf", "data.mkf", "map.mkf", "gop.mkf", "mgo.mkf",
            "pat.mkf", "rgm.mkf", "m_chs.slf", "m_eng.slf", "mus.mkf", "sounds.mkf",
        })
        {
            File.WriteAllBytes(Path.Combine(rawDir, archive), Encoding.UTF8.GetBytes("raw-" + archive));
        }

        var cacheDir = Path.Combine(fixture.RootDir, "cache-stage-secret");

        var fakeDotnetWin = """
            @echo off
            setlocal enabledelayedexpansion
            >> "%PAL_TEST_CALLS_LOG%" echo dotnet %*
            set CMD=
            set OUT=
            :loop
            if "%~1"=="" goto done
            if "%~1"=="extract-dialogue" set CMD=extract
            if "%~1"=="export-events" set CMD=extract
            if "%~1"=="extract-world" set CMD=extract
            if "%~1"=="export-audio" set CMD=extract
            if "%~1"=="export-cutscenes" set CMD=extract
            if "%~1"=="export-battle-images" set CMD=extract
            if "%~1"=="export-campaign-data" set CMD=campaign
            if "%~1"=="audit-campaign-closure" set CMD=audit
            if "%~1"=="--output" (
                set OUT=%~2
                shift
                shift
                goto loop
            )
            shift
            goto loop
            :done
            if "!CMD!"=="extract" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\marker.txt" echo ok
            )
            if "!CMD!"=="campaign" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\campaign-data.json" echo {}
            )
            if "!CMD!"=="audit" (
                if "!PAL_TEST_FAIL_AUDIT!"=="1" goto fail_audit
                if not "!OUT!"=="" > "!OUT!" echo {"passed":true}
                echo Layer A closure audit passed.
                exit /b 0
            )
            exit /b 0
            :fail_audit
            echo Layer A closure audit failed: missing resource. 1>&2
            exit /b 1
            """;
        var fakeDotnetUnix = """
            #!/usr/bin/env sh
            printf 'dotnet %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            cmd=""
            out=""
            while [ $# -gt 0 ]; do
                case "$1" in
                    extract-dialogue|export-events|extract-world|export-audio|export-cutscenes|export-battle-images) cmd="extract" ;;
                    export-campaign-data) cmd="campaign" ;;
                    audit-campaign-closure) cmd="audit" ;;
                    --output) out="$2"; shift 2; continue ;;
                esac
                shift
            done
            if [ "$cmd" = "extract" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo ok > "$out/marker.txt"
            elif [ "$cmd" = "campaign" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo '{}' > "$out/campaign-data.json"
            elif [ "$cmd" = "audit" ]; then
                if [ "${PAL_TEST_FAIL_AUDIT:-}" = "1" ]; then
                    echo "Layer A closure audit failed: missing resource." >&2
                    exit 1
                fi
                if [ -n "$out" ]; then
                    echo '{"passed":true}' > "$out"
                fi
                echo "Layer A closure audit passed."
            fi
            exit 0
            """;
        fixture.WriteFakeExecutable("dotnet", fakeDotnetWin, fakeDotnetUnix);

        var fakeGodotWin = """
            @echo off
            setlocal enabledelayedexpansion
            if "%~1"=="--version" (
                echo 4.7.2.stable.mono.official.ed1daf0bf
                exit /b 0
            )
            >> "%PAL_TEST_CALLS_LOG%" echo godot %*
            set OUT=
            set SCENE=
            :loop
            if "%~1"=="" goto done
            if "%~1"=="res://Editor/PrepareDialogue.tscn" set SCENE=dialogue
            if "%~1"=="res://Editor/PrepareWorld.tscn" set SCENE=world
            if "%~1"=="res://Editor/PrepareAudio.tscn" set SCENE=audio
            if "%~1"=="res://Editor/PrepareCutscenes.tscn" set SCENE=cutscenes
            if "%~1"=="res://Editor/PrepareFireEffects.tscn" set SCENE=fire
            if "%~1"=="res://Editor/PrepareItemBitmaps.tscn" set SCENE=ball
            if "%~1"=="res://Editor/PrepareCampaignData.tscn" set SCENE=campaign
            if "%~1"=="res://Editor/PackExternalAssets.tscn" set SCENE=pack
            if "%~1"=="--prepare-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--world-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--audio-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--cutscene-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--fire-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--effect-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--ui-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--f-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--abc-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--ball-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--campaign-output" ( set OUT=%~2& shift& shift& goto loop )
            if "%~1"=="--out-dir" ( set OUT=%~2& shift& shift& goto loop )
            shift
            goto loop
            :done
            if "!SCENE!"=="dialogue" (
                mkdir "!OUT!\Dialogue" 2>nul
                > "!OUT!\Dialogue\Font.tres" echo [gd_resource]
                echo PAL_PREPARE_DIALOGUE_NATIVE
            )
            if "!SCENE!"=="world" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\WorldManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_WORLD_NATIVE
            )
            if "!SCENE!"=="audio" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalAudioManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_AUDIO:bgm=1;sfx=1;
            )
            if "!SCENE!"=="cutscenes" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalCutsceneManifest.tres" echo [gd_resource]
                echo PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;
            )
            if "!SCENE!"=="fire" (
                mkdir "!OUT!\Sprites" 2>nul
                > "!OUT!\Sprites\9.res" echo ok
                > "!OUT!\Sprites\10.res" echo ok
                echo PAL_PREPARE_FIRE_EFFECTS:1
            )
            if "!SCENE!"=="ball" (
                mkdir "!OUT!\Sprites" 2>nul
                > "!OUT!\Sprites\1.res" echo ok
                echo PAL_PREPARE_ITEM_BITMAPS:1
            )
            if "!SCENE!"=="campaign" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\PalCampaignData.tres" echo [gd_resource]
                echo PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres
            )
            if "!SCENE!"=="pack" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\pal-assets.pck" echo GDPC
                > "!OUT!\pal-audio.pck" echo GDPC
                echo PAL_PACK_EXTERNAL_ASSETS:ok
            )
            exit /b 0
            """;
        var fakeGodotUnix = """
            #!/usr/bin/env sh
            if [ "$1" = "--version" ]; then
                echo "4.7.2.stable.mono.official.ed1daf0bf"
                exit 0
            fi
            printf 'godot %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            scene=""
            out=""
            while [ $# -gt 0 ]; do
                case "$1" in
                    res://Editor/PrepareDialogue.tscn) scene="dialogue" ;;
                    res://Editor/PrepareWorld.tscn) scene="world" ;;
                    res://Editor/PrepareAudio.tscn) scene="audio" ;;
                    res://Editor/PrepareCutscenes.tscn) scene="cutscenes" ;;
                    res://Editor/PrepareFireEffects.tscn) scene="fire" ;;
                    res://Editor/PrepareItemBitmaps.tscn) scene="ball" ;;
                    res://Editor/PrepareCampaignData.tscn) scene="campaign" ;;
                    res://Editor/PackExternalAssets.tscn) scene="pack" ;;
                    --*-output|--out-dir) out="$2"; shift 2; continue ;;
                esac
                shift
            done
            case "$scene" in
                dialogue) mkdir -p "$out/Dialogue"; echo "[gd_resource]" > "$out/Dialogue/Font.tres"; echo "PAL_PREPARE_DIALOGUE_NATIVE" ;;
                world) mkdir -p "$out"; echo "[gd_resource]" > "$out/WorldManifest.tres"; echo "PAL_PREPARE_WORLD_NATIVE" ;;
                audio) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalAudioManifest.tres"; echo "PAL_PREPARE_AUDIO:bgm=1;sfx=1;" ;;
                cutscenes) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalCutsceneManifest.tres"; echo "PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;" ;;
                fire) mkdir -p "$out/Sprites"; echo ok > "$out/Sprites/9.res"; echo ok > "$out/Sprites/10.res"; echo "PAL_PREPARE_FIRE_EFFECTS:1" ;;
                ball) mkdir -p "$out/Sprites"; echo ok > "$out/Sprites/1.res"; echo "PAL_PREPARE_ITEM_BITMAPS:1" ;;
                campaign) mkdir -p "$out"; echo "[gd_resource]" > "$out/PalCampaignData.tres"; echo "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.tres" ;;
                pack) mkdir -p "$out"; echo "GDPC" > "$out/pal-assets.pck"; echo "GDPC" > "$out/pal-audio.pck"; echo "PAL_PACK_EXTERNAL_ASSETS:ok" ;;
            esac
            exit 0
            """;
        fixture.WriteFakeExecutable("fake-godot", fakeGodotWin, fakeGodotUnix);
        var fakeGodotPath = Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? "fake-godot.cmd" : "fake-godot");
        return (gameDir, rawDir, cacheDir, fakeGodotPath);
    }

    private static void WriteSyntheticGdpc(string pckPath, string entryUri, string entryText)
    {
        var pathBytes = Encoding.UTF8.GetBytes(entryUri + "\0");
        var payloadBytes = Utf8NoBom.GetBytes(entryText);
        var md5 = MD5.HashData(payloadBytes);

        // GDPC v2 layout:
        // [0..4]   magic "GDPC"
        // [4..8]   format version = 2
        // [8..20]  major, minor, patch (0,0,0)
        // [20..24] pack flags = 0
        // [24..32] file_base
        // [32..96] reserved[16] (64 bytes)
        // [96..100] file_count = 1
        // directory entry: pathLen (4) + pathBytes + offset (8) + size (8) + md5 (16) + flags (4)
        var dirEntrySize = 4 + pathBytes.Length + 8 + 8 + 16 + 4;
        var fileBase = (ulong)(96 + 4 + dirEntrySize);

        using var ms = new MemoryStream();
        using var bw = new BinaryWriter(ms, Utf8NoBom, leaveOpen: true);
        bw.Write(Encoding.ASCII.GetBytes("GDPC"));
        bw.Write(2u);
        bw.Write(4u);
        bw.Write(7u);
        bw.Write(2u);
        bw.Write(0u);
        bw.Write(fileBase);
        bw.Write(new byte[64]);
        bw.Write(1u);
        bw.Write((uint)pathBytes.Length);
        bw.Write(pathBytes);
        bw.Write(0UL); // offset relative to fileBase
        bw.Write((ulong)payloadBytes.Length);
        bw.Write(md5);
        bw.Write(0u); // flags
        bw.Write(payloadBytes);
        bw.Flush();

        File.WriteAllBytes(pckPath, ms.ToArray());
    }
}
