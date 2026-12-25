using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Pal.Analyzers.Tests;

internal static class AnalyzerTestHarness
{
    private static readonly MetadataReference[] DefaultReferences =
    [
        MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(System.Runtime.CompilerServices.InternalsVisibleToAttribute).Assembly.Location),
        MetadataReference.CreateFromFile(typeof(System.Diagnostics.Process).Assembly.Location),
    ];

    public static Task<ImmutableArray<Diagnostic>> AnalyzeAsync<TAnalyzer>(string assemblyName, params string[] sources)
        where TAnalyzer : DiagnosticAnalyzer, new() =>
        AnalyzeAsync(assemblyName, ImmutableArray.Create<DiagnosticAnalyzer>(new TAnalyzer()), sources);

    public static async Task<ImmutableArray<Diagnostic>> AnalyzeAsync(
        string assemblyName,
        ImmutableArray<DiagnosticAnalyzer> analyzers,
        params string[] sources)
    {
        SyntaxTree[] trees = sources.Select(s => CSharpSyntaxTree.ParseText(s)).ToArray();
        CSharpCompilation compilation = CSharpCompilation.Create(
            assemblyName,
            trees,
            DefaultReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(analyzers);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }
}
