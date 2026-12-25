using Microsoft.Extensions.Logging;
using Pal.Build.Core;
using Pal.Core.Logging;

namespace Pal.Build.Arch;

public static class ArchCheckOrchestrator
{
    public static async Task RunAsync(
        string repositoryRoot,
        TextWriter? output = null,
        CancellationToken cancellationToken = default,
        ILoggerFactory? loggerFactory = null,
        LogPathRedactor? pathRedactor = null)
    {
        var writer = output ?? TextWriter.Null;
        var root = Path.GetFullPath(repositoryRoot);

        writer.WriteLine("==> [check-arch 1/5] Project guardrails");
        ProjectGuardrailChecker.Verify(root, output: writer);

        writer.WriteLine("==> [check-arch 2/5] Repo hygiene (--all-docs)");
        await RepoHygieneChecker.VerifyAsync(root, allDocs: true, output: writer, cancellationToken: cancellationToken).ConfigureAwait(false);

        writer.WriteLine("==> [check-arch 3/5] Affected map self-check");
        var mapRes = await AffectedSelector.CheckMapIntegrityAsync(root, AffectedSelector.DefaultMapPath, cancellationToken).ConfigureAwait(false);
        if (!mapRes.Passed)
        {
            throw new InvalidOperationException($"check-arch failed at affected-map self-check: {string.Join("; ", mapRes.Errors)}");
        }

        writer.WriteLine($"PASS map self-check: {mapRes.CheckedProjects} solution projects verified.");

        writer.WriteLine("==> [check-arch 4/5] Capability ledger zero-drift");
        await CapabilityLedgerChecker.VerifyOrUpdateAsync(
            root,
            update: false,
            ledgerPath: null,
            output: writer,
            cancellationToken: cancellationToken,
            logger: loggerFactory?.CreateLogger(typeof(CapabilityLedgerChecker).FullName!),
            pathRedactor: pathRedactor).ConfigureAwait(false);

        writer.WriteLine("==> [check-arch 5/5] Compile-time guardrails tests & build (RS0030 + PAL0001~PAL0017)");
        var analyzerTests = Path.Combine(root, "tests", "Pal.Analyzers.Tests", "Pal.Analyzers.Tests.csproj");
        var testExit = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["test", analyzerTests, "--configuration", "Debug", "--nologo", "-v", "minimal"],
            root,
            cancellationToken).ConfigureAwait(false);
        if (testExit != 0)
        {
            throw new InvalidOperationException($"check-arch failed at Pal.Analyzers.Tests (exit {testExit}).");
        }

        var sln = Path.Combine(root, "GodotPal.sln");
        var buildExit = await ProcessRunner.RunStreamingAsync(
            "dotnet",
            ["build", sln, "--configuration", "Debug", "--nologo", "-v", "minimal"],
            root,
            cancellationToken).ConfigureAwait(false);
        if (buildExit != 0)
        {
            throw new InvalidOperationException($"check-arch failed at dotnet build GodotPal.sln (exit {buildExit}).");
        }

        writer.WriteLine("PASS check-arch: project-guardrails, repo-hygiene (--all-docs), map, capability-ledger, and compile-time guardrails all passed.");
    }
}
