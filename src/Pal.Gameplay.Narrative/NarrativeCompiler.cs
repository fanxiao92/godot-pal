using Antlr4.Runtime.Tree;
using Yarn.Compiler;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Pure in-memory multi-document Yarn Spinner 3 batch compiler and metadata exporter (zero disk I/O).
/// </summary>
public static class NarrativeCompiler
{
    public static NarrativeCompilationResult Compile(IEnumerable<NarrativeSourceDocument> documents)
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

        var job = CompilationJob.CreateFromInputs(inputs);
        var yarnResult = Compiler.Compile(job);

        var diagnostics = MapDiagnostics(yarnResult.Diagnostics);
        if (yarnResult.ContainsErrors || yarnResult.Program is null || diagnostics.Any(static d => d.Severity == NarrativeDiagnosticSeverity.Error))
        {
            return new NarrativeCompilationResult(bundle: null, diagnostics);
        }

        var nodes = ExtractNodeMetadata(yarnResult);
        var stringTable = MapStringTable(yarnResult.StringTable);
        var bundle = new CompiledNarrativeBundle(
            yarnResult.Program,
            docList.Select(static d => d.DocumentName),
            nodes,
            stringTable);

        return new NarrativeCompilationResult(bundle, diagnostics);
    }

    private static List<NarrativeDiagnostic> MapDiagnostics(IEnumerable<Diagnostic>? yarnDiagnostics)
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

            var code = string.IsNullOrWhiteSpace(diag.Code) ? "YARN" : diag.Code.Trim();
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

            var message = string.IsNullOrWhiteSpace(diag.Message) ? "Yarn compilation diagnostic." : diag.Message.Trim();
            var documentName = diag.FileName ?? string.Empty;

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

    private static List<NarrativeNodeMetadata> ExtractNodeMetadata(CompilationResult yarnResult)
    {
        var nodes = new List<NarrativeNodeMetadata>();
        if (yarnResult.ParseResults is null)
        {
            return nodes;
        }

        var metadataByTitle = new Dictionary<string, NodeMetadata>(StringComparer.Ordinal);
        if (yarnResult.NodeMetadata is not null)
        {
            foreach (var meta in yarnResult.NodeMetadata)
            {
                if (!string.IsNullOrWhiteSpace(meta.Title))
                {
                    metadataByTitle[meta.Title] = meta;
                }
            }
        }

        foreach (var parseResult in yarnResult.ParseResults)
        {
            if (parseResult.Tree is not YarnSpinnerParser.DialogueContext dialogueContext)
            {
                continue;
            }

            var documentName = parseResult.Name ?? string.Empty;
            var nodeContexts = dialogueContext.node();
            if (nodeContexts is null)
            {
                continue;
            }

            foreach (var nodeCtx in nodeContexts)
            {
                var headerEntries = new List<KeyValuePair<string, string>>();
                var tags = new List<string>();
                var seenTags = new HashSet<string>(StringComparer.Ordinal);

                var titleHeader = nodeCtx.title_header()?.FirstOrDefault();
                var titleFromHeader = titleHeader?.title?.Text?.Trim();
                var title = !string.IsNullOrWhiteSpace(nodeCtx.NodeTitle)
                    ? nodeCtx.NodeTitle.Trim()
                    : titleFromHeader ?? string.Empty;

                if (titleHeader is not null && !string.IsNullOrWhiteSpace(title))
                {
                    headerEntries.Add(new KeyValuePair<string, string>("title", title));
                }

                var headers = nodeCtx.header();
                if (headers is not null)
                {
                    foreach (var header in headers)
                    {
                        var key = header.header_key?.Text?.Trim();
                        if (string.IsNullOrEmpty(key))
                        {
                            continue;
                        }

                        var value = header.header_value?.Text?.Trim() ?? string.Empty;
                        headerEntries.Add(new KeyValuePair<string, string>(key, value));

                        if (string.Equals(key, "tags", StringComparison.Ordinal))
                        {
                            foreach (var tag in value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                            {
                                if (seenTags.Add(tag))
                                {
                                    tags.Add(tag);
                                }
                            }
                        }
                    }
                }

                var whenHeaders = nodeCtx.when_header();
                if (whenHeaders is not null)
                {
                    foreach (var whenHeader in whenHeaders)
                    {
                        var rawWhen = whenHeader.GetText().Trim();
                        var colonIndex = rawWhen.IndexOf(':');
                        var whenValue = colonIndex >= 0 ? rawWhen[(colonIndex + 1)..].Trim() : rawWhen;
                        headerEntries.Add(new KeyValuePair<string, string>("when", whenValue));
                    }
                }

                var commands = new List<NarrativeCommandInvocation>();
                var jumpTargets = new List<string>();
                var seenJumps = new HashSet<string>(StringComparer.Ordinal);

                var body = nodeCtx.body();
                if (body is not null)
                {
                    foreach (var treeNode in EnumerateParseTree(body))
                    {
                        switch (treeNode)
                        {
                            case YarnSpinnerParser.Command_statementContext cmdCtx:
                            {
                                var rawText = cmdCtx.command_formatted_text()?.GetText()?.Trim() ?? string.Empty;
                                var commandName = ExtractCommandName(rawText);
                                var cmdLine = cmdCtx.Start?.Line ?? 0;
                                var cmdColumn = cmdCtx.Start is not null ? cmdCtx.Start.Column + 1 : 0;
                                var cmdTags = cmdCtx.hashtag()?
                                    .Select(static h => h.text?.Text?.Trim())
                                    .Where(static t => !string.IsNullOrWhiteSpace(t))
                                    .Select(static t => t!.TrimStart('#'))
                                    .ToArray();

                                if (cmdLine >= 1 && cmdColumn >= 1)
                                {
                                    commands.Add(new NarrativeCommandInvocation(
                                        commandName,
                                        rawText,
                                        documentName,
                                        cmdLine,
                                        cmdColumn,
                                        cmdTags));
                                }

                                break;
                            }

                            case YarnSpinnerParser.JumpToNodeNameContext jumpCtx:
                            {
                                var dest = jumpCtx.destination?.Text?.Trim();
                                if (!string.IsNullOrEmpty(dest) && seenJumps.Add(dest))
                                {
                                    jumpTargets.Add(dest);
                                }

                                break;
                            }

                            case YarnSpinnerParser.DetourToNodeNameContext detourCtx:
                            {
                                var dest = detourCtx.destination?.Text?.Trim();
                                if (!string.IsNullOrEmpty(dest) && seenJumps.Add(dest))
                                {
                                    jumpTargets.Add(dest);
                                }

                                break;
                            }
                        }
                    }
                }

                var titleLine = titleHeader?.Start?.Line ?? nodeCtx.Start?.Line ?? 0;
                var headerStartLine = nodeCtx.Start?.Line ?? 0;
                var bodyStartLine = body?.Start?.Line ?? 0;
                var bodyEndLine = body?.Stop?.Line ?? nodeCtx.Stop?.Line ?? 0;

                if (!string.IsNullOrEmpty(title) && metadataByTitle.TryGetValue(title, out var yarnMeta))
                {
                    if (yarnMeta.Tags is not null)
                    {
                        foreach (var tag in yarnMeta.Tags)
                        {
                            var trimmed = tag?.Trim();
                            if (!string.IsNullOrEmpty(trimmed) && seenTags.Add(trimmed))
                            {
                                tags.Add(trimmed);
                            }
                        }
                    }

                    if (yarnMeta.Jumps is not null)
                    {
                        foreach (var jump in yarnMeta.Jumps)
                        {
                            var dest = jump.DestinationTitle?.Trim();
                            if (!string.IsNullOrEmpty(dest) && seenJumps.Add(dest))
                            {
                                jumpTargets.Add(dest);
                            }
                        }
                    }
                }

                if (!string.IsNullOrEmpty(title))
                {
                    nodes.Add(new NarrativeNodeMetadata(
                        title: title,
                        documentName: documentName,
                        titleLine: titleLine,
                        headerStartLine: headerStartLine,
                        bodyStartLine: bodyStartLine,
                        bodyEndLine: bodyEndLine,
                        headerEntries: headerEntries,
                        tags: tags,
                        commands: commands,
                        jumpTargets: jumpTargets));
                }
            }
        }

        return nodes;
    }

    private static IEnumerable<IParseTree> EnumerateParseTree(IParseTree root)
    {
        var stack = new Stack<IParseTree>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            var current = stack.Pop();
            yield return current;

            for (var i = current.ChildCount - 1; i >= 0; i--)
            {
                stack.Push(current.GetChild(i));
            }
        }
    }

    private static string ExtractCommandName(string rawText)
    {
        if (string.IsNullOrWhiteSpace(rawText))
        {
            return string.Empty;
        }

        var trimmed = rawText.Trim();
        var end = 0;
        while (end < trimmed.Length && !char.IsWhiteSpace(trimmed[end]) && trimmed[end] != '{')
        {
            end++;
        }

        return trimmed[..end];
    }
}
