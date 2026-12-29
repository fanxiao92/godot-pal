using System.CommandLine;
using Pal.Build.Cli;
using Pal.Build.TableData;

namespace Pal.Build.Commands;

internal sealed class TableDataCommandModule : IPalCommandModule
{
    public void Register(RootCommand rootCommand, PalGlobalOptions globalOptions, PalCommandExecutor executor)
    {
        var tableDataCommand = new Command("tabledata", "Luban TableData generation and determinism verification commands.");

        var genCommand = new Command("gen", "Generate strongly typed C# code and exported JSON tables using vendored Luban.");
        genCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "tabledata gen",
            (ctx, token) => TableDataPipeline.GenerateAsync(ctx.RepoRoot, output: ctx.Io.StdOut, cancellationToken: token),
            ct));
        tableDataCommand.Subcommands.Add(genCommand);

        var checkCommand = new Command("check", "Verify double-run Luban determinism and zero drift against committed outputs.");
        checkCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "tabledata check",
            (ctx, token) => TableDataPipeline.CheckAsync(ctx.RepoRoot, output: ctx.Io.StdOut, cancellationToken: token),
            ct));
        tableDataCommand.Subcommands.Add(checkCommand);

        rootCommand.Subcommands.Add(tableDataCommand);
    }
}
