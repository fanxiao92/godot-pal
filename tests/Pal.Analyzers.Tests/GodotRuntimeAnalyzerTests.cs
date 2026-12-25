using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class GodotRuntimeAnalyzerTests
{
    private static Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string assemblyName, params string[] sources) =>
        AnalyzerTestHarness.AnalyzeAsync<GodotRuntimeAnalyzer>(assemblyName, sources);

    [Fact]
    public async Task PAL0004_rejects_using_and_Dispose_on_Godot_RefCounted_and_allows_non_RefCounted()
    {
        const string godotStub = """
            namespace Godot
            {
                public class GodotObject : System.IDisposable { public void Dispose() {} }
                public class RefCounted : GodotObject {}
                public class Resource : RefCounted {}
                public class Image : Resource {}
                public class Node : GodotObject {}
            }
            """;

        var bad = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            namespace Pal.Game.Rendering;
            public sealed class BadUsage
            {
                public void Run()
                {
                    using var img = new Godot.Image();
                    using (var res = new Godot.Resource()) {}
                    var img2 = new Godot.Image();
                    img2.Dispose();
                    Godot.Image? img3 = null;
                    img3?.Dispose();
                }
            }
            """);
        var pal4 = bad.Where(x => x.Id == GodotRuntimeAnalyzer.GodotRefCountedDisposeId).ToArray();
        Assert.Equal(4, pal4.Length);
        Assert.All(pal4, d => Assert.Contains("自修复指引", d.GetMessage()));

        var good = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            namespace Pal.Game.Rendering;
            public sealed class GoodUsage
            {
                public void Run()
                {
                    var img = new Godot.Image();
                    using var node = new Godot.Node();
                    _ = img;
                }
            }
            """);
        Assert.DoesNotContain(good, x => x.Id == GodotRuntimeAnalyzer.GodotRefCountedDisposeId);
    }

    [Fact]
    public async Task PAL0005_rejects_System_Diagnostics_Process_in_PalGame_runtime_and_allows_Editor()
    {
        var bad = await AnalyzeAsync("Pal.Game",
            """
            using System.Diagnostics;
            namespace Pal.Game.Cutscene;
            public sealed class VideoHelper
            {
                public void Transcode()
                {
                    var psi = new ProcessStartInfo("ffmpeg");
                    Process.Start(psi);
                }
            }
            """);
        var pal5 = bad.Where(x => x.Id == GodotRuntimeAnalyzer.RuntimeProcessForbiddenId).ToArray();
        Assert.NotEmpty(pal5);
        Assert.All(pal5, d => Assert.Contains("自修复指引", d.GetMessage()));

        var goodEditor = await AnalyzeAsync("Pal.Game",
            """
            using System.Diagnostics;
            namespace Pal.Game.Editor;
            public sealed class PrepareTool
            {
                public ProcessStartInfo Create() => new ProcessStartInfo("ffmpeg");
            }
            """);
        Assert.DoesNotContain(goodEditor, x => x.Id == GodotRuntimeAnalyzer.RuntimeProcessForbiddenId);
    }

    [Fact]
    public async Task PAL0006_rejects_non_default_scalar_export_initializers_on_Godot_Resource_and_allows_zero_empty_or_negative_sentinels()
    {
        const string godotStub = """
            namespace Godot
            {
                [System.AttributeUsage(System.AttributeTargets.Property | System.AttributeTargets.Field)]
                public sealed class ExportAttribute : System.Attribute {}
                public class Resource {}
            }
            """;

        var bad = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using Godot;
            namespace Pal.Game.Resources;
            public sealed partial class PalNewResource : Resource
            {
                [Export] public int FormatVersion { get; set; } = 1;
                [Export] public string Profile { get; set; } = "default";
                [Export] public bool Enabled { get; set; } = true;
            }
            """);
        var pal6 = bad.Where(x => x.Id == GodotRuntimeAnalyzer.GodotResourceExportDefaultId).ToArray();
        Assert.Equal(3, pal6.Length);
        Assert.All(pal6, d => Assert.Contains("自修复指引", d.GetMessage()));

        var good = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using Godot;
            namespace Pal.Game.Resources;
            public sealed partial class PalSafeResource : Resource
            {
                [Export] public int FormatVersion { get; set; } = 0;
                [Export] public int UnsetSentinel { get; set; } = -1;
                [Export] public string Profile { get; set; } = "";
                [Export] public bool Enabled { get; set; } = false;
                [Export] public int[] Values { get; set; } = System.Array.Empty<int>();
            }
            """);
        Assert.DoesNotContain(good, x => x.Id == GodotRuntimeAnalyzer.GodotResourceExportDefaultId);
    }

    [Fact]
    public async Task PAL0007_requires_CacheMode_IgnoreDeep_on_ResourceLoader_Load_in_PalGame_runtime()
    {
        const string godotStub = """
            namespace Godot
            {
                public class Resource {}
                public static class ResourceLoader
                {
                    public enum CacheMode { Ignore = 0, Reuse = 1, Replace = 2, IgnoreDeep = 3, ReplaceDeep = 4 }
                    public static Resource? Load(string path, string typeHint = "", CacheMode cacheMode = CacheMode.Reuse) => null;
                    public static T? Load<T>(string path, string typeHint = "", CacheMode cacheMode = CacheMode.Reuse) where T : class => null;
                }
            }
            """;

        var bad = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using Godot;
            namespace Pal.Game.Profiles;
            public sealed class BadLoader
            {
                public void Run()
                {
                    _ = ResourceLoader.Load("res://a.tres");
                    _ = ResourceLoader.Load<Resource>("res://b.tres", cacheMode: ResourceLoader.CacheMode.Reuse);
                    _ = ResourceLoader.Load("res://c.tres", "", ResourceLoader.CacheMode.Ignore);
                }
            }
            """);
        var pal7 = bad.Where(x => x.Id == GodotRuntimeAnalyzer.RuntimeResourceLoaderCacheModeId).ToArray();
        Assert.Equal(3, pal7.Length);
        Assert.All(pal7, d => Assert.Contains("自修复指引", d.GetMessage()));

        var good = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using Godot;
            namespace Pal.Game.Profiles;
            public sealed class GoodLoader
            {
                public void Run()
                {
                    _ = ResourceLoader.Load("res://a.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
                    _ = ResourceLoader.Load<Resource>("res://b.tres", "", ResourceLoader.CacheMode.IgnoreDeep);
                }
            }
            """,
            """
            using Godot;
            namespace Pal.Game.Editor;
            public sealed class EditorTool
            {
                public void Run() => _ = ResourceLoader.Load<Resource>("res://c.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            }
            """);
        Assert.DoesNotContain(good, x => x.Id == GodotRuntimeAnalyzer.RuntimeResourceLoaderCacheModeId);
    }

    [Theory]
    [InlineData("Pal.Game", "Pal.Game.Editor")]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests")]
    public async Task PAL0007_requires_IgnoreDeep_in_Editor_and_GameTests(string assembly, string callerNamespace)
    {
        var diagnostics = await AnalyzeAsync(assembly,
            """
            namespace Godot {
                public class Resource {}
                public static class ResourceLoader {
                    public enum CacheMode { Ignore, Reuse, Replace, IgnoreDeep, ReplaceDeep }
                    public static T Load<T>(string path, string typeHint = "", CacheMode cacheMode = CacheMode.Reuse) => default;
                }
            }
            """,
            $$"""
            namespace {{callerNamespace}};
            public class Loader { public void Run() => Godot.ResourceLoader.Load<Godot.Resource>("res://a.tres"); }
            """);
        var diagnostic = Assert.Single(diagnostics.Where(d => d.Id == GodotRuntimeAnalyzer.RuntimeResourceLoaderCacheModeId));
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Theory]
    [InlineData("RL.Load<Resource>(\"a\")", 1)]
    [InlineData("global::Godot.ResourceLoader.Load(\"a\", cacheMode: Mode.ReplaceDeep)", 1)]
    [InlineData("Load(\"a\", cacheMode: Mode.Ignore)", 1)]
    [InlineData("RL.Load(\"a\", cacheMode: Mode.Replace)", 1)]
    [InlineData("RL.Load(\"a\", cacheMode: mode)", 1)]
    [InlineData("RL.Load(\"a\", cacheMode: Safe)", 0)]
    [InlineData("Load<Resource>(cacheMode: Mode.IgnoreDeep, path: \"a\")", 0)]
    [InlineData("RL.Load(cacheMode: Mode.IgnoreDeep, typeHint: \"\", path: \"a\")", 0)]
    [InlineData("GD.Load(\"a\")", 1)]
    [InlineData("global::Godot.GD.Load<Resource>(\"a\")", 1)]
    [InlineData("RL.LoadThreadedRequest(\"a\")", 1)]
    [InlineData("RL.LoadThreadedRequest(\"a\", \"\", false, Mode.Reuse)", 1)]
    [InlineData("RL.LoadThreadedRequest(cacheMode: Safe, path: \"a\", useSubThreads: true)", 0)]
    [InlineData("RL.LoadThreadedGet(\"a\")", 0)]
    [InlineData("RL.LoadThreadedGetStatus(\"a\")", 0)]
    [InlineData("Other.Load(\"a\")", 0)]
    [InlineData("new System.Func<string, string, Mode, Resource>(RL.Load)", 1)]
    [InlineData("new System.Func<string, Resource>(GD.Load)", 1)]
    [InlineData("new System.Func<string, string, bool, Mode, int>(RL.LoadThreadedRequest)", 1)]
    [InlineData("nameof(RL.Load)", 0)]
    [InlineData("new System.Func<Resource>(() => RL.Load(\"a\", cacheMode: Mode.IgnoreDeep))", 0)]
    [InlineData("new System.Func<string, Resource>(RL.LoadThreadedGet)", 0)]
    public async Task PAL0007_binds_cache_mode_and_blocks_resource_loading_shortcuts(string expression, int expected)
    {
        const string api = """
            namespace Godot {
                public class Resource {}
                public static class ResourceLoader {
                    public enum CacheMode { Ignore, Reuse, Replace, IgnoreDeep, ReplaceDeep }
                    public static Resource Load(string path, string typeHint = "", CacheMode cacheMode = CacheMode.Reuse) => null;
                    public static T Load<T>(string path, string typeHint = "", CacheMode cacheMode = CacheMode.Reuse) => default;
                    public static int LoadThreadedRequest(string path, string typeHint = "", bool useSubThreads = false, CacheMode cacheMode = CacheMode.Reuse) => 0;
                    public static Resource LoadThreadedGet(string path) => null;
                    public static int LoadThreadedGetStatus(string path) => 0;
                }
                public static class GD {
                    public static Resource Load(string path) => null;
                    public static T Load<T>(string path) => default;
                }
            }
            """;
        string caller = $$"""
            using Godot;
            using RL = Godot.ResourceLoader;
            using Mode = Godot.ResourceLoader.CacheMode;
            using static Godot.ResourceLoader;
            namespace Pal.Game.Tests;
            public class Loader {
                const Mode Safe = Mode.IgnoreDeep;
                public void Run() { Mode mode = Mode.IgnoreDeep; _ = {{expression}}; }
            }
            public static class Other { public static object Load(string path) => null; }
            """;
        var diagnostics = await AnalyzeAsync("Pal.Game.Tests", api, caller);
        Assert.Equal(expected, diagnostics.Count(d => d.Id == GodotRuntimeAnalyzer.RuntimeResourceLoaderCacheModeId));
    }

    [Theory]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 0, 1)]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 1, 1)]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 2, 1)]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 3, 0)]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 4, 0)]
    [InlineData("Pal.Game", "Pal.Game.Profiles", 5, 0)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 0, 1)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 1, 1)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 2, 1)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 3, 0)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 4, 0)]
    [InlineData("Pal.Game", "Pal.Game.Editor", 5, 0)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 0, 1)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 1, 1)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 2, 1)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 3, 0)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 4, 0)]
    [InlineData("Pal.Game.Tests", "Pal.Game.Tests", 5, 0)]
    [InlineData("Other.Assembly", "Other", 0, 0)]
    public async Task PAL0007_binds_manual_resource_registration_by_symbol(
        string assembly, string callerNamespace, int variant, int expected)
    {
        const string api = """
            namespace Godot {
                public class Resource {
                    public void TakeOverPath(string path) {}
                    public void SetPathCache(string path) {}
                }
            }
            """;
        string statement = variant switch
        {
            0 => "resource.TakeOverPath(\"res://a.tres\");",
            1 => "derived.TakeOverPath(\"res://a.tres\");",
            2 => "_ = new System.Action<string>(resource.TakeOverPath);",
            3 => "resource.SetPathCache(\"res://a.tres\");",
            4 => "Other.TakeOverPath(\"res://a.tres\");",
            _ => "_ = nameof(R.TakeOverPath);"
        };
        string caller = $$"""
            using R = Godot.Resource;
            namespace {{callerNamespace}};
            public class Derived : R {}
            public static class Other { public static void TakeOverPath(string path) {} }
            public class Author {
                public void Run() {
                    R resource = new();
                    Derived derived = new();
                    {{statement}}
                }
            }
            """;
        var diagnostics = await AnalyzeAsync(assembly, api, caller);
        var policy = diagnostics.Where(d => d.Id == GodotRuntimeAnalyzer.RuntimeResourceLoaderCacheModeId).ToArray();
        Assert.Equal(expected, policy.Length);
        Assert.All(policy, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
    }

    [Fact]
    public async Task PAL0008_rejects_new_System_Text_Json_in_PalGame_runtime_and_allows_Editor_and_allowlist()
    {
        const string jsonStub = "namespace System.Text.Json { public sealed class JsonDocument {} }";
        var bad = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game.Battle; public sealed class BadJsonView { JsonDocument? _d; }");
        Assert.NotEmpty(bad.Where(d => d.Id == GodotRuntimeAnalyzer.RuntimeOfflineJsonForbiddenId));

        var goodEditor = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game.Editor; public sealed class PrepareX { JsonDocument? _d; }");
        Assert.DoesNotContain(goodEditor, d => d.Id == GodotRuntimeAnalyzer.RuntimeOfflineJsonForbiddenId);

        var goodAllowlisted = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game; public sealed class DesktopSettingsStorage { JsonDocument? _d; }");
        Assert.DoesNotContain(goodAllowlisted, d => d.Id == GodotRuntimeAnalyzer.RuntimeOfflineJsonForbiddenId);
    }

    [Fact]
    public async Task PAL0009_rejects_view_NextInclusive_and_non_GameStartup_SceneTree_Quit()
    {
        const string stubs = """
            namespace Godot { public class SceneTree { public void Quit(int exitCode = 0) {} } }
            namespace Pal.Core.Battle {
                public interface IBattleRandom { int NextInclusive(int from, int to); }
                public interface IForkableBattleRandom : IBattleRandom { System.IDisposable Fork(); }
            }
            """;

        var badRng = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            namespace Pal.Game.Battle;
            public sealed class View {
                public int Sample(Pal.Core.Battle.IBattleRandom rng) => rng.NextInclusive(0, 5);
            }
            """);
        Assert.Single(badRng, d => d.Id == GodotRuntimeAnalyzer.PresentationRandomAndQuitId);

        var badQuit = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            namespace Pal.Game.Cutscene;
            public sealed class Ending {
                public void Finish(Godot.SceneTree tree) => tree.Quit(0);
            }
            """);
        Assert.Single(badQuit, d => d.Id == GodotRuntimeAnalyzer.PresentationRandomAndQuitId);

        var goodQuit = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            namespace Pal.Game;
            public sealed class GameStartup {
                public void Finish(Godot.SceneTree tree) => tree.Quit(0);
            }
            """);
        Assert.DoesNotContain(goodQuit, d => d.Id == GodotRuntimeAnalyzer.PresentationRandomAndQuitId);
    }

    [Fact]
    public async Task PAL0012_forbids_calling_Dispose_inside_Godot_Node_ExitTree_but_allows_Dispose_override()
    {
        const string api = """
            using System;
            namespace Godot {
                public class Node {
                    public virtual void _ExitTree() {}
                    protected virtual void Dispose(bool disposing) {}
                }
            }
            """;
        const string bad = """
            using System;
            using Godot;
            namespace Pal.Game.UI;
            public sealed class Buf : IDisposable { public void Dispose() {} }
            public sealed class BadView : Node {
                private readonly Buf buf = new();
                public override void _ExitTree() { buf.Dispose(); }
            }
            """;
        const string good = """
            using System;
            using Godot;
            namespace Pal.Game.UI;
            public sealed class Buf : IDisposable { public void Dispose() {} }
            public sealed class GoodView : Node {
                private readonly Buf buf = new();
                protected override void Dispose(bool disposing) {
                    if (disposing) buf.Dispose();
                    base.Dispose(disposing);
                }
            }
            """;
        var badDiags = await AnalyzeAsync("Pal.Game", api, bad);
        Assert.Contains(badDiags, d => d.Id == GodotRuntimeAnalyzer.ExitTreeDisposeForbiddenId);

        var goodDiags = await AnalyzeAsync("Pal.Game", api, good);
        Assert.DoesNotContain(goodDiags, d => d.Id == GodotRuntimeAnalyzer.ExitTreeDisposeForbiddenId);
    }

    [Fact]
    public async Task PAL0013_forbids_cmdline_reads_in_PalGame_runtime_outside_GameStartup_and_Editor()
    {
        const string godotStub = """
            namespace Godot {
                public static class OS {
                    public static string[] GetCmdlineArgs() => System.Array.Empty<string>();
                    public static string[] GetCmdlineUserArgs() => System.Array.Empty<string>();
                }
            }
            """;

        var bad = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using System;
            using Godot;
            namespace Pal.Game;
            public sealed class Main
            {
                public string[] ReadAll()
                {
                    _ = OS.GetCmdlineArgs();
                    _ = OS.GetCmdlineUserArgs();
                    return Environment.GetCommandLineArgs();
                }
            }
            """);
        var pal13 = bad.Where(d => d.Id == GodotRuntimeAnalyzer.RuntimeCmdlineArgsForbiddenId).ToArray();
        Assert.Equal(3, pal13.Length);
        Assert.All(pal13, d =>
        {
            Assert.Equal(DiagnosticSeverity.Error, d.Severity);
            Assert.Contains("自修复指引", d.GetMessage());
        });

        var goodStartup = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using System;
            using Godot;
            namespace Pal.Game;
            public sealed class GameStartup
            {
                public void Run()
                {
                    _ = OS.GetCmdlineArgs();
                    _ = OS.GetCmdlineUserArgs();
                    _ = Environment.GetCommandLineArgs();
                }
            }
            """);
        Assert.DoesNotContain(goodStartup, d => d.Id == GodotRuntimeAnalyzer.RuntimeCmdlineArgsForbiddenId);

        var goodEditor = await AnalyzeAsync("Pal.Game",
            godotStub,
            """
            using System;
            using Godot;
            namespace Pal.Game.Editor;
            public sealed class PackExternalAssets
            {
                public void Run()
                {
                    _ = OS.GetCmdlineArgs();
                    _ = OS.GetCmdlineUserArgs();
                    _ = Environment.GetCommandLineArgs();
                }
            }
            """);
        Assert.DoesNotContain(goodEditor, d => d.Id == GodotRuntimeAnalyzer.RuntimeCmdlineArgsForbiddenId);

        var goodTests = await AnalyzeAsync("Pal.Game.Tests",
            godotStub,
            """
            using System;
            using Godot;
            namespace Pal.Game.Tests;
            public sealed class Harness
            {
                public void Run()
                {
                    _ = OS.GetCmdlineUserArgs();
                    _ = Environment.GetCommandLineArgs();
                }
            }
            """);
        Assert.DoesNotContain(goodTests, d => d.Id == GodotRuntimeAnalyzer.RuntimeCmdlineArgsForbiddenId);
    }

    [Fact]
    public async Task Pal0014_Forbids_UiSprite_TryGetSlice_In_Game_Runtime_Outside_PalUiSpriteSheet_And_Editor()
    {
        const string uiStub = """
            namespace Pal.Game.Rendering
            {
                public readonly record struct PalUiSlice(int Width, int Height);
                public sealed class PalUiSpriteSheet
                {
                    public PalUiSlice GetSlice(int index) => TryGetSlice(index, out var s) ? s : default;
                    public bool TryGetSlice(int index, out PalUiSlice slice) { slice = default; return true; }
                }
            }
            """;

        var bad = await AnalyzeAsync("Pal.Game",
            uiStub,
            """
            using Pal.Game.Rendering;
            namespace Pal.Game.UI;
            public sealed class PalShopView
            {
                public bool Draw(PalUiSpriteSheet sheet) => sheet.TryGetSlice(19, out _);
            }
            """);
        var pal14 = bad.Where(d => d.Id == GodotRuntimeAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId).ToArray();
        Assert.Single(pal14);
        Assert.Equal(DiagnosticSeverity.Error, pal14[0].Severity);
        Assert.Contains("GetSlice", pal14[0].GetMessage());

        var goodSelf = await AnalyzeAsync("Pal.Game", uiStub);
        Assert.DoesNotContain(goodSelf, d => d.Id == GodotRuntimeAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId);

        var goodTests = await AnalyzeAsync("Pal.Game.Tests",
            uiStub,
            """
            using Pal.Game.Rendering;
            namespace Pal.Game.Tests;
            public sealed class UiTests
            {
                public bool Check(PalUiSpriteSheet sheet) => sheet.TryGetSlice(0, out _);
            }
            """);
        Assert.DoesNotContain(goodTests, d => d.Id == GodotRuntimeAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId);
    }
}
