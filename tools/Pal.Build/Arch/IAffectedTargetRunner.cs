using Pal.Build.Cli;
using Pal.Build.Commands;
using Pal.Build.Core;

namespace Pal.Build.Arch;

public sealed record AffectedExecutionOptions(
    bool Coverage,
    string? Filter,
    bool IncludeRealAssets,
    string? GodotPath);

/// <summary>
/// Clean seam for executing selected affected test targets.
/// Ticket #485 plugs in full orchestrated unit/integration/game/full execution here.
/// </summary>
public interface IAffectedTargetRunner
{
    Task ExecuteAsync(
        PalCommandContext context,
        AffectedSelectionResult selection,
        AffectedExecutionOptions options,
        CancellationToken cancellationToken = default);
}

public sealed class DefaultAffectedTargetRunner : IAffectedTargetRunner
{
    public async Task ExecuteAsync(
        PalCommandContext context,
        AffectedSelectionResult selection,
        AffectedExecutionOptions options,
        CancellationToken cancellationToken = default)
    {
        var targets = selection.Targets;
        var needsGodotLint = !string.Equals(selection.Mode, "full", StringComparison.OrdinalIgnoreCase) &&
                             (targets.Contains("prepare", StringComparer.OrdinalIgnoreCase) ||
                              targets.Any(t => t.StartsWith("game:", StringComparison.OrdinalIgnoreCase)));
        if (needsGodotLint)
        {
            await LintCommandModule.RunResourceLintAsync(context.RepoRoot, "Debug", cancellationToken).ConfigureAwait(false);
        }

        if (string.Equals(selection.Mode, "full", StringComparison.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Build.Tests/Pal.Build.Tests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", isUnit: false, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", isUnit: false, options, cancellationToken).ConfigureAwait(false);
            throw new InvalidOperationException("Full test orchestration (prepare + game) is not yet wired; use --explain or run individual targets.");
        }

        if (targets.Contains("core-unit", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Core.UnitTests/Pal.Core.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Analyzers.Tests/Pal.Analyzers.Tests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Build.Tests/Pal.Build.Tests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("gas-unit", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Gameplay.GAS.UnitTests/Pal.Gameplay.GAS.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("extract-unit", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Extract.UnitTests/Pal.Extract.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("solver-unit", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.BattleSolver.UnitTests/Pal.BattleSolver.UnitTests.csproj", isUnit: true, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("solver-integration", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.BattleSolver.IntegrationTests/Pal.BattleSolver.IntegrationTests.csproj", isUnit: false, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("extract-integration", StringComparer.OrdinalIgnoreCase))
        {
            await RunPureDotNetTargetAsync(context.RepoRoot, "tests/Pal.Extract.IntegrationTests/Pal.Extract.IntegrationTests.csproj", isUnit: false, options, cancellationToken).ConfigureAwait(false);
        }

        if (targets.Contains("prepare", StringComparer.OrdinalIgnoreCase) ||
            targets.Any(t => t.StartsWith("game:", StringComparison.OrdinalIgnoreCase)))
        {
            throw new InvalidOperationException("Godot target execution (prepare / game:*) is not yet wired; use --explain or wait for test orchestration (#485).");
        }
    }

    private static async Task RunPureDotNetTargetAsync(
        string repoRoot,
        string relativeProjectPath,
        bool isUnit,
        AffectedExecutionOptions options,
        CancellationToken cancellationToken)
    {
        var projectFull = Path.Combine(repoRoot, relativeProjectPath.Replace('/', Path.DirectorySeparatorChar));
        var args = new List<string> { "test", projectFull, "--configuration", "Debug", "--nologo", "-v", "minimal" };
        if (isUnit)
        {
            args.Add("--settings");
            args.Add(Path.Combine(repoRoot, "tests", "unit.runsettings"));
        }

        if (options.Coverage)
        {
            args.Add("--collect:XPlat Code Coverage");
        }

        if (!string.IsNullOrWhiteSpace(options.Filter))
        {
            args.Add("--filter");
            args.Add(options.Filter);
        }

        var exitCode = await ProcessRunner.RunStreamingAsync("dotnet", args, repoRoot, cancellationToken).ConfigureAwait(false);
        if (exitCode != 0)
        {
            throw new InvalidOperationException($"Test target '{relativeProjectPath}' failed (exit {exitCode}).");
        }
    }
}
