using System.Collections.Immutable;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using Xunit;

namespace Pal.Analyzers.Tests;

public sealed class PureDotNetBannedApiRegressionTests
{
    private const string BannedApiDiagnosticId = "RS0030";
    private const string DuplicateBannedApiDiagnosticId = "RS0031";

    private static readonly Lazy<ImmutableArray<DiagnosticAnalyzer>> BannedApiAnalyzers = new(LoadRealBannedApiAnalyzers);
    private static readonly Lazy<AdditionalText> PureDotNetSymbols = new(LoadRealPureDotNetSymbols);
    private static readonly MetadataReference[] PureDotNetMetadataReferences = BuildPureDotNetMetadataReferences();

    [Fact]
    public void Real_BannedApiAnalyzers_and_PureDotNet_symbol_table_load_cleanly()
    {
        ImmutableArray<DiagnosticAnalyzer> analyzers = BannedApiAnalyzers.Value;
        Assert.NotEmpty(analyzers);
        Assert.Contains(
            analyzers.SelectMany(a => a.SupportedDiagnostics),
            d => d.Id == BannedApiDiagnosticId);

        SourceText? text = PureDotNetSymbols.Value.GetText();
        Assert.NotNull(text);
        Assert.Contains("T:System.IO.File;", text.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Positive_pure_memory_and_benign_lexical_tokens_produce_zero_RS0030()
    {
        const string source = """"
            using System;
            using System.IO;
            using System.IO.Compression;
            using System.Text;

            namespace Pal.Core.Regression;

            /// <summary>
            /// Documentation mentions File.ReadAllText, Directory.GetCurrentDirectory,
            /// Path.GetTempPath, and ProcessStartInfo without invoking any banned API.
            /// </summary>
            public enum EntryKind
            {
                File,
                Directory,
                Process,
            }

            public sealed class PureMemorySample
            {
                // Comment mentions System.IO.File.Exists("x") and ProcessStartInfo.
                /* Block comment mentions Directory.CreateDirectory and [DllImport("x")]. */
                public string File { get; } = "File.ReadAllText(\"sample.bin\")";
                public string Directory { get; } = @"C:\fake\Directory.GetCurrentDirectory\Path.GetTempPath";
                public string RawSnippet { get; } = """
                    System.IO.File.ReadAllText("x");
                    System.IO.Directory.Exists("y");
                    System.Diagnostics.ProcessStartInfo;
                    """;

                public EntryKind Process(FileAttributes attributes)
                {
                    if ((attributes & FileAttributes.Directory) != 0)
                        return EntryKind.Directory;

                    string interpolated = $"File={File} Directory={Directory} Kind={EntryKind.Process} Attr={FileAttributes.Directory}";
                    byte[] payload = Encoding.UTF8.GetBytes(interpolated);

                    using var compressed = new MemoryStream();
                    using (var deflate = new ZLibStream(compressed, CompressionMode.Compress, leaveOpen: true))
                    using (var writer = new BinaryWriter(deflate, Encoding.UTF8, leaveOpen: true))
                    {
                        writer.Write(payload.Length);
                        writer.Write(payload);
                    }

                    compressed.Position = 0;
                    using var inflate = new ZLibStream(compressed, CompressionMode.Decompress, leaveOpen: true);
                    using var reader = new BinaryReader(inflate, Encoding.UTF8, leaveOpen: true);
                    int length = reader.ReadInt32();
                    byte[] roundTrip = reader.ReadBytes(length);
                    return roundTrip.Length > 0 ? EntryKind.File : EntryKind.Process;
                }
            }
            """";

        ImmutableArray<Diagnostic> diagnostics = await AnalyzeWithRealBannedApiAsync(source);

        Assert.DoesNotContain(diagnostics, d => d.Id == DuplicateBannedApiDiagnosticId);
        Assert.DoesNotContain(diagnostics, d => d.Id == BannedApiDiagnosticId);
    }

    [Theory]
    [InlineData("Direct File call")]
    [InlineData("Direct Directory call")]
    [InlineData("Direct Path.GetTempPath call")]
    [InlineData("Direct ProcessStartInfo construction")]
    [InlineData("Fully qualified System.IO.File call")]
    [InlineData("Type alias using F = System.IO.File")]
    [InlineData("Static import using static System.IO.File")]
    [InlineData("DllImport attribute shorthand")]
    [InlineData("LibraryImport attribute shorthand")]
    [InlineData("Method group reference")]
    [InlineData("Real call inside interpolated string")]
    public async Task Negative_real_banned_api_usages_trigger_RS0030(string caseName)
    {
        var (source, expectedSymbolFragment) = BannedApiViolationCases[caseName];
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeWithRealBannedApiAsync(source);

        Assert.DoesNotContain(diagnostics, d => d.Id == DuplicateBannedApiDiagnosticId);
        Diagnostic[] rs0030 = diagnostics.Where(d => d.Id == BannedApiDiagnosticId).ToArray();
        Assert.True(
            rs0030.Length >= 1,
            $"Case '{caseName}' expected at least one RS0030 diagnostic, but got none.");
        Assert.Contains(
            rs0030,
            d => d.GetMessage().Contains(expectedSymbolFragment, StringComparison.Ordinal));
    }

    private static readonly IReadOnlyDictionary<string, (string Source, string ExpectedSymbolFragment)> BannedApiViolationCases =
        new Dictionary<string, (string Source, string ExpectedSymbolFragment)>(StringComparer.Ordinal)
        {
            ["Direct File call"] = (
                """
                using System.IO;
                namespace Sample;
                public sealed class C
                {
                    public string Read() => File.ReadAllText("a.txt");
                }
                """,
                "File"
            ),
            ["Direct Directory call"] = (
                """
                using System.IO;
                namespace Sample;
                public sealed class C
                {
                    public string Cwd() => Directory.GetCurrentDirectory();
                }
                """,
                "Directory"
            ),
            ["Direct Path.GetTempPath call"] = (
                """
                using System.IO;
                namespace Sample;
                public sealed class C
                {
                    public string Temp() => Path.GetTempPath();
                }
                """,
                "GetTempPath"
            ),
            ["Direct ProcessStartInfo construction"] = (
                """
                using System.Diagnostics;
                namespace Sample;
                public sealed class C
                {
                    public ProcessStartInfo Create() => new ProcessStartInfo("cmd");
                }
                """,
                "ProcessStartInfo"
            ),
            ["Fully qualified System.IO.File call"] = (
                """
                namespace Sample;
                public sealed class C
                {
                    public string Read() => System.IO.File.ReadAllText("a.txt");
                }
                """,
                "File"
            ),
            ["Type alias using F = System.IO.File"] = (
                """
                using F = System.IO.File;
                namespace Sample;
                public sealed class C
                {
                    public string Read() => F.ReadAllText("a.txt");
                }
                """,
                "File"
            ),
            ["Static import using static System.IO.File"] = (
                """
                using static System.IO.File;
                namespace Sample;
                public sealed class C
                {
                    public string Read() => ReadAllText("a.txt");
                }
                """,
                "File"
            ),
            ["DllImport attribute shorthand"] = (
                """
                using System.Runtime.InteropServices;
                namespace Sample;
                public static class NativeBridge
                {
                    [DllImport("x")]
                    public static extern void Call();
                }
                """,
                "DllImportAttribute"
            ),
            ["LibraryImport attribute shorthand"] = (
                """
                using System.Runtime.InteropServices;
                namespace Sample;
                public static partial class NativeBridge
                {
                    [LibraryImport("x")]
                    private static partial void Call();
                    private static partial void Call() { }
                }
                """,
                "LibraryImportAttribute"
            ),
            ["Method group reference"] = (
                """
                using System;
                using System.IO;
                namespace Sample;
                public sealed class C
                {
                    public Func<string, string> CreateDelegate()
                    {
                        Func<string, string> f = File.ReadAllText;
                        return f;
                    }
                }
                """,
                "File"
            ),
            ["Real call inside interpolated string"] = (
                """
                using System.IO;
                namespace Sample;
                public sealed class C
                {
                    public string Check() => $"{File.Exists("a")}";
                }
                """,
                "File"
            ),
        };

    [Fact]
    public async Task Suppressing_RS0030_around_banned_call_in_pure_assembly_is_caught_by_PAL0017()
    {
        const string source = """
            using System.IO;
            namespace Sample;
            public sealed class C
            {
            #pragma warning disable RS0030
                public string Read() => File.ReadAllText("a.txt");
            #pragma warning restore RS0030
            }
            """;

        ImmutableArray<DiagnosticAnalyzer> combined = BannedApiAnalyzers.Value.Add(new PureBoundarySuppressionAnalyzer());
        ImmutableArray<Diagnostic> diagnostics = await AnalyzeWithAnalyzersAsync(source, combined);

        Assert.Single(diagnostics, d => d.Id == PureBoundarySuppressionAnalyzer.PureBoundarySuppressionForbiddenId);
    }

    private static Task<ImmutableArray<Diagnostic>> AnalyzeWithRealBannedApiAsync(string source) =>
        AnalyzeWithAnalyzersAsync(source, BannedApiAnalyzers.Value);

    private static async Task<ImmutableArray<Diagnostic>> AnalyzeWithAnalyzersAsync(
        string source,
        ImmutableArray<DiagnosticAnalyzer> analyzers)
    {
        SyntaxTree tree = CSharpSyntaxTree.ParseText(source);
        CSharpCompilation compilation = CSharpCompilation.Create(
            "Pal.Core",
            [tree],
            PureDotNetMetadataReferences,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        Diagnostic[] compilerErrors = compilation
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .ToArray();
        Assert.Empty(compilerErrors);

        var options = new AnalyzerOptions(ImmutableArray.Create(PureDotNetSymbols.Value));
        CompilationWithAnalyzers withAnalyzers = compilation.WithAnalyzers(analyzers, options);
        return await withAnalyzers.GetAnalyzerDiagnosticsAsync();
    }

    private static ImmutableArray<DiagnosticAnalyzer> LoadRealBannedApiAnalyzers()
    {
        string baseDir = AppContext.BaseDirectory;
        string corePath = Path.Combine(baseDir, "Microsoft.CodeAnalysis.BannedApiAnalyzers.dll");
        string csharpPath = Path.Combine(baseDir, "Microsoft.CodeAnalysis.CSharp.BannedApiAnalyzers.dll");

        Assert.True(File.Exists(corePath), $"Missing BannedApiAnalyzers core assembly at '{corePath}'.");
        Assert.True(File.Exists(csharpPath), $"Missing BannedApiAnalyzers C# assembly at '{csharpPath}'.");

        _ = AssemblyLoadContext.Default.LoadFromAssemblyPath(corePath);
        Assembly csharpAssembly = AssemblyLoadContext.Default.LoadFromAssemblyPath(csharpPath);

        ImmutableArray<DiagnosticAnalyzer> analyzers = csharpAssembly
            .GetTypes()
            .Where(t => !t.IsAbstract && typeof(DiagnosticAnalyzer).IsAssignableFrom(t))
            .Select(t => (DiagnosticAnalyzer)Activator.CreateInstance(t)!)
            .ToImmutableArray();

        return analyzers;
    }

    private static AdditionalText LoadRealPureDotNetSymbols()
    {
        string path = Path.Combine(AppContext.BaseDirectory, "BannedSymbols.PureDotNet.txt");
        Assert.True(File.Exists(path), $"Missing BannedSymbols.PureDotNet.txt at '{path}'.");
        string content = File.ReadAllText(path, Encoding.UTF8);
        return new InMemoryAdditionalText(path, content);
    }

    private static MetadataReference[] BuildPureDotNetMetadataReferences()
    {
        Assembly[] assemblies =
        [
            typeof(object).Assembly,
            Assembly.Load("System.Runtime"),
            typeof(File).Assembly,
            typeof(ZLibStream).Assembly,
            typeof(System.Diagnostics.ProcessStartInfo).Assembly,
            typeof(DllImportAttribute).Assembly,
            typeof(LibraryImportAttribute).Assembly,
        ];

        return assemblies
            .Select(a => a.Location)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(location => (MetadataReference)MetadataReference.CreateFromFile(location))
            .ToArray();
    }

    private sealed class InMemoryAdditionalText(string path, string content) : AdditionalText
    {
        private readonly SourceText _text = SourceText.From(content, Encoding.UTF8);

        public override string Path { get; } = path;

        public override SourceText GetText(CancellationToken cancellationToken = default) => _text;
    }
}
