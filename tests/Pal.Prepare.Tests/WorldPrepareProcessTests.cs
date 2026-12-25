using System.Text.Json;
using Pal.Extract;
using Pal.TestFixtures;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Prepare.Tests;

[Collection("SharedGameProject")]
public sealed class WorldPrepareProcessTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), $"pal-prepare-world-test-{Guid.NewGuid():N}");
    private readonly string output;
    private readonly string outputSecond;
    private readonly string repo;
    private string Input => Path.Combine(root, "input");
    private string EventsInput => Path.Combine(root, "events");
    private static string Godot => Environment.GetEnvironmentVariable("PAL_TEST_GODOT")
        ?? throw new InvalidOperationException("Set PAL_TEST_GODOT to the Godot 4.7.2 mono console executable.");

    public WorldPrepareProcessTests()
    {
        repo = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(repo, "GodotPal.sln"))) repo = Directory.GetParent(repo)!.FullName;
        string testId = Guid.NewGuid().ToString("N");
        output = Path.Combine(repo, "src", "Pal.Game", "Assets", "PrepareTests", $"world-{testId}-a");
        outputSecond = Path.Combine(repo, "src", "Pal.Game", "Assets", "PrepareTests", $"world-{testId}-b");
        SyntheticWorldBundle.Write(Input);
        SyntheticWorldBundle.WriteEvents(EventsInput);
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("empty")]
    [InlineData("duplicate")]
    [InlineData("unknown")]
    [InlineData("timeout")]
    public async Task Argument_errors_are_noninteractive_exit_two(string kind)
    {
        string[] args = kind switch
        {
            "missing" => [],
            "empty" => ["--input", "", "--output", output],
            "duplicate" => ["--input", Input, "--output", output, "--input", Input],
            "unknown" => ["--input", Input, "--output", output, "--overwrite", "true"],
            _ => ["--input", Input, "--output", output, "--timeout-seconds", "0"],
        };
        var result = await PrepareProcessRunner.RunPalCli(["assets", "prepare", "--domain", "world", "--repo-root", repo, .. args]);
        Assert.Equal(2, result.ExitCode);
        Assert.Contains("argument error:", result.Text);
        Assert.False(Directory.Exists(output));
    }

    [Theory]
    [InlineData("outside-assets")]
    [InlineData("nonempty")]
    [InlineData("target-file")]
    [InlineData("output-inside-input")]
    [InlineData("input-inside-output")]
    [InlineData("same-path")]
    public async Task Unsafe_destinations_never_overwrite_or_change_the_source(string kind)
    {
        string inputArg = Input, outputArg = output;
        switch (kind)
        {
            case "outside-assets": outputArg = Path.Combine(root, "outside"); break;
            case "nonempty": Directory.CreateDirectory(output); File.WriteAllText(Path.Combine(output, "keep.txt"), "keep"); break;
            case "target-file": Directory.CreateDirectory(Path.GetDirectoryName(output)!); File.WriteAllText(output, "keep"); break;
            case "output-inside-input": inputArg = Path.GetDirectoryName(output)!; Directory.CreateDirectory(inputArg); break;
            case "input-inside-output": outputArg = Path.GetDirectoryName(output)!; inputArg = output; Directory.CreateDirectory(inputArg); break;
            case "same-path": inputArg = output; Directory.CreateDirectory(inputArg); break;
        }
        var before = Snapshot(Input);
        var result = await RunPrepare(inputArg, outputArg);
        Assert.Equal(1, result.ExitCode);
        Assert.Equal(before, Snapshot(Input));
        if (kind == "nonempty") Assert.Equal("keep", File.ReadAllText(Path.Combine(output, "keep.txt")));
        if (kind == "target-file") { Assert.Equal("keep", File.ReadAllText(output)); File.Delete(output); }
        if (kind.Contains("inside") || kind == "same-path") Assert.Contains("overlap", result.Text);
    }

    [Theory]
    [InlineData("input-ancestor")]
    [InlineData("input-descendant")]
    [InlineData("output-ancestor")]
    public async Task Links_in_ancestors_or_recursively_in_package_are_rejected(string kind)
    {
        string link = kind == "output-ancestor" ? output : kind == "input-descendant" ? Path.Combine(Input, "linked") : Path.Combine(root, "linked");
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        await PrepareProcessRunner.CreateDirectoryLink(link, kind == "input-descendant" ? root : Input);
        try
        {
            var result = await RunPrepare(
                kind == "input-ancestor" ? Path.Combine(link, "maps") : Input,
                kind == "output-ancestor" ? Path.Combine(link, "new") : output);
            Assert.Equal(1, result.ExitCode);
            Assert.Contains("link", result.Text, StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(output, "WorldManifest.res")));
        }
        finally { PrepareProcessRunner.DeleteDirectoryLink(link); }
    }

    [Fact]
    public async Task Project_contained_input_is_rejected_unchanged_before_Godot_can_start()
    {
        string projectInput = output + "-input";
        try
        {
            SyntheticWorldBundle.Write(projectInput);
            var before = Snapshot(projectInput);
            string unavailableGodot = Path.Combine(root, "godot-must-not-start.exe");
            var result = await PrepareProcessRunner.RunPalCli(
                "assets", "prepare", "--domain", "world", "--repo-root", repo,
                "--input", Path.Combine(projectInput, "..", Path.GetFileName(projectInput)),
                "--output", output, "--godot-path", unavailableGodot);
            Assert.Equal(1, result.ExitCode);
            Assert.Equal(before, Snapshot(projectInput));
            Assert.False(Directory.Exists(output));
            Assert.Contains("InputPath must be outside src/Pal.Game", result.Text);
            Assert.DoesNotContain(unavailableGodot, result.Text);
        }
        finally { if (Directory.Exists(projectInput)) Directory.Delete(projectInput, true); }
    }

    [Fact]
    public async Task Missing_input_is_data_error_not_argument_error()
    {
        var result = await RunPrepare(Path.Combine(root, "absent"), output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("existing complete world package", result.Text);
    }

    [Fact]
    public async Task Synthetic_three_scene_world_prepares_deterministically_loads_offline_and_refuses_overwrite()
    {
        foreach (string file in Directory.GetFiles(Input, "*", SearchOption.AllDirectories))
            File.SetAttributes(file, FileAttributes.ReadOnly);
        var beforeInput = Snapshot(Input);
        var beforeEvents = Snapshot(EventsInput);

        var first = await RunPrepare(Input, output, "--events", EventsInput);
        AssertWorldPublished(first, output);
        Assert.Empty(Directory.GetFiles(output, "*.json", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(output, "*.tscn", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(output, "*.png", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(output, "*.import", SearchOption.AllDirectories));
        Assert.Equal(beforeInput, Snapshot(Input));
        Assert.Equal(beforeEvents, Snapshot(EventsInput));

        // Second clean run verifies deterministic batch output across repeated runs.
        var second = await RunPrepare(Input, outputSecond, "--events", EventsInput);
        AssertWorldPublished(second, outputSecond);

        Assert.Empty(Directory.GetFiles(output, "*.tres", SearchOption.AllDirectories));
        Assert.Empty(Directory.GetFiles(outputSecond, "*.tres", SearchOption.AllDirectories));
        string[] filesA = Directory.GetFiles(output, "*.res", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(output, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        string[] filesB = Directory.GetFiles(outputSecond, "*.res", SearchOption.AllDirectories)
            .Select(p => Path.GetRelativePath(outputSecond, p).Replace('\\', '/')).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(filesA, filesB);

        string uriA = "res://" + Path.GetRelativePath(Path.Combine(repo, "src", "Pal.Game"), output).Replace('\\', '/');
        string uriB = "res://" + Path.GetRelativePath(Path.Combine(repo, "src", "Pal.Game"), outputSecond).Replace('\\', '/');
        foreach (string rel in filesA)
        {
            string normalizedA = NormalizeResource(Path.Combine(output, rel), uriA);
            string normalizedB = NormalizeResource(Path.Combine(outputSecond, rel), uriB);
            Assert.Equal(normalizedA, normalizedB);
        }

        // Re-running against an already-populated output directory refuses overwrite cleanly.
        var published = Snapshot(output);
        var collision = await RunPrepare(Input, output, "--events", EventsInput);
        Assert.Equal(1, collision.ExitCode);
        Assert.Contains("new or empty", collision.Text);
        Assert.Equal(published, Snapshot(output));

        // Separate Godot process loads only native .res resources with source inputs removed.
        Directory.Move(Input, Input + "-offline");
        Directory.Move(EventsInput, EventsInput + "-offline");
        var loaded = await PrepareProcessRunner.Run(Godot,
            "--headless", "--path", Path.Combine(repo, "src", "Pal.Game"),
            "--script", Path.Combine(repo, "tests", "Fixtures", "VerifyNativeWorld.gd"),
            "--", "--native-root", uriA);
        Assert.True(loaded.ExitCode == 0, loaded.Text);
        Assert.DoesNotMatch(@"(?im)^\s*(ERROR:|SCRIPT ERROR:|Unhandled exception)", loaded.Text);
        Assert.Contains("PAL_WORLD_VERIFIED", loaded.Text);
    }

    [Fact]
    public async Task Corrupted_bundle_is_rejected_before_any_output()
    {
        SyntheticWorldBundle.Mutate(Input, "world-scenes.json", n => n["totalSceneCount"] = 9, rehash: false);
        var result = await RunPrepare(Input, output);
        Assert.Equal(1, result.ExitCode);
        Assert.Contains("SHA-256 mismatch", result.Text);
        Assert.False(Directory.Exists(output));
    }

    private static void AssertWorldPublished(PrepareProcessRunner.Result result, string directory)
    {
        // Godot can emit the native marker and still crash during shutdown.
        Assert.True(result.ExitCode == 0, result.Text);
        Assert.Contains("PAL_PREPARE_WORLD_NATIVE", result.Text);
        Assert.True(File.Exists(Path.Combine(directory, "WorldManifest.res")), result.Text);
        Assert.True(File.Exists(Path.Combine(directory, "GlobalEventObjects.res")), result.Text);
        Assert.True(File.Exists(Path.Combine(directory, "EventArchive.res")), result.Text);
    }

    private static string NormalizeResource(string path, string rootUri)
    {
        byte[] bytes = File.ReadAllBytes(path);
        Assert.True(bytes.AsSpan().StartsWith("RSCC"u8), Path.GetFileName(path));
        var resource = GodotBinaryResourceReader.Read(bytes);
        // Resource UIDs and local subresource names vary between saves. References are
        // table indices, so preserve order, types and every property in both tables.
        return JsonSerializer.Serialize(new
        {
            resource.FormatVersion,
            resource.ResourceType,
            resource.ScriptClass,
            External = resource.ExternalResources.Select(item => new { item.Type, item.Path }),
            Internal = resource.InternalResources.Select(item => new { item.Type, item.Properties }),
        }).Replace(rootUri, "res://<ROOT>", StringComparison.Ordinal);
    }

    private Task<PrepareProcessRunner.Result> RunPrepare(string inputPath, string outputPath, params string[] extra) =>
        PrepareProcessRunner.RunPalCli([
            "assets", "prepare", "--domain", "world", "--repo-root", repo,
            "--input", inputPath, "--output", outputPath, "--godot-path", Godot, .. extra
        ]);

    private static string[] Snapshot(string directory) => Directory.GetFiles(directory, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal)
        .Select(p => $"{Path.GetRelativePath(directory, p)}:{SyntheticWorldBundle.Hash(File.ReadAllBytes(p))}")
        .ToArray();

    public void Dispose()
    {
        List<Exception>? errors = null;
        foreach (string dir in new[] { root, output, outputSecond })
        {
            if (!Directory.Exists(dir)) continue;
            try
            {
                foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                (errors ??= []).Add(ex);
            }
        }
        PrepareProcessRunner.PruneEmptyPrepareParents(Path.Combine(repo, "src", "Pal.Game"));
        if (errors is { Count: > 0 })
            throw new AggregateException("Failed to clean up one or more WorldPrepareProcessTests staging directories.", errors);
    }
}
