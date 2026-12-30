using Yarn;
using Yarn.Compiler;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory multi-document Yarn Spinner 3 batch compiler, metadata exporter,
/// and two-layer offline static validator (zero disk I/O).
/// </summary>
public static class NarrativeCompiler
{
    public static NarrativeCompilationResult Compile(IEnumerable<NarrativeSourceDocument> documents) =>
        CompileCore(documents, schema: null, referenceCatalog: null);

    public static NarrativeCompilationResult Compile(
        IEnumerable<NarrativeSourceDocument> documents,
        NarrativeSchemaRegistry schema,
        IReferenceCatalog? referenceCatalog = null)
    {
        ArgumentNullException.ThrowIfNull(schema);
        return CompileCore(documents, schema, referenceCatalog);
    }

    private static NarrativeCompilationResult CompileCore(
        IEnumerable<NarrativeSourceDocument> documents,
        NarrativeSchemaRegistry? schema,
        IReferenceCatalog? referenceCatalog)
    {
        ArgumentNullException.ThrowIfNull(documents);

        var docList = new List<NarrativeSourceDocument>();
        var seenNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var doc in documents)
        {
            ArgumentNullException.ThrowIfNull(doc);
            if (!seenNames.Add(doc.DocumentName))
            {
                throw new ArgumentException($"Duplicate source document name '{doc.DocumentName}'.", nameof(documents));
            }

            docList.Add(doc);
        }

        if (docList.Count == 0)
        {
            throw new ArgumentException("At least one source document is required.", nameof(documents));
        }

        var inputs = docList
            .Select(static d => (ISourceInput)new CompilationJob.Raw
            {
                Name = d.DocumentName,
                Source = d.Content,
            })
            .ToArray();

        var externalDeclarations = schema is null ? null : BuildYarnDeclarations(schema);
        var job = CompilationJob.CreateFromInputs(inputs, externalDeclarations);
        var yarnResult = Compiler.Compile(job);

        var diagnostics = MapDiagnostics(yarnResult.Diagnostics, schema);
        var (nodes, validationDiagnostics) = NarrativeStaticValidator.ValidateAndExtract(
            yarnResult,
            schema,
            referenceCatalog);

        diagnostics.AddRange(validationDiagnostics);

        if (yarnResult.ContainsErrors
            || yarnResult.Program is null
            || diagnostics.Any(static d => d.Severity == NarrativeDiagnosticSeverity.Error))
        {
            return new NarrativeCompilationResult(bundle: null, diagnostics);
        }

        var stringTable = MapStringTable(yarnResult.StringTable);
        var bundle = new CompiledNarrativeBundle(
            yarnResult.Program,
            docList.Select(static d => d.DocumentName),
            nodes,
            stringTable,
            schema);

        return new NarrativeCompilationResult(bundle, diagnostics);
    }

    private static List<Declaration> BuildYarnDeclarations(NarrativeSchemaRegistry schema)
    {
        var declarations = new List<Declaration>(schema.Queries.Count + schema.DynamicBindings.Count);

        foreach (var query in schema.Queries.Values)
        {
            var fnBuilder = new FunctionTypeBuilder()
                .WithReturnType(ToYarnType(query.ReturnType));

            foreach (var param in query.Parameters)
            {
                fnBuilder = fnBuilder.WithParameter(ToYarnType(param.Type));
            }

            var decl = new DeclarationBuilder()
                .WithName(query.Name)
                .WithType(fnBuilder.FunctionType)
                .Declaration;

            declarations.Add(decl);
        }

        foreach (var binding in schema.DynamicBindings.Values)
        {
            var yarnType = ToYarnType(binding.ValueType);
            var defaultValue = GetDefaultYarnValue(binding.ValueType);
            var decl = Declaration.CreateVariable(
                binding.VariableName,
                yarnType,
                defaultValue,
                $"Runtime-resolved dynamic binding ({binding.ValueType})");

            declarations.Add(decl);
        }

        return declarations;
    }

    private static IType ToYarnType(NarrativeScalarType scalarType) => scalarType switch
    {
        NarrativeScalarType.Bool => Types.Boolean,
        NarrativeScalarType.Int => Types.Number,
        NarrativeScalarType.Float => Types.Number,
        NarrativeScalarType.String => Types.String,
        _ => Types.Any,
    };

    private static IType ToYarnType(NarrativeValueType valueType) =>
        valueType.IsReferenceDomain
            ? Types.String
            : ToYarnType(valueType.ScalarType ?? NarrativeScalarType.String);

    private static IConvertible GetDefaultYarnValue(NarrativeValueType valueType)
    {
        if (valueType.IsReferenceDomain)
        {
            return string.Empty;
        }

        return valueType.ScalarType switch
        {
            NarrativeScalarType.Bool => false,
            NarrativeScalarType.Int => 0f,
            NarrativeScalarType.Float => 0f,
            _ => string.Empty,
        };
    }

    private static List<NarrativeDiagnostic> MapDiagnostics(
        IEnumerable<Diagnostic>? yarnDiagnostics,
        NarrativeSchemaRegistry? schema)
    {
        var mapped = new List<NarrativeDiagnostic>();
        if (yarnDiagnostics is null)
        {
            return mapped;
        }

        foreach (var diag in yarnDiagnostics)
        {
            if (diag is null)
            {
                continue;
            }

            var code = string.IsNullOrWhiteSpace(diag.Code) ? NarrativeDiagnosticCodes.YarnDiagnosticFallback : diag.Code.Trim();
            var severity = diag.Severity switch
            {
                Diagnostic.DiagnosticSeverity.Error => NarrativeDiagnosticSeverity.Error,
                Diagnostic.DiagnosticSeverity.Warning => NarrativeDiagnosticSeverity.Warning,
                _ => NarrativeDiagnosticSeverity.Info,
            };

            // Yarn Spinner 3 emits YS0012 (jump/detour to undefined node) as a Warning by default;
            // Narrative Kernel treats broken node jumps as hard compilation errors so invalid bundles are never emitted.
            if (string.Equals(code, "YS0012", StringComparison.OrdinalIgnoreCase))
            {
                severity = NarrativeDiagnosticSeverity.Error;
            }

            var documentName = diag.FileName ?? string.Empty;

            // Yarn Spinner 3 emits Info YS0010 ("Variable '$x' is declared but never used") for external
            // schema-registered dynamic bindings that are unused in Yarn expressions within a given batch.
            if (schema is not null
                && severity == NarrativeDiagnosticSeverity.Info
                && string.Equals(code, "YS0010", StringComparison.OrdinalIgnoreCase)
                && string.Equals(documentName, "(External)", StringComparison.Ordinal))
            {
                continue;
            }

            var message = string.IsNullOrWhiteSpace(diag.Message) ? "Yarn compilation diagnostic." : diag.Message.Trim();

            // Yarn.Compiler.Range uses 0-based LSP-style Position (Line, Character); normalize to 1-based when non-negative.
            var line = diag.Range is not null && diag.Range.Start.Line >= 0
                ? diag.Range.Start.Line + 1
                : 0;
            var column = diag.Range is not null && diag.Range.Start.Character >= 0
                ? diag.Range.Start.Character + 1
                : 0;

            mapped.Add(new NarrativeDiagnostic(severity, code, message, documentName, line, column));
        }

        return mapped;
    }

    private static Dictionary<string, NarrativeStringEntry> MapStringTable(IDictionary<string, StringInfo>? yarnStringTable)
    {
        var mapped = new Dictionary<string, NarrativeStringEntry>(StringComparer.Ordinal);
        if (yarnStringTable is null)
        {
            return mapped;
        }

        foreach (var (lineId, info) in yarnStringTable)
        {
            if (string.IsNullOrWhiteSpace(lineId))
            {
                continue;
            }

            mapped[lineId] = new NarrativeStringEntry(
                lineId: lineId,
                text: info.text ?? string.Empty,
                nodeTitle: info.nodeName ?? string.Empty,
                documentName: info.fileName ?? string.Empty,
                line: Math.Max(0, info.lineNumber),
                isImplicitTag: info.isImplicitTag,
                metadata: info.metadata,
                shadowLineId: info.shadowLineID);
        }

        return mapped;
    }
}
