using System.CommandLine;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Pal.Build.Cli;

namespace Pal.Build.Commands;

internal static class CiRecoveryCommand
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() },
    };

    internal static void Register(Command ci, PalCommandExecutor executor)
    {
        var affected = new Option<string[]>("--affected")
        {
            Description = "Exact business module ID (repeatable).",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        var incidents = new Option<string[]>("--incident")
        {
            Description = "issue:run:attempt:sha:failure:cause[:Module,Module]; use Shadow:SelectionMiss:Module or Shadow:SharedMechanism instead of a main failure (repeatable; restrictions only).",
            Arity = ArgumentArity.OneOrMore,
            AllowMultipleArgumentsPerToken = true,
        };
        var command = new Command("recovery", "Preview CI restrictions only. Cannot authorize a merge, restore selection or certify a run.");
        command.Options.Add(affected);
        command.Options.Add(incidents);
        command.SetAction((result, ct) => executor.ExecuteAsync(result, "ci recovery", (context, token) =>
        {
            token.ThrowIfCancellationRequested();
            var modules = result.GetValue(affected) ?? [];
            var observations = (result.GetValue(incidents) ?? []).Select(ParseIncident).ToArray();
            var decision = CiRecoveryPolicy.Evaluate(modules, observations);
            var preview = JsonSerializer.SerializeToElement(new { mode = "preview", affected = modules, incidents = observations, decision }, Json);
            context.Steps.Add(preview);
            context.Io.StdOut.WriteLine(preview.GetRawText());
            if (decision.Merge == MergeRestriction.Blocked)
                throw new InvalidOperationException("Incremental verification disabled globally; independent L3 proof required.");
            if (decision.Merge == MergeRestriction.RecoveryOnly)
                throw new InvalidOperationException("Ordinary merges suspended for the supplied incidents; explicit recovery authorization required.");
            context.SuccessStatus = "preview";
            return Task.CompletedTask;
        }, ct, defaultOutRelativePath: $".artifacts/ci-recovery/{Guid.NewGuid():N}", freshOutputRoot: ".artifacts/ci-recovery"));
        ci.Subcommands.Add(command);
    }

    private static CiIncident ParseIncident(string value)
    {
        var parts = value.Split(':');
        if (parts.Length is not (6 or 7) || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var issue) ||
            !long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var run) ||
            !int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var attempt) ||
            !Enum.TryParse<IncidentCause>(parts[5], out var cause) || cause.ToString() != parts[5])
            throw new InvalidOperationException("Invalid incident; expected issue:run:attempt:sha:failure:cause[:Module,Module].");
        var id = new IncidentId(issue, new(parts[3], run, attempt));
        string[] modules = parts.Length == 7 ? parts[6].Split(',') : [];
        if (parts[4] == "Shadow") return new(id, null, cause, modules, IncidentOrigin.Shadow);
        if (!Enum.TryParse<MainFailure>(parts[4], out var failure) || failure.ToString() != parts[4])
            throw new InvalidOperationException("Invalid main failure.");
        return new(id, failure, cause, modules);
    }
}
