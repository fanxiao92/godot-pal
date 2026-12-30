using System.Buffers.Binary;
using System.CommandLine;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Pal.Build.Assets;
using Pal.Build.Cli;
using Pal.Build.Core;
using Pal.Build.Tests.Fixtures;
using Pal.Extract.Tests;
using Xunit;

namespace Pal.Build.Tests;

[Collection("PalEnvSerial")]
public sealed class AssetsPipelineAndStatusTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Theory]
    [InlineData("--source-dir", false)]
    [InlineData("--input-dir", true)]
    public async Task DirectPackRejectsLinkedSourceBeforeOutput(string option, bool ancestor)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string target = Path.Combine(fixture.RootDir, "private-target");
        Directory.CreateDirectory(Path.Combine(target, "child"));
        string link = Path.Combine(fixture.RootDir, "private-link");
        await fixture.CreateDirectoryLinkAsync(link, target);
        string source = ancestor ? Path.Combine(link, "child") : link;
        // A file sentinel stops the old CLI before it can create output or launch Godot.
        string output = Path.Combine(fixture.RepoDir, "sentinel");
        File.WriteAllText(output, "original");
        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "pack", option, source, "--out-dir", output, "--only", "audio", "--repo-root", fixture.RepoDir],
            fixture.RepoDir, fixture.CreateIsolatedEnv());
        Assert.Equal(1, result.ExitCode);
        Assert.Equal("original", File.ReadAllText(output));
        Assert.False(result.StdErr.Contains("Output path is an existing file", StringComparison.Ordinal),
            "Direct pack reached output validation through linked source");
        Assert.Contains("Source directory links are not supported", result.StdErr);
        Assert.DoesNotContain("private-link", result.StdErr + result.StdOut);
        Assert.DoesNotContain("private-target", result.StdErr + result.StdOut);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparedProjectionRejectsReplacedDirectories(bool indexed)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string root = Path.Combine(fixture.RootDir, "prepared");
        string maps = Path.Combine(root, "World", "Maps");
        Directory.CreateDirectory(maps);
        File.WriteAllBytes(Path.Combine(maps, "Map-1.res"), Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
        var available = Pal.Extract.CampaignClosureAuditor.CreatePreparedAvailability(root);
        if (indexed) Assert.False(available.HasMap(2));
        string replaced = indexed ? maps : root;
        string target = Path.Combine(fixture.RootDir, "private-target");
        Directory.Move(replaced, target);
        await fixture.CreateDirectoryLinkAsync(replaced, target);
        var error = Record.Exception(() => available.HasMap(1));
        Assert.True(error is InvalidDataException, "Prepared projection read through a replacement link");
        Assert.DoesNotContain(fixture.RootDir, error.ToString());
        Assert.Null(error.InnerException);
    }

    [Fact]
    public async Task AssetsStatus_ValidatesGdpcManifests_OutputsRedactedTextAndPureJson()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var packDir = Path.Combine(fixture.RootDir, "packs-secret-dir");
        Directory.CreateDirectory(packDir);

        SyntheticAssetPack.Write(packDir, "assets", "raw:sha256-0123456789abcdef");
        SyntheticAssetPack.Write(packDir, "audio", "raw:sha256-0123456789abcdef");

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_CACHE_DIR"] = Path.Combine(fixture.RootDir, "cache"),
        });

        var textResult = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "status", "--assets-pck-dir", packDir, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            env);

        Assert.Equal(0, textResult.ExitCode);
        Assert.Contains("status=READY", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("source=cli", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("signature=raw:sha256-0123456789abcdef", textResult.StdOut, StringComparison.Ordinal);
        Assert.Contains("packs=pal-assets.pck,pal-audio.pck", textResult.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("packs-secret-dir", textResult.StdOut, StringComparison.OrdinalIgnoreCase);

        var jsonResult = await PalCliProcessRunner.RunInProcessAsync(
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
    [InlineData("assets", false)]
    [InlineData("audio", false)]
    [InlineData("assets", true)]
    [InlineData("audio", true)]
    public Task BasePackRejectsRemapAfterManifest(string kind, bool resolver) =>
        AssertRejectedBaseEntryAsync(kind, resolver, $"res://Assets/Packs/pal-{kind}.manifest.res.ReMaP");

    [Theory]
    [InlineData("assets", false)]
    [InlineData("audio", true)]
    public Task BasePackRejectsForeignDomainAfterManifest(string kind, bool resolver) =>
        AssertRejectedBaseEntryAsync(kind, resolver, kind == "audio" ? "res://Assets/World/WorldManifest.res" : "res://Assets/Audio/Bgm/song.res");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BasePackDiagnosticsOmitRootedEntries(bool resolver)
    {
        string message = await RejectedBaseEntryMessageAsync("assets", resolver, "/Assets/Audio/sentinel.res");
        bool omitted = message.Contains("pal-assets.pck: resource '<omitted>' belongs to the other base pack.", StringComparison.Ordinal);
        Assert.True(omitted && !message.Contains("sentinel", StringComparison.Ordinal), "Rooted entry exposed in pack diagnostics");
    }

    private static async Task AssertRejectedBaseEntryAsync(string kind, bool resolver, string entry) =>
        Assert.Contains(entry, await RejectedBaseEntryMessageAsync(kind, resolver, entry));

    private static async Task<string> RejectedBaseEntryMessageAsync(string kind, bool resolver, string entry)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = Path.Combine(fixture.RepoDir, "private-packs");
        Directory.CreateDirectory(dir);
        foreach (string name in new[] { "assets", "audio" })
            SyntheticAssetPack.Write(dir, name, "sig", entries =>
            {
                if (name == kind) entries.Add(new(entry, []));
            });

        string message;
        if (resolver)
        {
            var error = Record.Exception(() => ResolvePacks(fixture, dir));
            Assert.True(error is InvalidOperationException, "Resolver missed a base pack violation");
            message = error!.Message;
        }
        else
        {
            var status = await PalCliProcessRunner.RunInProcessAsync(["assets", "status", "--assets-pck-dir", dir, "--repo-root", fixture.RepoDir],
                fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_CACHE_DIR"] = fixture.RootDir }));
            Assert.True(status.ExitCode == 1, $"Unexpected status exit={status.ExitCode}");
            message = status.StdErr;
        }
        Assert.Contains($"pal-{kind}.pck", message);
        Assert.DoesNotContain("private-packs", message);
        Assert.Equal(2, message.Split("make assets-pack").Length);
        return message;
    }

    [Theory]
    [InlineData("assets", false)]
    [InlineData("audio", true)]
    public Task UnusedTextAfterManifestInvalidatesTheEntireBasePack(string kind, bool resolver) =>
        AssertRejectedBaseEntryAsync(kind, resolver, "res://Assets/unused/nested/entry.TrEs");

    [Theory]
    [InlineData("legacy")]
    [InlineData("mixed")]
    [InlineData("text")]
    [InlineData("rsrc")]
    [InlineData("fake-rscc")]
    [InlineData("wrong-script")]
    [InlineData("wrong-root")]
    [InlineData("empty")]
    [InlineData("signature")]
    [InlineData("flags")]
    [InlineData("bounds")]
    [InlineData("duplicate")]
    [InlineData("rooted-duplicate")]
    [InlineData("patch-legacy")]
    [InlineData("patch-mixed")]
    [InlineData("patch-case")]
    [InlineData("patch-kind")]
    public void StatusAndConfigRejectInvalidPackManifests(string defect)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = fixture.RepoDir;
        string bad = defect.StartsWith("patch-", StringComparison.Ordinal) ? "patch-01" : "audio";
        SyntheticAssetPack.Write(dir, "assets", "sig");
        if (bad != "audio") SyntheticAssetPack.Write(dir, "audio", "sig");
        SyntheticAssetPack.Write(dir, bad, "sig", entries =>
        {
            var original = entries[0];
            var legacy = new SyntheticAssetPack.Entry(original.Path[..^3] + "TrEs", "[gd_resource]"u8.ToArray());
            entries[0] = defect switch
            {
                "legacy" or "patch-legacy" => legacy,
                "text" => original with { Data = "[gd_resource]"u8.ToArray() },
                "rsrc" => original with { Data = GodotBinaryFixture.PackManifest("audio", "sig", compressed: false) },
                "fake-rscc" => original with { Data = "RSCCinvalidRSCC"u8.ToArray() },
                "wrong-script" => original with { Data = GodotBinaryFixture.Dialogue() },
                "wrong-root" => original with { Data = GodotBinaryFixture.PackManifest("audio", "sig", root: "res://wrong") },
                "empty" => original with { Data = GodotBinaryFixture.PackManifest("audio", " ") },
                "signature" => original with { Data = GodotBinaryFixture.PackManifest("audio", "secret-signature") },
                "flags" => original with { Flags = 2 },
                "bounds" => original with { Offset = ulong.MaxValue },
                "patch-case" => original with { Path = original.Path.ToLowerInvariant() },
                "patch-kind" => original with { Data = GodotBinaryFixture.PackManifest("audio", "sig") },
                _ => original,
            };
            if (defect is "mixed" or "patch-mixed") entries.Add(legacy);
            if (defect == "duplicate") entries.Add(original);
            if (defect == "rooted-duplicate") entries.Add(original with { Path = "/" + original.Path[6..] });
        });
        var status = Assert.Throws<InvalidOperationException>(() => ExternalAssetPackInspector.ValidatePackDirectory(dir, "test", true));
        var config = Assert.Throws<InvalidOperationException>(() => ResolvePacks(fixture, dir));
        Assert.Equal(status.Message, config.Message);
        Assert.Contains($"pal-{bad}.pck", status.Message);
        Assert.Equal(2, status.Message.Split("make assets-pack").Length);
        Assert.DoesNotContain("secret-signature", status.Message);
        Assert.DoesNotContain(dir, status.Message);
    }

    [Fact]
    public void PatchRemapDoesNotInvalidateStatusOrConfig()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = fixture.RepoDir;
        foreach (string name in new[] { "assets", "audio" }) SyntheticAssetPack.Write(dir, name, "sig");
        SyntheticAssetPack.Write(dir, "patch-01", "independent", entries =>
        {
            entries.Add(new("res://Assets/World/WorldManifest.res.remap", []));
            entries.Add(new("res://Assets/World/patch.tres", []));
        });
        SyntheticAssetPack.Write(dir, "patch-02", "unused", entries => entries.RemoveAt(0));
        Assert.Contains("pal-patch-01.pck", ExternalAssetPackInspector.ValidatePackDirectory(dir, "test", true).Packs);
        Assert.Contains("pal-patch-01.pck", ResolvePacks(fixture, dir).Packs);
    }

    [Theory]
    [InlineData("assets", false)]
    [InlineData("audio", false)]
    [InlineData("assets", true)]
    [InlineData("audio", true)]
    public async Task SameSignatureCannotHideLegacyPack(string legacy, bool resolver)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = Path.Combine(fixture.RepoDir, "private-packs");
        const string signature = "raw:sha256-0123456789abcdef";
        SyntheticAssetPack.Write(dir, legacy == "assets" ? "audio" : "assets", signature);
        SyntheticAssetPack.Write(dir, legacy, signature, entries =>
        {
            for (int i = 1; i < entries.Count; i++)
                entries[i] = new(entries[i].Path.Replace(".res", ".tres"), "[gd_resource type=\"Resource\" format=3]"u8.ToArray());
        });

        string marker = legacy == "assets" ? "CampaignData/PalCampaignData.tres" : "Audio/PalAudioManifest.tres";
        string expected = $"pal-{legacy}.pck: forbidden text resource 'res://Assets/{marker}'. Re-run `make assets-pack`.";
        if (resolver)
        {
            var error = Record.Exception(() => ResolvePacks(fixture, dir));
            Assert.True(error is not null, "Config accepted a same-signature legacy pack");
            Assert.Equal(expected, Assert.IsType<InvalidOperationException>(error).Message);
            Assert.Null(error.InnerException);
        }
        else
        {
            var status = await PalCliProcessRunner.RunInProcessAsync(["assets", "status", "--assets-pck-dir", dir, "--repo-root", fixture.RepoDir],
                fixture.RepoDir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_CACHE_DIR"] = fixture.RootDir }));
            Assert.False(status.ExitCode == 0 && status.StdOut.Contains("status=READY", StringComparison.Ordinal), "Status reported READY for a same-signature legacy pack");
            Assert.Equal(1, status.ExitCode);
            Assert.Contains(expected, status.StdErr);
            Assert.Equal(2, status.StdErr.Split("make assets-pack").Length);
            Assert.DoesNotContain("READY", status.StdOut);
            Assert.DoesNotContain("private-packs", status.StdErr + status.StdOut);
        }
    }

    [Theory]
    [InlineData("world")]
    [InlineData("campaign")]
    [InlineData("cutscenes")]
    [InlineData("audio")]
    [InlineData("case")]
    [InlineData("rooted")]
    [InlineData("backslash")]
    [InlineData("text")]
    [InlineData("trailer")]
    [InlineData("oversize")]
    [InlineData("duplicate")]
    [InlineData("deleted")]
    [InlineData("encrypted")]
    [InlineData("offset")]
    [InlineData("truncated")]
    public void CoreMarkerMustBeValidInItsOwnBasePack(string damage)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = fixture.RepoDir;
        string kind = damage == "audio" ? "audio" : "assets";
        string marker = damage switch
        {
            "campaign" => "CampaignData/PalCampaignData.res",
            "cutscenes" => "Cutscenes/PalCutsceneManifest.res",
            "audio" => "Audio/PalAudioManifest.res",
            _ => "World/WorldManifest.res",
        };
        SyntheticAssetPack.Write(dir, kind == "audio" ? "assets" : "audio", "sig");
        SyntheticAssetPack.Write(dir, kind, "sig", entries =>
        {
            int i = entries.FindIndex(e => e.Path == "Assets/" + marker);
            var entry = entries[i];
            switch (damage)
            {
                case "case": entries[i] = entry with { Path = entry.Path.ToLowerInvariant() }; break;
                case "rooted": entries[i] = entry with { Path = "/" + entry.Path }; break;
                case "backslash": entries[i] = entry with { Path = entry.Path.Replace('/', '\\') }; break;
                case "text": entries[i] = entry with { Data = "[gd_resource type=\"Resource\" format=3]"u8.ToArray() }; break;
                case "trailer": entry.Data[^1] = 0; break;
                case "oversize": BinaryPrimitives.WriteUInt32LittleEndian(entry.Data.AsSpan(12), 128 * 1024 * 1024 + 1); break;
                case "duplicate": entries.Add(entry with { Path = "res://" + entry.Path }); break;
                case "deleted": entries[i] = entry with { Flags = 2 }; break;
                case "encrypted": entries[i] = entry with { Flags = 1 }; break;
                case "offset": entries[i] = entry with { Offset = ulong.MaxValue }; break;
                case "truncated": entries[i] = entry with { Size = ulong.MaxValue }; break;
                default: entries.RemoveAt(i); break;
            }
        });
        SyntheticAssetPack.Write(dir, "patch-01", "sig", entries =>
            entries.Add(new("res://Assets/" + marker, Pal.Extract.Tests.GodotBinaryFixture.CompressedResource())));

        var error = Record.Exception(() => ResolvePacks(fixture, dir));
        Assert.True(error is not null, "Config accepted a missing or invalid base marker");
        Assert.Equal(MarkerError(kind, marker), Assert.IsType<InvalidOperationException>(error).Message);
        Assert.Null(error.InnerException);
    }

    private static string MarkerError(string kind, string marker) =>
        $"pal-{kind}.pck: missing or invalid RSCC core marker 'res://Assets/{marker}'. Rebuild both base packs with `make assets-pack`.";

    [Theory]
    [InlineData("short")]
    [InlineData("rooted")]
    [InlineData("backslash")]
    [InlineData("case")]
    public async Task BaseManifestRequiresCanonicalPathInStatusAndConfig(string spelling)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        string dir = fixture.RepoDir;
        SyntheticAssetPack.Write(dir, "audio", "sig");
        SyntheticAssetPack.Write(dir, "assets", "sig", entries =>
        {
            string path = entries[0].Path[6..];
            entries[0] = entries[0] with { Path = spelling switch
            {
                "rooted" => "/" + path,
                "backslash" => path.Replace('/', '\\'),
                "case" => path.ToLowerInvariant(),
                _ => path,
            } };
        });
        var status = await PalCliProcessRunner.RunInProcessAsync(["assets", "status", "--assets-pck-dir", dir, "--repo-root", dir],
            dir, fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?> { ["PAL_CACHE_DIR"] = fixture.RootDir }));
        var error = Record.Exception(() => ResolvePacks(fixture, dir));
        if (spelling == "short")
        {
            Assert.Equal(0, status.ExitCode);
            Assert.Null(error);
            return;
        }
        Assert.False(status.ExitCode == 0 && error is null, "Status and config accepted a noncanonical manifest");
        Assert.Equal(1, status.ExitCode);
        const string missing = "missing native manifest 'res://Assets/Packs/pal-assets.manifest.res'";
        Assert.Contains(missing, status.StdErr);
        Assert.Contains(missing, Assert.IsType<InvalidOperationException>(error).Message);
    }

    [Fact]
    public void MissingTopLevelManifestKeepsItsOwnDiagnostic()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        SyntheticAssetPack.Write(fixture.RepoDir, "assets", "sig", entries => entries.Clear());
        SyntheticAssetPack.Write(fixture.RepoDir, "audio", "sig");
        var error = Assert.Throws<InvalidOperationException>(() => ResolvePacks(fixture, fixture.RepoDir));
        Assert.Contains("missing native manifest 'res://Assets/Packs/pal-assets.manifest.res'", error.Message);
        Assert.Contains("will not fall back", error.Message);
    }

    private static Pal.Build.Testing.ExternalAssetPackConfig ResolvePacks(FakeRepoFixture fixture, string dir)
    {
        string? previous = Environment.GetEnvironmentVariable("PAL_CACHE_DIR");
        try
        {
            Environment.SetEnvironmentVariable("PAL_CACHE_DIR", fixture.RootDir);
            return Pal.Build.Testing.ExternalAssetPackConfigResolver.Resolve(fixture.RepoDir, dir);
        }
        finally { Environment.SetEnvironmentVariable("PAL_CACHE_DIR", previous); }
    }

    [Theory]
    [InlineData("missing-dir")]
    [InlineData("bad-magic")]
    [InlineData("wrong-kind")]
    public async Task AssetsStatus_InvalidPacks_FailClosed(string kind)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var packDir = Path.Combine(fixture.RootDir, "bad-packs");
        if (kind != "missing-dir")
        {
            Directory.CreateDirectory(packDir);
            if (kind == "bad-magic")
            {
                File.WriteAllBytes(Path.Combine(packDir, "pal-assets.pck"), Encoding.ASCII.GetBytes("NOPE" + new string('\0', 120)));
                SyntheticAssetPack.Write(packDir, "audio", "sig-1");
            }
            else if (kind == "wrong-kind")
            {
                SyntheticAssetPack.Write(packDir, "assets", "sig-1", kind: "audio");
                SyntheticAssetPack.Write(packDir, "audio", "sig-1");
            }
        }

        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "status", "--assets-pck-dir", packDir, "--repo-root", fixture.RepoDir],
            fixture.RepoDir,
            fixture.CreateIsolatedEnv());

        Assert.Equal(1, result.ExitCode);
    }

    [Fact]
    public async Task AssetsInspect_RedactsPrivatePaths_AndOutputsPureJsonWhenRequested()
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

        var jsonResult = await PalCliProcessRunner.RunInProcessAsync(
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
    public async Task AssetsAudit_InvokesClosureAudit_AndOutputsPureJsonWhenRequested()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var rawDir = Path.Combine(fixture.RootDir, "raw-audit");
        var packDir = Path.Combine(fixture.RootDir, "packs-audit");
        Directory.CreateDirectory(rawDir);
        Directory.CreateDirectory(packDir);
        SyntheticAssetPack.Write(packDir, "assets", "raw:sha256-abcdef0123456789");
        SyntheticAssetPack.Write(packDir, "audio", "raw:sha256-abcdef0123456789");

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

        var jsonResult = await PalCliProcessRunner.RunInProcessAsync(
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
    public async Task AssetsPrepare_Full12DomainPipeline_StagesIncrementally_HitsCacheOnSecondRun_AndAuditsClosure()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(Path.Combine(gameDir, "Assets"));
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");
        WriteFakeExtractProject(fixture);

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

        WriteFakeStagingDotnet(fixture);

        var fakeGodotPath = WriteFakeStagingGodot(fixture);

        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
        });

        // First run: stages all 12 domains + runs Layer A closure audit.
        var cold = fixture.CreateArtifactDir("cold");
        var first = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "prepare", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir, "--out", cold],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(120));

        Assert.True(first.ExitCode == 0, first.StdOut + "\n" + first.StdErr);
        AssertPassedSummary(cold);
        string firstOutput = AssertAuditOutput(fixture);
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")), "Transient src/Pal.Game/Assets must be cleaned up.");

        var stagingManifestPath = Directory.EnumerateFiles(Path.Combine(cacheDir, "staging"), "cache-manifest.json", SearchOption.AllDirectories).Single();
        using (var manifestDoc = JsonDocument.Parse(File.ReadAllText(stagingManifestPath, Encoding.UTF8)))
        {
            Assert.Equal("res://Assets", manifestDoc.RootElement.GetProperty("assetRootUri").GetString());
        }

        // Second run: cache hit (zero new Godot invocations, still runs Layer A audit).
        File.Delete(fixture.CallsLogPath);
        var warm = fixture.CreateArtifactDir("warm");
        var second = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "prepare", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir, "--out", warm],
            fixture.RepoDir,
            env,
            timeout: TimeSpan.FromSeconds(30));

        Assert.True(second.ExitCode == 0, second.StdOut + "\n" + second.StdErr);
        var secondCalls = fixture.ReadCalls();
        Assert.DoesNotContain(secondCalls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        AssertPassedSummary(warm);
        Assert.NotEqual(firstOutput, AssertAuditOutput(fixture));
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
            "params=extract-dialogue-all-portraits-mobile-ui-v2;resource=rscc-v1",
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
    public async Task AssetsStage_Full12DomainPipeline_StagesIncrementally_WritesAuditMarker_HitsCache_AndRebuildsDirtySubdomain()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // 1. Cold run: stages all 12 domains, cleans transient src/Pal.Game/Assets, runs closure audit, writes audit marker.
        var first = await PalCliProcessRunner.RunInProcessAsync(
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
        var second = await PalCliProcessRunner.RunInProcessAsync(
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

        var third = await PalCliProcessRunner.RunInProcessAsync(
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AssetsStage_StaleStampOrBrokenMarker_RebuildsOnlyWorld_ThenHitsCacheAndStillAudits(bool brokenMarker)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (_, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        async Task<(string Output, IReadOnlyList<string> Calls)> StageAsync(int timeoutSeconds)
        {
            File.Delete(fixture.CallsLogPath);
            var result = await PalCliProcessRunner.RunInProcessAsync(
                ["assets", "stage", "--godot-path", fakeGodotPath, "--repo-root", fixture.RepoDir],
                fixture.RepoDir, env, timeout: TimeSpan.FromSeconds(timeoutSeconds));
            Assert.True(result.ExitCode == 0, result.StdOut + "\n" + result.StdErr);
            Assert.Contains("closureAudit=PASSED", result.StdOut, StringComparison.Ordinal);
            var calls = fixture.ReadCalls();
            Assert.Contains(calls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));
            return (result.StdOut, calls);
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
        var compressedHash = WorldHash(legacyParameters + ";map=u32;resource=rscc-v1");
        Assert.NotEqual(legacyHash, compressedHash);
        Assert.Contains("staging=staged(12 rebuilt)", (await StageAsync(120)).Output);
        var stagingDir = Directory.EnumerateDirectories(Path.Combine(cacheDir, "staging")).Single();
        var stampPath = Path.Combine(stagingDir, ".stamps", "world.json");
        var stamp = JsonNode.Parse(File.ReadAllText(stampPath, Encoding.UTF8))!.AsObject();
        Assert.Equal(compressedHash, stamp["hash"]!.GetValue<string>());
        string marker = Path.Combine(stagingDir, "World", "WorldManifest.res");
        byte[] original = File.ReadAllBytes(marker);
        if (brokenMarker)
        {
            byte[] damaged = original.ToArray();
            damaged[^1] ^= 1;
            File.WriteAllBytes(marker, damaged);
        }
        else
        {
            stamp["hash"] = compactHash;
            File.WriteAllText(stampPath, stamp.ToJsonString(), Utf8NoBom);
        }

        var rebuilt = await StageAsync(60);
        Assert.False(rebuilt.Output.Contains("staging=staging-hit", StringComparison.Ordinal), "Stage reused a damaged World cache");
        Assert.Contains("staging=staged(1 rebuilt)", rebuilt.Output);
        Assert.Equal(original, File.ReadAllBytes(marker));
        var godotCall = Assert.Single(rebuilt.Calls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.Contains("res://Editor/PrepareWorld.tscn", godotCall, StringComparison.Ordinal);
        using var repaired = JsonDocument.Parse(File.ReadAllText(stampPath, Encoding.UTF8));
        Assert.Equal(compressedHash, repaired.RootElement.GetProperty("hash").GetString());

        var warm = await StageAsync(30);
        Assert.Contains("staging=staging-hit", warm.Output);
        Assert.DoesNotContain(warm.Calls, line => line.StartsWith("godot ", StringComparison.Ordinal));
    }

    [Fact]
    public void PreparedRemapScanChecksFileLinkNameSkipsDirectoryLinksAndPropagatesUnexpectedErrors()
    {
        const string file = "child/unused.ReMaP";
        Assert.Equal(file, Pal.Core.ExternalAssetPackPolicy.FindPreparedRemap("root", directory => directory switch
        {
            "root" => [("child", "child", FileAttributes.Directory), ("link", "link", FileAttributes.Directory | FileAttributes.ReparsePoint)],
            "child" => [(file, "unused.ReMaP", FileAttributes.ReparsePoint)],
            _ => throw new InvalidOperationException("Traversed directory link"),
        }));
        var unexpected = new InvalidOperationException();
        Assert.Same(unexpected, Assert.Throws<InvalidOperationException>(() =>
            Pal.Core.ExternalAssetPackPolicy.FindPreparedRemap("root", _ => throw unexpected)));
    }

    [Fact]
    public async Task PreparedRemapScanFailureIsSafeInStderrAndSummary()
    {
        using var fixture = new FakeRepoFixture();
        var options = new PalGlobalOptions();
        var command = new RootCommand();
        options.RegisterOn(command);
        string output = fixture.CreateArtifactDir();
        var parsed = command.Parse(new[] { "--repo-root", fixture.RepoDir, "--out", output });
        Assert.Empty(parsed.Errors);
        using var stderr = new StringWriter();
        var io = new PalCliIo(TextReader.Null, TextWriter.Null, stderr, PalCliIo.Null.LoggerFactory, PalCliIo.Null.PathRedactor);
        string pack = Path.Combine(output, "pal-assets.pck");
        const string secret = "C:/private-sentinel";
        int exit = await new PalCommandExecutor(options, io).ExecuteAsync(parsed, "assets pack", (_, _) =>
        {
            Pal.Core.ExternalAssetPackPolicy.FindPreparedRemap(secret, path => throw new UnauthorizedAccessException(path));
            File.WriteAllText(pack, "unexpected");
            return Task.CompletedTask;
        });

        Assert.Equal(1, exit);
        Assert.False(File.Exists(pack));
        string summary = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        using var doc = JsonDocument.Parse(summary);
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        string? message = doc.RootElement.GetProperty("errorMsg").GetString();
        Assert.Equal($"pal (assets pack) failed: {message}", stderr.ToString().Trim());
        Assert.False((stderr.ToString() + summary).Contains(secret, StringComparison.Ordinal), "Prepared scan exposed the host path in CLI diagnostics");
        Assert.Equal("Cannot inspect prepared assets for resource remaps.", message);
    }

    [Fact]
    public async Task AssetsPack_DirtyDialogueRejectsRemapInCachedAudioBeforeManifestAndAudit()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (gameDir, rawDir, cacheDir, godot) = SetupFakeStagingToolchain(fixture);
        string temp = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "temp")).FullName;
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
            ["TMP"] = temp, ["TEMP"] = temp, ["TMPDIR"] = temp,
        });
        var initial = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "stage", "--godot-path", godot, "--repo-root", fixture.RepoDir],
            fixture.RepoDir, env, timeout: TimeSpan.FromSeconds(120));
        Assert.Equal(0, initial.ExitCode);
        var staging = Directory.EnumerateDirectories(Path.Combine(cacheDir, "staging")).Single();
        string ready = Path.Combine(staging, ".stamps", "closure-audit.json");
        Assert.True(File.Exists(ready));
        string manifest = Path.Combine(staging, "cache-manifest.json");
        // Keep an identifiable old manifest: existence alone cannot prove publication.
        File.AppendAllText(manifest, "  \n");
        string previous = File.ReadAllText(manifest);
        const string relative = "Audio/unused/deep/x.ReMaP";
        FakeRepoFixture.WriteFile(Path.Combine(staging, relative), "unexpected");
        string dialogue = Path.Combine(staging, ".stamps", "dialogue.json");
        File.WriteAllText(dialogue, """{"name":"dialogue","hash":"stale"}""");
        File.Delete(fixture.CallsLogPath);
        string output = fixture.CreateArtifactDir();
        string packs = Path.Combine(fixture.RootDir, "packs");
        var result = await PalCliProcessRunner.RunInProcessAsync(
            ["assets", "pack", "--out-dir", packs, "--godot-path", godot, "--out", output, "--repo-root", fixture.RepoDir],
            fixture.RepoDir, env, timeout: TimeSpan.FromSeconds(60));

        var calls = fixture.ReadCalls();
        Assert.Single(calls, line => line.Contains("PrepareDialogue.tscn", StringComparison.Ordinal));
        Assert.DoesNotContain("stale", File.ReadAllText(dialogue));
        Assert.False(calls.Any(line => line.Contains("audit-campaign-closure", StringComparison.Ordinal)),
            "Dirty staging reached closure audit with a forbidden remap");
        Assert.Equal(1, result.ExitCode);
        Assert.Single(calls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.DoesNotContain(calls, line => line.Contains("PackExternalAssets.tscn", StringComparison.Ordinal));
        Assert.False(Directory.Exists(packs));
        Assert.Equal(previous, File.ReadAllText(manifest));
        Assert.Empty(Directory.EnumerateFiles(staging, "cache-manifest.json.tmp.*"));
        Assert.False(File.Exists(ready));
        Assert.False(Directory.Exists(Path.Combine(gameDir, "Assets")));
        Assert.Empty(Directory.EnumerateDirectories(temp, "pal-staging-work-*"));
        string summary = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        using var doc = JsonDocument.Parse(summary);
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        string expected = Pal.Core.ExternalAssetPackPolicy.RemapViolation(relative);
        Assert.Equal(expected, doc.RootElement.GetProperty("errorMsg").GetString());
        Assert.Contains(expected, result.StdErr);
        Assert.DoesNotContain("cache-stage-secret", result.StdErr + summary);
        Assert.DoesNotContain("raw-stage-secret", result.StdErr + summary);
    }

    [Theory]
    [InlineData("world-case")]
    [InlineData("fire-case")]
    [InlineData("world-directory")]
    [InlineData("fire-file")]
    [InlineData("bad-frame")]
    [InlineData("clean-audit")]
    public async Task AssetsStage_RepairsMarker(string defect)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (_, raw, cache, godot) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = raw,
            ["PAL_CACHE_DIR"] = cache,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        async Task<string> StageAsync(string step, int seconds, bool failAudit = false)
        {
            File.Delete(fixture.CallsLogPath);
            env["PAL_TEST_FAIL_AUDIT"] = failAudit ? "1" : null;
            var output = fixture.CreateArtifactDir(step);
            var result = await PalCliProcessRunner.RunInProcessAsync(
                ["assets", "stage", "--godot-path", godot, "--repo-root", fixture.RepoDir, "--out", output],
                fixture.RepoDir, env, timeout: TimeSpan.FromSeconds(seconds));
            Assert.True(result.ExitCode == (failAudit ? 1 : 0), $"{step}: {result.StdErr}");
            using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
            Assert.Equal(failAudit ? "error" : "passed", summary.RootElement.GetProperty("status").GetString());
            AssertAuditOutput(fixture);
            if (failAudit)
            {
                Assert.Contains("Raw-asset closure audit failed (exit 1).", result.StdErr);
                Assert.Contains("Layer A closure audit failed: missing resource.", result.StdErr);
                Assert.DoesNotContain("cache-stage-secret", result.StdErr);
            }
            return failAudit ? result.StdErr : result.StdOut;
        }

        Assert.Contains("staging=staged(12 rebuilt)", await StageAsync("cold", 120));
        string staging = Directory.EnumerateDirectories(Path.Combine(cache, "staging")).Single();
        string world = Path.Combine(staging, "World", "WorldManifest.res");
        string sprites = Path.Combine(staging, "FireEffects", "Sprites");
        byte[] original = File.ReadAllBytes(world);
        switch (defect)
        {
            case "world-case":
                File.Move(world, world + ".tmp");
                File.Move(world + ".tmp", Path.Combine(staging, "World", "worldmanifest.res"));
                break;
            case "fire-case":
                Directory.Move(sprites, sprites + ".tmp");
                Directory.Move(sprites + ".tmp", Path.Combine(staging, "FireEffects", "sprites"));
                break;
            case "world-directory":
                File.Delete(world);
                Directory.CreateDirectory(world);
                break;
            case "fire-file":
                Directory.Delete(sprites, recursive: true);
                File.WriteAllText(sprites, "wrong type");
                break;
            case "bad-frame":
            case "clean-audit":
                if (defect == "bad-frame")
                {
                    DamageFirstFrame(world);
                }
                // The opaque sprite payload has valid frames, but is not a typed RSRC projection.
                File.WriteAllBytes(Path.Combine(staging, "UiSprite", "Sprites", "9.res"),
                    Pal.Extract.Tests.GodotBinaryFixture.WrapRscc([1, 2, 3], compressionMode: 2, blockSize: 64));
                string stamps = Path.Combine(staging, ".stamps");
                var plan = ExternalAssetPackInspector.GetSubdomainPlan(ExternalAssetPackInspector.GetRawArchiveMap(raw));
                string error = await StageAsync("audit", 60, failAudit: true);
                Assert.DoesNotContain(fixture.ReadCalls(), line => line.StartsWith("godot ", StringComparison.Ordinal));
                Assert.False(File.Exists(Path.Combine(stamps, "closure-audit.json")));
                foreach (var sub in plan)
                    Assert.Equal(defect != "bad-frame" || sub.Name != "world", File.Exists(Path.Combine(stamps, sub.Name + ".json")));
                if (defect == "bad-frame") Assert.Contains("make assets-pack", error);
                break;
            default: throw new ArgumentException(defect);
        }

        if (defect != "clean-audit")
        {
            Assert.Contains("staging=staged(1 rebuilt)", await StageAsync("repair", 60));
            var call = Assert.Single(fixture.ReadCalls(), line => line.StartsWith("godot ", StringComparison.Ordinal));
            Assert.Contains(defect is "fire-case" or "fire-file" ? "PrepareFireEffects.tscn" : "PrepareWorld.tscn", call);
            Assert.Equal(original, File.ReadAllBytes(world));
            Assert.True(Directory.Exists(sprites));
        }
        Assert.Contains("staging=staging-hit", await StageAsync("warm", 30));
        Assert.DoesNotContain(fixture.ReadCalls(), line => line.StartsWith("godot ", StringComparison.Ordinal));
    }

    private static void DamageFirstFrame(string world)
    {
        byte[] damaged = File.ReadAllBytes(world);
        int blockCount = BinaryPrimitives.ReadInt32LittleEndian(damaged.AsSpan(12)) /
            BinaryPrimitives.ReadInt32LittleEndian(damaged.AsSpan(8)) + 1;
        int firstFrame = 16 + 4 * blockCount;
        Assert.Equal(0xFD2FB528u, BinaryPrimitives.ReadUInt32LittleEndian(damaged.AsSpan(firstFrame)));
        damaged[firstFrame] ^= 1;
        Pal.Extract.GodotBinaryResourceReader.ValidateRsccEnvelope(new MemoryStream(damaged), (ulong)damaged.Length);
        File.WriteAllBytes(world, damaged);
    }

    [Fact]
    public Task AssetsStage_AuditBuildFailurePreservesDomainStamps() => AssertAuditBuildFailureAsync("build");

    [Fact]
    public Task AssetsStage_MissingAuditBuildProductRejectsStaleDebugDll() => AssertAuditBuildFailureAsync("missing");

    private static async Task AssertAuditBuildFailureAsync(string failure)
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (_, raw, cache, godot) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = raw,
            ["PAL_CACHE_DIR"] = cache,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });
        string temp = Directory.CreateDirectory(Path.Combine(fixture.RootDir, "temp")).FullName;
        string other = Path.Combine(temp, "pal-staging-audit-other", "Pal.Extract.dll");
        FakeRepoFixture.WriteFile(other, "other build");
        env["TMP"] = env["TEMP"] = env["TMPDIR"] = temp;
        env["OutputPath"] = "bin/alternate/";
        env["OutDir"] = "bin/alternate/";
        string output = fixture.CreateArtifactDir("audit-build");
        string[] args = ["assets", "stage", "--godot-path", godot, "--repo-root", fixture.RepoDir, "--out", output];
        var cold = await PalCliProcessRunner.RunInProcessAsync(args, fixture.RepoDir, env, TimeSpan.FromSeconds(120));
        Assert.Equal(0, cold.ExitCode);
        string staging = Directory.EnumerateDirectories(Path.Combine(cache, "staging")).Single();
        string stamps = Path.Combine(staging, ".stamps");
        string closure = Path.Combine(stamps, "closure-audit.json");
        Assert.True(File.Exists(closure));
        Assert.True(File.Exists(Path.Combine(output, "closure-audit.json")));
        AssertPassedSummary(output);
        string coldOutput = AssertAuditOutput(fixture);
        Assert.Equal(temp, Path.GetDirectoryName(coldOutput));
        DamageFirstFrame(Path.Combine(staging, "World", "WorldManifest.res"));

        File.Delete(fixture.CallsLogPath);
        env["PAL_TEST_FAIL_AUDIT"] = failure;
        var result = await PalCliProcessRunner.RunInProcessAsync(args, fixture.RepoDir, env, TimeSpan.FromSeconds(60));
        var calls = fixture.ReadCalls();
        if (calls.Contains("audit-entered"))
            Assert.Fail("Staging audit started without a product from this build.");
        Assert.Equal(1, result.ExitCode);
        string summary = File.ReadAllText(Path.Combine(output, "run-summary.json"));
        using var doc = JsonDocument.Parse(summary);
        Assert.Equal("error", doc.RootElement.GetProperty("status").GetString());
        Assert.DoesNotContain(calls, line => line.StartsWith("godot ", StringComparison.Ordinal));
        Assert.False(File.Exists(closure));
        Assert.True(File.Exists(Path.Combine(stamps, "world.json")), "Audit build failure removed the World stamp.");
        foreach (var sub in ExternalAssetPackInspector.GetSubdomainPlan(ExternalAssetPackInspector.GetRawArchiveMap(raw)))
            Assert.True(File.Exists(Path.Combine(stamps, sub.Name + ".json")), sub.Name);
        if (failure == "build")
        {
            var failedBuild = Assert.Single(calls, line => line.StartsWith("audit-build-failed ", StringComparison.Ordinal));
            Assert.Equal("audit-build-failed build", failedBuild);
            Assert.Contains("Failed to build Pal.Extract for closure audit (exit 1).", result.StdErr);
        }
        else
        {
            Assert.Contains("Pal.Extract closure audit assembly is missing or unsafe.", result.StdErr);
        }
        Assert.DoesNotContain(calls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));
        Assert.NotEqual(coldOutput, AssertAuditOutput(fixture, launched: false));
        Assert.Equal("other build", File.ReadAllText(other));
        Assert.DoesNotContain("make assets-pack", result.StdErr + result.StdOut + summary);
        Assert.DoesNotContain("private-build-output", result.StdErr + result.StdOut + summary);
    }

    [Fact]
    public async Task AssetsStage_AuditFailure_FailsClosed_AndInvalidatesAuditMarker()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var envPass = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // First stage succeeds and creates closure-audit.json.
        var initial = await PalCliProcessRunner.RunInProcessAsync(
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
        var failed = await PalCliProcessRunner.RunInProcessAsync(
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
    public async Task AssetsPack_CanonicalPipeline_ReusesStagedIntermediate_AndWorksOutOfTheBoxOnColdCache()
    {
        using var fixture = FakeRepoFixture.CreateWithLinks();
        var (gameDir, rawDir, cacheDir, fakeGodotPath) = SetupFakeStagingToolchain(fixture);
        var env = fixture.CreateIsolatedEnv(extra: new Dictionary<string, string?>
        {
            ["PAL_RAW_DATA_DIR"] = rawDir,
            ["PAL_CACHE_DIR"] = cacheDir,
            ["PAL_CACHE_WRITE_LOCK_PATH"] = Path.Combine(fixture.RootDir, "cache-write.lock"),
        });

        // 1. Cold cache: `assets pack` triggers stage + closure audit + pack out-of-the-box.
        var coldPackOut = Path.Combine(fixture.RootDir, "packs-cold");
        var coldPack = await PalCliProcessRunner.RunInProcessAsync(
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
        var warmPack = await PalCliProcessRunner.RunInProcessAsync(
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

    private static void WriteFakeExtractProject(FakeRepoFixture fixture)
    {
        string project = Path.Combine(fixture.RepoDir, "tools", "Pal.Extract");
        FakeRepoFixture.WriteFile(Path.Combine(project, "Pal.Extract.csproj"), "<Project />\n");
        // The default Debug output is a decoy, never a product of the current build.
        FakeRepoFixture.WriteFile(Path.Combine(project, "bin", "Debug", "net10.0", "Pal.Extract.dll"), "previous build");
    }

    private static void AssertPassedSummary(string output)
    {
        using var summary = JsonDocument.Parse(File.ReadAllText(Path.Combine(output, "run-summary.json")));
        Assert.Equal("passed", summary.RootElement.GetProperty("status").GetString());
    }

    private static string AssertAuditOutput(FakeRepoFixture fixture, bool launched = true)
    {
        var calls = fixture.ReadCalls();
        const string prefix = "audit-output ";
        string output = Assert.Single(calls, line => line.StartsWith(prefix, StringComparison.Ordinal))[prefix.Length..];
        Assert.True(Path.IsPathFullyQualified(output));
        Assert.False(Directory.Exists(output), "The staging audit left its build directory behind.");
        string project = Path.Combine(fixture.RepoDir, "tools", "Pal.Extract");
        Assert.Equal("previous build", File.ReadAllText(Path.Combine(project, "bin", "Debug", "net10.0", "Pal.Extract.dll")));
        var build = Assert.Single(calls, line => line.StartsWith("dotnet build ", StringComparison.Ordinal) &&
            line.Contains("Pal.Extract.csproj", StringComparison.Ordinal) && line.Contains("--configuration Debug", StringComparison.Ordinal));
        Assert.Contains($"-p:OutDir={output}/", build);
        if (launched)
        {
            var audit = Assert.Single(calls, line => line.Contains("audit-campaign-closure", StringComparison.Ordinal));
            Assert.StartsWith($"dotnet {Path.Combine(output, "Pal.Extract.dll")} audit-campaign-closure ", audit.Replace("\"", ""));
        }
        return output;
    }

    private static (string GameDir, string RawDir, string CacheDir, string FakeGodotPath) SetupFakeStagingToolchain(FakeRepoFixture fixture)
    {
        var gameDir = Path.Combine(fixture.RepoDir, "src", "Pal.Game");
        Directory.CreateDirectory(gameDir);
        FakeRepoFixture.WriteFile(Path.Combine(gameDir, "Pal.Game.csproj"), "<Project />\n");
        WriteFakeExtractProject(fixture);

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
        WriteFakeStagingDotnet(fixture);
        return (gameDir, rawDir, cacheDir, WriteFakeStagingGodot(fixture));
    }

    private static void WriteFakeStagingDotnet(FakeRepoFixture fixture)
    {
        var fakeDotnetWin = """
            @echo off
            setlocal enabledelayedexpansion
            >> "%PAL_TEST_CALLS_LOG%" echo dotnet %*
            set "FIRST=%~1"
            set CMD=
            set OUT=
            if "%~1"=="build" if "%~nx2"=="Pal.Extract.csproj" if "%~4"=="Debug" set CMD=build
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
            if "!CMD!"=="build" (
                if not defined OUT exit /b 7
                >> "%PAL_TEST_CALLS_LOG%" echo audit-output !OUT!
                if "!PAL_TEST_FAIL_AUDIT!"=="build" goto fail_build
                if exist "!OUT!\Pal.Extract.dll" exit /b 7
                for %%F in (Pal.Extract.runtimeconfig.json Pal.Extract.deps.json Pal.Core.dll) do > "!OUT!\%%F" echo built
                if "!PAL_TEST_FAIL_AUDIT!"=="missing" exit /b 0
                > "!OUT!\Pal.Extract.dll" echo built
            )
            if "!CMD!"=="extract" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\marker.txt" echo ok
            )
            if "!CMD!"=="campaign" if not "!OUT!"=="" (
                mkdir "!OUT!" 2>nul
                > "!OUT!\campaign-data.json" echo {}
            )
            if "!CMD!"=="audit" (
                >> "%PAL_TEST_CALLS_LOG%" echo audit-entered
                set "PRODUCT="
                set /p PRODUCT=<"!FIRST!"
                if not "!PRODUCT!"=="built" exit /b 7
                if "!PAL_TEST_FAIL_AUDIT!"=="1" goto fail_audit
                if not "!OUT!"=="" > "!OUT!" echo {"passed":true}
                echo Layer A closure audit passed.
                exit /b 0
            )
            exit /b 0
            :fail_build
            >> "%PAL_TEST_CALLS_LOG%" echo audit-build-failed !FIRST!
            echo private-build-output
            echo private-build-output 1>&2
            exit /b 1
            :fail_audit
            echo Layer A closure audit failed: missing resource. 1>&2
            exit /b 1
            """;
        var fakeDotnetUnix = """
            #!/usr/bin/env sh
            printf 'dotnet %s\n' "$*" >> "$PAL_TEST_CALLS_LOG"
            first="$1"
            cmd=""
            out=""
            if [ "$1" = build ] && [ "${2##*/}" = Pal.Extract.csproj ] && [ "$4" = Debug ]; then cmd=build; fi
            while [ $# -gt 0 ]; do
                case "$1" in
                    extract-dialogue|export-events|extract-world|export-audio|export-cutscenes|export-battle-images) cmd="extract" ;;
                    export-campaign-data) cmd="campaign" ;;
                    audit-campaign-closure) cmd="audit" ;;
                    --output) out="$2"; shift 2; continue ;;
                esac
                shift
            done
            if [ "$cmd" = build ]; then
                [ -n "$out" ] || exit 7
                echo "audit-output $out" >> "$PAL_TEST_CALLS_LOG"
                if [ "${PAL_TEST_FAIL_AUDIT:-}" = build ]; then
                    echo "audit-build-failed $first" >> "$PAL_TEST_CALLS_LOG"
                    echo private-build-output
                    echo private-build-output >&2
                    exit 1
                fi
                [ ! -e "$out/Pal.Extract.dll" ] || exit 7
                for file in Pal.Extract.runtimeconfig.json Pal.Extract.deps.json Pal.Core.dll; do echo built > "$out/$file"; done
                if [ "${PAL_TEST_FAIL_AUDIT:-}" != missing ]; then echo built > "$out/Pal.Extract.dll"; fi
            elif [ "$cmd" = "extract" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo ok > "$out/marker.txt"
            elif [ "$cmd" = "campaign" ] && [ -n "$out" ]; then
                mkdir -p "$out"
                echo '{}' > "$out/campaign-data.json"
            elif [ "$cmd" = "audit" ]; then
                echo audit-entered >> "$PAL_TEST_CALLS_LOG"
                [ "$(cat "$first")" = built ] || exit 7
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
    }

    private static string WriteFakeStagingGodot(FakeRepoFixture fixture)
    {
        File.WriteAllBytes(Path.Combine(fixture.BinDir, "marker.res"), Pal.Extract.Tests.GodotBinaryFixture.CompressedResource());
        var fakeGodotWin = """
            @echo off
            setlocal enabledelayedexpansion
            if "%~1"=="--version" (
                echo 4.7.2.stable.mono.official.ed1daf0bf
                exit /b 0
            )
            >> "%PAL_TEST_CALLS_LOG%" echo godot %*
            set "MARKER=%~dp0marker.res"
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
                copy /b /y "!MARKER!" "!OUT!\Dialogue\Font.res" >nul || exit /b 1
                echo PAL_PREPARE_DIALOGUE_NATIVE
            )
            if "!SCENE!"=="world" (
                mkdir "!OUT!" 2>nul
                copy /b /y "!MARKER!" "!OUT!\WorldManifest.res" >nul || exit /b 1
                echo PAL_PREPARE_WORLD_NATIVE
            )
            if "!SCENE!"=="audio" (
                mkdir "!OUT!" 2>nul
                copy /b /y "!MARKER!" "!OUT!\PalAudioManifest.res" >nul || exit /b 1
                echo PAL_PREPARE_AUDIO:bgm=1;sfx=1;
            )
            if "!SCENE!"=="cutscenes" (
                mkdir "!OUT!" 2>nul
                copy /b /y "!MARKER!" "!OUT!\PalCutsceneManifest.res" >nul || exit /b 1
                echo PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;
            )
            if "!SCENE!"=="fire" (
                mkdir "!OUT!\Sprites" 2>nul
                copy /b /y "!MARKER!" "!OUT!\Sprites\9.res" >nul || exit /b 1
                copy /b /y "!MARKER!" "!OUT!\Sprites\10.res" >nul || exit /b 1
                echo PAL_PREPARE_FIRE_EFFECTS:1
            )
            if "!SCENE!"=="ball" (
                mkdir "!OUT!\Sprites" 2>nul
                copy /b /y "!MARKER!" "!OUT!\Sprites\1.res" >nul || exit /b 1
                echo PAL_PREPARE_ITEM_BITMAPS:1
            )
            if "!SCENE!"=="campaign" (
                mkdir "!OUT!" 2>nul
                copy /b /y "!MARKER!" "!OUT!\PalCampaignData.res" >nul || exit /b 1
                echo PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.res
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
            marker="$(dirname "$0")/marker.res"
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
                dialogue) mkdir -p "$out/Dialogue"; cp "$marker" "$out/Dialogue/Font.res" || exit 1; echo "PAL_PREPARE_DIALOGUE_NATIVE" ;;
                world) mkdir -p "$out"; cp "$marker" "$out/WorldManifest.res" || exit 1; echo "PAL_PREPARE_WORLD_NATIVE" ;;
                audio) mkdir -p "$out"; cp "$marker" "$out/PalAudioManifest.res" || exit 1; echo "PAL_PREPARE_AUDIO:bgm=1;sfx=1;" ;;
                cutscenes) mkdir -p "$out"; cp "$marker" "$out/PalCutsceneManifest.res" || exit 1; echo "PAL_PREPARE_CUTSCENES:rng=1;fbp=1;mgo=1;" ;;
                fire) mkdir -p "$out/Sprites"; cp "$marker" "$out/Sprites/9.res" || exit 1; cp "$marker" "$out/Sprites/10.res" || exit 1; echo "PAL_PREPARE_FIRE_EFFECTS:1" ;;
                ball) mkdir -p "$out/Sprites"; cp "$marker" "$out/Sprites/1.res" || exit 1; echo "PAL_PREPARE_ITEM_BITMAPS:1" ;;
                campaign) mkdir -p "$out"; cp "$marker" "$out/PalCampaignData.res" || exit 1; echo "PAL_PREPARE_CAMPAIGN_DATA:PalCampaignData.res" ;;
                pack) mkdir -p "$out"; echo "GDPC" > "$out/pal-assets.pck"; echo "GDPC" > "$out/pal-audio.pck"; echo "PAL_PACK_EXTERNAL_ASSETS:ok" ;;
            esac
            exit 0
            """;
        fixture.WriteFakeExecutable("fake-godot", fakeGodotWin, fakeGodotUnix);
        return Path.Combine(fixture.BinDir, OperatingSystem.IsWindows() ? "fake-godot.cmd" : "fake-godot");
    }
}
