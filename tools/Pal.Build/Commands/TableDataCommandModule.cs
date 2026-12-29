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
            (ctx, token) => TableDataPipeline.GenerateAsync(ctx.RepoRoot, output: ctx.Io.StdOut, pathRedactor: ctx.Io.PathRedactor, cancellationToken: token),
            ct));
        tableDataCommand.Subcommands.Add(genCommand);

        var checkCommand = new Command("check", "Verify double-run Luban determinism and zero drift against committed outputs.");
        checkCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "tabledata check",
            (ctx, token) => TableDataPipeline.CheckAsync(ctx.RepoRoot, output: ctx.Io.StdOut, pathRedactor: ctx.Io.PathRedactor, cancellationToken: token),
            ct));
        tableDataCommand.Subcommands.Add(checkCommand);

        var fileArgument = new Argument<string>("file")
        {
            Description = "Path to the .xlsx workbook to convert into deterministic diff text.",
        };
        var textConvCommand = new Command("textconv", "Convert an .xlsx workbook to deterministic UTF-8 LF diff text on stdout.");
        textConvCommand.Arguments.Add(fileArgument);
        // textconv intentionally bypasses PalCommandExecutor to preserve Git diff filter stdout purity
        // and avoid writing .artifacts/ run summaries for arbitrary out-of-repo temporary blobs.
        textConvCommand.SetAction((parseResult, _) =>
        {
            var filePath = parseResult.GetValue(fileArgument);
            return Task.FromResult(RunTextConv(filePath, executor.Io));
        });
        tableDataCommand.Subcommands.Add(textConvCommand);

        var setupGitDiffCommand = new Command(
            "setup-git-diff",
            "Configure local repository Git diff.xlsx.textconv and cachetextconv using prebuilt Pal.Build.");
        setupGitDiffCommand.SetAction((parseResult, ct) => executor.ExecuteAsync(
            parseResult,
            "tabledata setup-git-diff",
            (ctx, token) => TableDataGitDiffSetup.SetupAsync(ctx.RepoRoot, output: ctx.Io.StdOut, pathRedactor: ctx.Io.PathRedactor, cancellationToken: token),
            ct));
        tableDataCommand.Subcommands.Add(setupGitDiffCommand);

        rootCommand.Subcommands.Add(tableDataCommand);
    }

    private static int RunTextConv(string? filePath, Core.PalCliIo io)
    {
        try
        {
            var rendered = XlsxTextConv.ConvertFile(filePath ?? string.Empty);
            io.StdOut.Write(rendered);
            return 0;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            io.StdErr.WriteLine($"tabledata textconv failed: {io.PathRedactor.RedactText(ex.Message)}");
            return 1;
        }
        catch (Exception ex)
        {
            io.StdErr.WriteLine($"tabledata textconv failed ({ex.GetType().Name}): {io.PathRedactor.RedactText(ex.Message)}");
            return 1;
        }
    }
}
