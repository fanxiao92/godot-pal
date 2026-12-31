using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class AsyncBoundaryContractTests
{
    // Only enumerate direct children of source directories. Fixture repos, mounts, imports and
    // generated files can live under the same projects and must never be searched recursively.
    private static readonly string[] SourceDirectories =
    [
        "tests", "tests/Fixtures", "tests/Pal.Analyzers.Tests", "tests/Pal.BattleSolver.IntegrationTests",
        "tests/Pal.BattleSolver.UnitTests", "tests/Pal.Build.Tests", "tests/Pal.Build.Tests/Fixtures",
        "tests/Pal.Core.UnitTests", "tests/Pal.Core.UnitTests/Battle", "tests/Pal.Core.UnitTests/Events",
        "tests/Pal.Core.UnitTests/Input", "tests/Pal.Core.UnitTests/Logging", "tests/Pal.Core.UnitTests/Settings",
        "tests/Pal.Extract.IntegrationTests", "tests/Pal.Extract.Tests/Fixtures", "tests/Pal.Extract.UnitTests",
        "tests/Pal.Extract.UnitTests/Fixtures", "tests/Pal.Gameplay.GAS.UnitTests",
        "tests/Pal.Gameplay.GAS.UnitTests/Abilities", "tests/Pal.Gameplay.GAS.UnitTests/AbilitySystem",
        "tests/Pal.Gameplay.GAS.UnitTests/Attributes", "tests/Pal.Gameplay.GAS.UnitTests/Definitions",
        "tests/Pal.Gameplay.GAS.UnitTests/Effects", "tests/Pal.Gameplay.GAS.UnitTests/State", "tests/Pal.Gameplay.GAS.UnitTests/Tags",
        "tests/Pal.Gameplay.Inventory.UnitTests", "tests/Pal.Gameplay.Interaction.UnitTests", "tests/Pal.Gameplay.Narrative.UnitTests", "tests/Pal.Rpg.Tests/Battle/Setup", "tests/Pal.Rpg.Tests/Battle/TurnScheduling", "tests/Pal.Game.Tests", "tests/Pal.Game.Tests/E2E",
        "tests/Pal.Game.Tests/Tests", "tests/Pal.Game.Tests/Tests/Mobile", "tests/Pal.Game.Tests/Tests/Synthetic",
        "tests/Pal.Prepare.Tests", "tools", "tools/Pal.Analyzers", "tools/Pal.BattleSolver.Cli", "tools/Pal.Build",
        "tools/Pal.Build/Arch", "tools/Pal.Build/Assets", "tools/Pal.Build/Cli", "tools/Pal.Build/Commands",
        "tools/Pal.Build/Core", "tools/Pal.Build/Packaging", "tools/Pal.Build/Testing", "tools/Pal.Extract"
    ];

    [Fact]
    public void Tests_and_tools_use_completion_boundaries()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root.FullName, "GodotPal.sln")))
        {
            if (root.Parent is null || Path.Exists(Path.Combine(root.FullName, ".git")))
                throw new DirectoryNotFoundException("Cannot locate GodotPal.sln from test output.");
            root = root.Parent;
        }

        var failures = new List<string>();
        foreach (var relative in SourceDirectories)
        {
            var path = root.FullName;
            foreach (var segment in relative.Split('/'))
            {
                path = Path.Combine(path, segment);
                Assert.False(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint) || Path.Exists(Path.Combine(path, ".git")), relative);
            }
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*.cs"))
            {
                if (file.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
                var source = $"{relative}/{file.Name}";
                foreach (var member in Violations(source, File.ReadAllText(file.FullName)))
                    failures.Add($"{source}:{member.GetLocation().GetLineSpan().StartLinePosition.Line + 1}: {member}");
            }
        }
        Assert.Empty(failures);
    }

    // Bind framework receivers, not names like battle.Result, host.Wait or status.Sleep.
    private static readonly CSharpCompilation Framework = CSharpCompilation.Create("Boundary",
        [CSharpSyntaxTree.ParseText("global using System.Threading; global using System.Threading.Tasks;")],
        [MetadataReference.CreateFromFile(typeof(Task).Assembly.Location),
         MetadataReference.CreateFromFile(typeof(System.Diagnostics.Process).Assembly.Location)]);

    private static IEnumerable<SimpleNameSyntax> Violations(string path, string source)
    {
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(preprocessorSymbols: ["DEBUG"]));
        SemanticModel? model = null;
        foreach (var member in tree.GetRoot().DescendantNodes().OfType<ExpressionSyntax>())
        {
            var identifier = member switch
            {
                MemberAccessExpressionSyntax access => access.Name,
                MemberBindingExpressionSyntax binding => binding.Name,
                _ => null
            };
            if (identifier is null) continue;
            var name = identifier.Identifier.ValueText;
            if (name is not ("Delay" or "Yield" or "Sleep" or "WaitForExit" or "Wait" or "WaitAll" or "WaitAny"
                or "Result" or "GetResult" or "AwaitIdleFrame" or "SimulateFrames" or "ToSignal")) continue;
            if (name is not ("Result" or "AwaitIdleFrame" or "SimulateFrames") && member.Parent is not InvocationExpressionSyntax) continue;
            var method = member.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault()?.Identifier.ValueText;
            if (name == "ToSignal")
            {
                if (member.Parent is InvocationExpressionSyntax call && call.ArgumentList.Arguments.Any(a =>
                    a.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "ProcessFrame",
                        Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "SignalName" } }) &&
                    (path, method) is not ("tests/Pal.Game.Tests/Tests/DialogueDisplayFixtureTests.cs", "Until")
                        and not ("tests/Pal.Game.Tests/Tests/MainSceneTests.cs", "AssertStopped")
                        and not ("tests/Pal.Game.Tests/Tests/TitleDefaultLaunchAndResetTests.cs", "ObserveStoppedStartup"))
                    yield return identifier;
                continue;
            }

            // In process?.WaitForExit() the binding has no receiver of its own.
            var expression = member is MemberAccessExpressionSyntax direct ? direct.Expression :
                member.Ancestors().OfType<ConditionalAccessExpressionSyntax>().First().Expression;
            model ??= Framework.AddSyntaxTrees(tree).GetSemanticModel(tree);
            var type = model.GetTypeInfo(expression).Type ?? model.GetSymbolInfo(expression).Symbol as ITypeSymbol;
            if (member is MemberBindingExpressionSyntax && type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
                type = nullable.TypeArguments[0];
            var receiver = type?.OriginalDefinition.ToDisplayString();
            if ((receiver, name) switch
            {
                ("System.Threading.Tasks.Task", "Delay" or "Yield" or "Wait" or "WaitAll" or "WaitAny") => true,
                ("System.Threading.Tasks.Task<TResult>", "Result" or "Wait" or "WaitAll" or "WaitAny") => true,
                ("System.Threading.Tasks.ValueTask<TResult>", "Result") => true,
                ("System.Diagnostics.Process", "WaitForExit") => true,
                // FileShare.None has no release signal. Only the bounded contention backoff is intentional.
                ("System.Threading.Thread", "Sleep") => (path, method) != ("tools/Pal.Build/Core/PalLockManager.cs", "WithGpuPoolCoordLock"),
                (_, "GetResult") => expression is InvocationExpressionSyntax
                    { Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "GetAwaiter" }
                        or MemberBindingExpressionSyntax { Name.Identifier.ValueText: "GetAwaiter" } },
                // GdUnit is deliberately not a dependency of this project. Include delegate captures too.
                (_, "AwaitIdleFrame" or "SimulateFrames") => path.StartsWith("tests/Pal.Game.Tests/", StringComparison.Ordinal)
                    && model.GetSymbolInfo(member).Symbol is null,
                _ => false
            }) yield return identifier;
        }
    }

    [Fact]
    public void Detects_delays_blocking_reads_and_idle_frames()
    {
        var hits = Violations("tests/Pal.Game.Tests/Tests/Example.cs", """
            class Example {
                async Task Run(Task<int> pending, System.Diagnostics.Process process, ISceneRunner runner, SceneTree tree) {
                    await Task.Delay(250); await System.Threading.Tasks.Task.Yield(); Thread.Sleep(20);
                    pending.Wait(); _ = pending.Result; pending.GetAwaiter().GetResult(); process.WaitForExit();
                    System.Func<Task> idle = runner.AwaitIdleFrame;
                    while (true) await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
            }
            """);
        Assert.Equal(new[] { "Delay", "Yield", "Sleep", "Wait", "Result", "GetResult", "WaitForExit", "AwaitIdleFrame", "ToSignal" },
            hits.Select(hit => hit.Identifier.ValueText));
    }

    [Fact]
    public void CanvasDraw_Observe_cannot_fall_back_to_awaiting_ProcessFrame()
    {
        var hits = Violations("tests/Pal.Game.Tests/Tests/CanvasDraw.cs", """
            class CanvasDraw {
                async Task Observe(CanvasItem item, SceneTree tree) {
                    item.Draw += OnDraw;
                    item.TreeExiting += OnExit;
                    tree.ProcessFrame += OnProcessFrame;
                    await item.ToSignal(item, CanvasItem.SignalName.Draw);
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
            }
            """);
        Assert.Equal("tree.ToSignal", Assert.Single(hits).Parent!.ToString());
    }

    [Fact]
    public void Detects_unbound_game_frame_calls_and_delegate_captures()
    {
        var hits = Violations("tests/Pal.Game.Tests/Tests/Example.cs", """
            class Example {
                async Task Run(ISceneRunner runner) {
                    await runner.SimulateFrames(1);
                    await runner.SimulateFrames(2, 16);
                    System.Func<int, Task> simulate = runner.SimulateFrames;
                    runner?.SimulateFrames(1);
                }
            }
            """);
        Assert.Equal(new[] { "SimulateFrames", "SimulateFrames", "SimulateFrames", "SimulateFrames" },
            hits.Select(hit => hit.Identifier.ValueText));
    }

    [Fact]
    public void Detects_conditional_waits_blocking_task_combinators_and_duration_delays()
    {
        var hits = Violations("tests/Pal.Game.Tests/E2E/Example.cs", """
            class Example {
                void Run(System.Diagnostics.Process process, Task pending, Task<int> value, ValueTask<int>? optional, System.TimeSpan duration) {
                    process?.WaitForExit(); pending?.Wait(); value?.Wait(); _ = value?.Result;
                    _ = optional?.Result; pending?.GetAwaiter().GetResult();
                    Task.WaitAll(pending, value); _ = Task.WaitAny(pending, value);
                    var delay = Task.Delay(duration);
                }
            }
            """);
        Assert.Equal(new[] { "WaitForExit", "Wait", "Wait", "Result", "Result", "GetResult", "WaitAll", "WaitAny", "Delay" },
            hits.Select(hit => hit.Identifier.ValueText));
    }

    [Fact]
    public void Allows_bound_business_members_and_nonblocking_task_combinators()
    {
        Assert.Empty(Violations("tests/Pal.Game.Tests/Tests/Example.cs", """
            class Example {
                int Result => 1;
                void Wait() { }
                void WaitForExit() { }
                void WaitAll() { }
                void WaitAny() { }
                Task SimulateFrames(int count) => Task.CompletedTask;
                async Task Run(Example other, Task pending, System.TimeSpan duration) {
                    // runner.SimulateFrames(1); process?.WaitForExit();
                    _ = "pending?.Wait(); Task.WaitAll(pending); Task.Delay(duration)";
                    other?.Wait(); other?.WaitForExit(); _ = other?.Result;
                    other.WaitAll(); other.WaitAny();
                    await other.SimulateFrames(1);
                    System.Func<int, Task> simulate = other.SimulateFrames;
                    using var timeout = new CancellationTokenSource(duration);
                    await Task.WhenAll(pending).WaitAsync(timeout.Token);
                    await Task.WhenAny(pending).WaitAsync(duration);
                }
            }
            """));
    }

    [Fact]
    public void Allows_business_names_timeouts_and_real_signals()
    {
        Assert.Empty(Violations("tests/Pal.Game.Tests/Tests/Example.cs", """
            class Example {
                int Result => 1;
                void Wait() { }
                void Delay(int amount) { }
                async Task Run(Task pending, SceneTree tree) {
                    // Thread.Sleep(20);
                    _ = "runner.AwaitIdleFrame()";
                    this.Wait(); this.Delay(this.Result);
                    await pending.WaitAsync(System.TimeSpan.FromSeconds(1));
                    await tree.ToSignal(tree, SceneTree.SignalName.TreeChanged);
                }
            }
            """));
    }
}
