using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Pal.Analyzers;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class PalArchitectureAnalyzerTests
{
    private static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(string assemblyName, params string[] sources)
    {
        var trees = sources.Select(s => CSharpSyntaxTree.ParseText(s)).ToArray();
        var refs = new[]
        {
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute).Assembly.Location),
            MetadataReference.CreateFromFile(typeof(System.Diagnostics.Process).Assembly.Location),
        };
        var compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        var withAnalyzers = compilation.WithAnalyzers(
            ImmutableArray.Create<DiagnosticAnalyzer>(new PalArchitectureAnalyzer()));
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    [Fact]
    public async Task PAL0001_rejects_game_runtime_referencing_Editor()
    {
        var diags = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Editor; public sealed class PrepTool {}",
            "using Pal.Game.Editor; namespace Pal.Game.Profiles; public sealed class Loader {}");

        Assert.Contains(diags, x => x.Id == PalArchitectureAnalyzer.LayerViolationId);
    }

    [Fact]
    public async Task PAL0001_rejects_foundation_reverse_dependency_and_allows_upward_consumption()
    {
        var bad = await AnalyzeAsync("Pal.Core",
            "namespace Pal.Core.Battle; public sealed class Combat {}",
            "using Pal.Core.Battle; namespace Pal.Core.State; public sealed class RoleState {}");
        Assert.Contains(bad, x => x.Id == PalArchitectureAnalyzer.LayerViolationId);

        var good = await AnalyzeAsync("Pal.Core",
            "namespace Pal.Core.Shared; public static class Consts {}",
            "using Pal.Core.Shared; namespace Pal.Core.State; public sealed class RoleState {}");
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.LayerViolationId);
    }

    [Fact]
    public async Task PAL0001_rejects_cross_view_dependency_and_allows_Main_orchestration()
    {
        var bad = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Battle; public sealed class BattleView {}",
            "using Pal.Game.Battle; namespace Pal.Game.Dialogue; public sealed class DialogueView {}");
        Assert.Contains(bad, x => x.Id == PalArchitectureAnalyzer.LayerViolationId);

        var good = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Battle; public sealed class BattleView {}",
            "using Pal.Game.Battle; namespace Pal.Game; public sealed class Main { BattleView? _b; }");
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.LayerViolationId);
    }

    [Fact]
    public async Task PAL0002_allows_PalExtract_on_Core_but_rejects_other_friends_and_any_Game_friend()
    {
        var coreGood = await AnalyzeAsync("Pal.Core",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Pal.Extract\")]");
        Assert.DoesNotContain(coreGood, x => x.Id == PalArchitectureAnalyzer.FriendAssemblyViolationId);

        var coreBad = await AnalyzeAsync("Pal.Core",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Pal.Core.UnitTests\")]");
        var dCore = Assert.Single(coreBad, x => x.Id == PalArchitectureAnalyzer.FriendAssemblyViolationId);
        Assert.Contains("Pal.Extract", dCore.GetMessage());

        var gameBad = await AnalyzeAsync("Pal.Game",
            "[assembly: System.Runtime.CompilerServices.InternalsVisibleTo(\"Pal.Game.Tests\")]");
        Assert.Single(gameBad, x => x.Id == PalArchitectureAnalyzer.FriendAssemblyViolationId);
    }

    [Fact]
    public async Task PAL0003_rejects_test_hooks_in_production_and_allows_normal_production_members()
    {
        var bad = await AnalyzeAsync("Pal.Core",
            """
            namespace Pal.Core.Battle;
            public sealed class Engine
            {
                public static bool EnableTestMode { get; set; }
                public void ResetForTest() {}
                public static int TestOverrideCounter;
            }
            """);
        var pal3 = bad.Where(x => x.Id == PalArchitectureAnalyzer.ProductionTestHookId).ToArray();
        Assert.Equal(3, pal3.Length);
        Assert.All(pal3, d => Assert.Contains("自修复指引", d.GetMessage()));

        var good = await AnalyzeAsync("Pal.Core",
            """
            namespace Pal.Core.Battle;
            public sealed class Engine
            {
                public static readonly int DefaultLimit = 10;
                public void Step() {}
            }
            """);
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.ProductionTestHookId);
    }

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
        var pal4 = bad.Where(x => x.Id == PalArchitectureAnalyzer.GodotRefCountedDisposeId).ToArray();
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
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.GodotRefCountedDisposeId);
    }

    [Fact]
    public async Task PAL0002_rejects_msbuild_autogenerated_InternalsVisibleTo_to_PalBattleSolver()
    {
        var bad = await AnalyzeAsync("Pal.Core",
            """
            // <auto-generated/>
            [assembly: System.Runtime.CompilerServices.InternalsVisibleToAttribute("Pal.BattleSolver")]
            """);
        var pal2 = bad.Where(x => x.Id == PalArchitectureAnalyzer.FriendAssemblyViolationId).ToArray();
        Assert.Single(pal2);
        Assert.Contains("Pal.BattleSolver", pal2[0].GetMessage());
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
        var pal5 = bad.Where(x => x.Id == PalArchitectureAnalyzer.RuntimeProcessForbiddenId).ToArray();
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
        Assert.DoesNotContain(goodEditor, x => x.Id == PalArchitectureAnalyzer.RuntimeProcessForbiddenId);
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
        var pal6 = bad.Where(x => x.Id == PalArchitectureAnalyzer.GodotResourceExportDefaultId).ToArray();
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
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.GodotResourceExportDefaultId);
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
        var pal7 = bad.Where(x => x.Id == PalArchitectureAnalyzer.RuntimeResourceLoaderCacheModeId).ToArray();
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
        Assert.DoesNotContain(good, x => x.Id == PalArchitectureAnalyzer.RuntimeResourceLoaderCacheModeId);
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
        var diagnostic = Assert.Single(diagnostics.Where(d => d.Id == "PAL0007"));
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
        Assert.Equal(expected, diagnostics.Count(d => d.Id == "PAL0007"));
    }

    [Fact]
    public async Task PAL0001_complement_rules_cover_Audio_Cutscene_Rendering_and_frozen_M3_slice()
    {
        var foundationToCutscene = await AnalyzeAsync("Pal.Core",
            "namespace Pal.Core.Cutscene; public sealed class Movie {}",
            "using Pal.Core.Cutscene; namespace Pal.Core.State; public sealed class BadState {}");
        Assert.Contains(foundationToCutscene, d => d.Id == PalArchitectureAnalyzer.LayerViolationId);

        var resourcesToRendering = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Rendering; public sealed class Lut {}",
            "using Pal.Game.Rendering; namespace Pal.Game.Resources; public sealed class BadRes {}");
        Assert.Contains(resourcesToRendering, d => d.Id == PalArchitectureAnalyzer.LayerViolationId);

        var crossViewCutsceneAudio = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Audio; public sealed class Host {}",
            "using Pal.Game.Audio; namespace Pal.Game.Cutscene; public sealed class Player {}");
        Assert.Contains(crossViewCutsceneAudio, d => d.Id == PalArchitectureAnalyzer.LayerViolationId);

        var frozenM3 = await AnalyzeAsync("Pal.Game",
            "namespace Pal.Game.Resources { public sealed class PalNpcInteractionProfile {} }",
            "namespace Pal.Game.Battle { public sealed class View { Pal.Game.Resources.PalNpcInteractionProfile? _p; } }");
        Assert.Contains(frozenM3, d => d.Id == PalArchitectureAnalyzer.LayerViolationId);
    }

    [Fact]
    public async Task PAL0003_rejects_PAL_E2E_environment_variable_reads_in_production()
    {
        var bad = await AnalyzeAsync("Pal.Game",
            """
            namespace Pal.Game;
            public sealed class Main
            {
                public string? ReadHook() => System.Environment.GetEnvironmentVariable("PAL_E2E_SCENARIO_PATH");
            }
            """);
        Assert.Contains(bad, d => d.Id == PalArchitectureAnalyzer.ProductionTestHookId);
    }

    [Fact]
    public async Task PAL0008_rejects_new_System_Text_Json_in_PalGame_runtime_and_allows_Editor_and_allowlist()
    {
        const string jsonStub = "namespace System.Text.Json { public sealed class JsonDocument {} }";
        var bad = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game.Battle; public sealed class BadJsonView { JsonDocument? _d; }");
        Assert.NotEmpty(bad.Where(d => d.Id == PalArchitectureAnalyzer.RuntimeOfflineJsonForbiddenId));

        var goodEditor = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game.Editor; public sealed class PrepareX { JsonDocument? _d; }");
        Assert.DoesNotContain(goodEditor, d => d.Id == PalArchitectureAnalyzer.RuntimeOfflineJsonForbiddenId);

        var goodAllowlisted = await AnalyzeAsync("Pal.Game",
            jsonStub,
            "using System.Text.Json; namespace Pal.Game; public sealed class DesktopSettingsStorage { JsonDocument? _d; }");
        Assert.DoesNotContain(goodAllowlisted, d => d.Id == PalArchitectureAnalyzer.RuntimeOfflineJsonForbiddenId);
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
        Assert.Single(badRng, d => d.Id == PalArchitectureAnalyzer.PresentationRandomAndQuitId);

        var badQuit = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            namespace Pal.Game.Cutscene;
            public sealed class Ending {
                public void Finish(Godot.SceneTree tree) => tree.Quit(0);
            }
            """);
        Assert.Single(badQuit, d => d.Id == PalArchitectureAnalyzer.PresentationRandomAndQuitId);

        var goodQuit = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            namespace Pal.Game;
            public sealed class GameStartup {
                public void Finish(Godot.SceneTree tree) => tree.Quit(0);
            }
            """);
        Assert.DoesNotContain(goodQuit, d => d.Id == PalArchitectureAnalyzer.PresentationRandomAndQuitId);
    }

    [Fact]
    public async Task PAL0010_rejects_untyped_empty_catch_and_Windows_only_Normal_ReadOnly_FileAttributes()
    {
        var badCatch = await AnalyzeAsync("Pal.Core",
            """
            namespace Pal.Core.Save;
            public sealed class Cleanup {
                public void Run() { try { } catch { } }
            }
            """);
        Assert.Single(badCatch, d => d.Id == PalArchitectureAnalyzer.SilentCatchAndPlatformAttrId);

        var badAttrs = await AnalyzeAsync("Pal.Game.Tests",
            """
            using System.IO;
            namespace Pal.Game.Tests;
            public sealed class AttrTest {
                public FileAttributes Bad() => FileAttributes.Normal | FileAttributes.ReadOnly;
            }
            """);
        Assert.Single(badAttrs, d => d.Id == PalArchitectureAnalyzer.SilentCatchAndPlatformAttrId);

        var good = await AnalyzeAsync("Pal.Core",
            """
            using System.IO;
            namespace Pal.Core.Save;
            public sealed class SafeCleanup {
                public FileAttributes Good() => FileAttributes.ReadOnly;
                public void Run() { try { } catch (IOException) { } }
            }
            """);
        Assert.DoesNotContain(good, d => d.Id == PalArchitectureAnalyzer.SilentCatchAndPlatformAttrId);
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
        var policy = diagnostics.Where(d => d.Id == "PAL0007").ToArray();
        Assert.Equal(expected, policy.Length);
        Assert.All(policy, diagnostic => Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity));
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
        Assert.Contains(badDiags, d => d.Id == PalArchitectureAnalyzer.ExitTreeDisposeForbiddenId);

        var goodDiags = await AnalyzeAsync("Pal.Game", api, good);
        Assert.DoesNotContain(goodDiags, d => d.Id == PalArchitectureAnalyzer.ExitTreeDisposeForbiddenId);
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
        var pal13 = bad.Where(d => d.Id == PalArchitectureAnalyzer.RuntimeCmdlineArgsForbiddenId).ToArray();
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
        Assert.DoesNotContain(goodStartup, d => d.Id == PalArchitectureAnalyzer.RuntimeCmdlineArgsForbiddenId);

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
        Assert.DoesNotContain(goodEditor, d => d.Id == PalArchitectureAnalyzer.RuntimeCmdlineArgsForbiddenId);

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
        Assert.DoesNotContain(goodTests, d => d.Id == PalArchitectureAnalyzer.RuntimeCmdlineArgsForbiddenId);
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
        var pal14 = bad.Where(d => d.Id == PalArchitectureAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId).ToArray();
        Assert.Single(pal14);
        Assert.Equal(DiagnosticSeverity.Error, pal14[0].Severity);
        Assert.Contains("GetSlice", pal14[0].GetMessage());

        var goodSelf = await AnalyzeAsync("Pal.Game", uiStub);
        Assert.DoesNotContain(goodSelf, d => d.Id == PalArchitectureAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId);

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
        Assert.DoesNotContain(goodTests, d => d.Id == PalArchitectureAnalyzer.RuntimeUiSpriteTryGetSliceForbiddenId);
    }

    [Fact]
    public async Task Pal0015_Forbids_RawBinaryPayloads_And_Destructuring_In_Logger_Calls_And_LoggerMessage()
    {
        const string loggingStub = """
            using System;
            namespace Microsoft.Extensions.Logging
            {
                public enum LogLevel { Trace, Debug, Information, Warning, Error, Critical, None }
                public interface ILogger { }
                public interface ILogger<out TCategoryName> : ILogger { }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class LoggerMessageAttribute : Attribute
                {
                    public LoggerMessageAttribute() { }
                    public LoggerMessageAttribute(LogLevel level, string message) { Level = level; Message = message; }
                    public LogLevel Level { get; set; }
                    public string? Message { get; set; }
                    public string? EventName { get; set; }
                }
                public static class LoggerExtensions
                {
                    public static void LogTrace(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogDebug(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogInformation(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogWarning(this ILogger logger, string? message, params object?[] args) { }
                    public static void LogError(this ILogger logger, Exception? ex, string? message, params object?[] args) { }
                    public static void LogCritical(this ILogger logger, string? message, params object?[] args) { }
                    public static void Log(this ILogger logger, LogLevel level, string? message, params object?[] args) { }
                }
            }
            """;

        // 1. Raw binary payloads in ILogger extension calls
        var badLoggerCalls = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using System.Collections.Generic;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public sealed class BadLoggerCalls
            {
                public void Run(
                    ILogger logger,
                    byte[] rawBytes,
                    ReadOnlyMemory<byte> rom,
                    Memory<byte> mem,
                    Dictionary<string, byte[]> dict,
                    IReadOnlyDictionary<int, byte[]> roDict)
                {
                    logger.LogInformation("Raw {Data}", rawBytes);
                    logger.LogDebug("Rom {Data}", rom);
                    logger.LogWarning("Mem {Data}", mem);
                    logger.LogError(null, "Dict {Data}", dict);
                    logger.Log(LogLevel.Information, "RoDict {Data}", roDict);
                }
            }
            """);
        var badCallDiags = badLoggerCalls.Where(d => d.Id == PalArchitectureAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(5, badCallDiags.Length);
        Assert.All(badCallDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 2. Raw binary payloads in [LoggerMessage] method parameters (including Span/ReadOnlySpan)
        var badLoggerMessage = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using System.Collections.Generic;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            internal static partial class BadLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Bytes {Data}")]
                public static partial void LogBytes(ILogger logger, byte[] data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Rom {Data}")]
                public static partial void LogRom(ILogger logger, ReadOnlyMemory<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Mem {Data}")]
                public static partial void LogMem(ILogger logger, Memory<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "RoSpan {Data}")]
                public static partial void LogRoSpan(ILogger logger, ReadOnlySpan<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Span {Data}")]
                public static partial void LogSpan(ILogger logger, Span<byte> data);

                [LoggerMessage(Level = LogLevel.Information, Message = "Dict {Data}")]
                public static partial void LogDict(ILogger logger, IDictionary<string, byte[]> data);
            }
            """);
        var badMsgDiags = badLoggerMessage.Where(d => d.Id == PalArchitectureAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(6, badMsgDiags.Length);
        Assert.All(badMsgDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 3. {@...} destructuring in ILogger templates and [LoggerMessage] templates
        var badDestructuring = await AnalyzeAsync("Pal.Game",
            loggingStub,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.LoggingTests;
            internal static partial class DestructureLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Named {@State}")]
                public static partial void LogNamed(ILogger logger, string state);

                [LoggerMessage(LogLevel.Warning, "Positional {@Payload}")]
                public static partial void LogPositional(ILogger logger, string payload);

                public static void Call(ILogger logger, object state)
                {
                    logger.LogInformation("Inline {@State}", state);
                    logger.LogDebug("Nested {{{@State}}}", state);
                }
            }
            """);
        var destructDiags = badDestructuring.Where(d => d.Id == PalArchitectureAnalyzer.LoggingPayloadAndDestructuringForbiddenId).ToArray();
        Assert.Equal(4, destructDiags.Length);
        Assert.All(destructDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 4. Valid scalar/summary logging and escaped {{@Literal}} do not trigger PAL0015
        var clean = await AnalyzeAsync("Pal.Core",
            loggingStub,
            """
            using System;
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            internal static partial class CleanLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Loaded {Count} bytes ({Sha256}) with escaped {{@Literal}}")]
                public static partial void LogLoaded(ILogger logger, int count, string sha256);

                public static void Run(ILogger logger, byte[] rawBytes, ReadOnlySpan<byte> span)
                {
                    logger.LogInformation("Loaded {Length} bytes with escaped {{@Literal}}", rawBytes.Length);
                    LogLoaded(logger, span.Length, "abc123");
                }
            }
            """);
        Assert.DoesNotContain(clean, d => d.Id == PalArchitectureAnalyzer.LoggingPayloadAndDestructuringForbiddenId);
    }

    [Fact]
    public async Task Pal0016_Forbids_BeginScope_PalSummaryCategory_And_LoggerMessage_In_GodotNode()
    {
        const string stubs = """
            using System;
            namespace Godot
            {
                public class GodotObject { }
                public class Node : GodotObject { }
            }
            namespace Microsoft.Extensions.Logging
            {
                public enum LogLevel { Trace, Debug, Information, Warning, Error, Critical, None }
                public interface ILogger
                {
                    IDisposable BeginScope<TState>(TState state) where TState : notnull;
                }
                public interface ILoggerFactory
                {
                    ILogger CreateLogger(string categoryName);
                }
                public static class LoggerExtensions
                {
                    public static IDisposable BeginScope(this ILogger logger, string messageFormat, params object[] args) => null!;
                }
                public static class LoggerFactoryExtensions
                {
                    public static ILogger CreateLogger(this ILoggerFactory factory, Type type) => factory.CreateLogger(type.FullName!);
                }
                [AttributeUsage(AttributeTargets.Method)]
                public sealed class LoggerMessageAttribute : Attribute
                {
                    public LogLevel Level { get; set; }
                    public string Message { get; set; } = "";
                }
            }
            """;

        // 1. ILogger.BeginScope and LoggerExtensions.BeginScope are forbidden
        var badScope = await AnalyzeAsync("Pal.Core",
            stubs,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public static class ScopeSample
            {
                public static void Run(ILogger logger)
                {
                    using var s1 = logger.BeginScope("ctx");
                    using var s2 = logger.BeginScope("ctx {Id}", 1);
                }
            }
            """);
        var scopeDiags = badScope.Where(d => d.Id == PalArchitectureAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, scopeDiags.Length);
        Assert.All(scopeDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 2. Pal.Summary and Pal.Summary.* logger categories are forbidden
        var badCategory = await AnalyzeAsync("Pal.Core",
            stubs,
            """
            using Microsoft.Extensions.Logging;
            namespace Pal.Core.LoggingTests;
            public static class CategorySample
            {
                public static void Run(ILoggerFactory factory)
                {
                    _ = factory.CreateLogger("Pal.Summary");
                    _ = factory.CreateLogger("Pal.Summary.Battle");
                    _ = factory.CreateLogger("Pal.Core.ValidCategory");
                }
            }
            """);
        var categoryDiags = badCategory.Where(d => d.Id == PalArchitectureAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, categoryDiags.Length);
        Assert.All(categoryDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 3. [LoggerMessage] directly inside or nested inside Godot.Node is forbidden
        var badNodeLog = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            using Godot;
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.Scripts;
            public partial class SampleNode : Node
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Direct {Id}")]
                private static partial void LogDirect(ILogger logger, int id);

                internal static partial class NestedLog
                {
                    [LoggerMessage(Level = LogLevel.Information, Message = "Nested {Id}")]
                    public static partial void LogNested(ILogger logger, int id);
                }
            }
            """);
        var nodeLogDiags = badNodeLog.Where(d => d.Id == PalArchitectureAnalyzer.LoggingContractViolationId).ToArray();
        Assert.Equal(2, nodeLogDiags.Length);
        Assert.All(nodeLogDiags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));

        // 4. Dedicated non-GodotObject *Log class and standard ILoggerFactory usage pass cleanly
        var clean = await AnalyzeAsync("Pal.Game",
            stubs,
            """
            using System;
            using Microsoft.Extensions.Logging;
            namespace Pal.Game.Scripts;
            internal static partial class CleanSampleLog
            {
                [LoggerMessage(Level = LogLevel.Information, Message = "Ready {Id}")]
                public static partial void LogReady(ILogger logger, int id);
            }
            public sealed class FakeLogger : ILogger
            {
                public IDisposable BeginScope<TState>(TState state) where TState : notnull => null!;
            }
            public static class CleanUsage
            {
                public static void Run(ILoggerFactory factory)
                {
                    var logger = factory.CreateLogger(typeof(CleanUsage));
                    CleanSampleLog.LogReady(logger, 42);
                }
            }
            """);
        Assert.DoesNotContain(clean, d => d.Id == PalArchitectureAnalyzer.LoggingContractViolationId);
    }
}
