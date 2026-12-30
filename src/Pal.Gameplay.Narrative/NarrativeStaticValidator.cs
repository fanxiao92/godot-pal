using System.Globalization;
using Antlr4.Runtime.Tree;
using Yarn;
using Yarn.Compiler;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Single-pass exhaustive two-layer static validator operating over Yarn Spinner 3 parse trees.
/// Collects all project-level contract diagnostics without stopping on the first error.
/// </summary>
internal static class NarrativeStaticValidator
{
    private readonly record struct NodeValidationContext(
        string NodeTitle,
        string DocumentName,
        NarrativeContextId? NodeContext,
        Dictionary<string, string> NodeHeaders,
        NarrativeSchemaRegistry? Schema,
        IReferenceCatalog? ReferenceCatalog,
        Dictionary<string, NarrativeValueType> ScriptVariables,
        List<NarrativeDiagnostic> Diagnostics);

    private static readonly HashSet<string> EngineBuiltInFunctions = new(StringComparer.Ordinal)
    {
        StandardLibrary.EngineProvidedFunctionNames.Visited,
        StandardLibrary.EngineProvidedFunctionNames.VisitedCount,
        "has_any_content",
    };

    public static (List<NarrativeNodeMetadata> Nodes, List<NarrativeDiagnostic> Diagnostics) ValidateAndExtract(
        CompilationResult yarnResult,
        NarrativeSchemaRegistry? schema,
        IReferenceCatalog? referenceCatalog)
    {
        var nodes = new List<NarrativeNodeMetadata>();
        var diagnostics = new List<NarrativeDiagnostic>();

        if (yarnResult.ParseResults is null)
        {
            return (nodes, diagnostics);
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

        // Collect script-declared variables (excluding schema dynamic bindings) so scalar local Yarn variables
        // are distinguished from undeclared variables and from strongly-typed ReferenceDomain dynamic bindings.
        var scriptVariables = CollectScriptDeclaredVariables(yarnResult, schema);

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
                var nodeMeta = ProcessNode(
                    nodeCtx,
                    documentName,
                    metadataByTitle,
                    schema,
                    referenceCatalog,
                    scriptVariables,
                    diagnostics);

                if (nodeMeta is not null)
                {
                    nodes.Add(nodeMeta);
                }
            }
        }

        return (nodes, diagnostics);
    }

    private static NarrativeNodeMetadata? ProcessNode(
        YarnSpinnerParser.NodeContext nodeCtx,
        string documentName,
        Dictionary<string, NodeMetadata> metadataByTitle,
        NarrativeSchemaRegistry? schema,
        IReferenceCatalog? referenceCatalog,
        Dictionary<string, NarrativeValueType> scriptVariables,
        List<NarrativeDiagnostic> diagnostics)
    {
        var headerEntries = new List<KeyValuePair<string, string>>();
        var headersMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var tags = new List<string>();
        var seenTags = new HashSet<string>(StringComparer.Ordinal);

        var titleHeader = nodeCtx.title_header()?.FirstOrDefault();
        var titleFromHeader = titleHeader?.title?.Text?.Trim();
        var title = !string.IsNullOrWhiteSpace(nodeCtx.NodeTitle)
            ? nodeCtx.NodeTitle.Trim()
            : titleFromHeader ?? string.Empty;

        var titleLine = Math.Max(1, titleHeader?.Start?.Line ?? nodeCtx.Start?.Line ?? 1);
        var headerStartLine = nodeCtx.Start?.Line ?? 0;

        if (titleHeader is not null && !string.IsNullOrWhiteSpace(title))
        {
            headerEntries.Add(new KeyValuePair<string, string>(NarrativeSyntaxHelpers.TitleHeaderKey, title));
            headersMap[NarrativeSyntaxHelpers.TitleHeaderKey] = title;
        }

        string? contextRawValue = null;
        var contextHeaderLine = titleLine;
        var contextHeaderColumn = 1;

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
                headersMap[key] = value;

                if (string.Equals(key, NarrativeSyntaxHelpers.ContextHeaderKey, StringComparison.Ordinal))
                {
                    contextRawValue = value;
                    contextHeaderLine = Math.Max(1, header.Start?.Line ?? titleLine);
                    contextHeaderColumn = Math.Max(1, (header.Start?.Column ?? 0) + 1);
                }

                if (string.Equals(key, NarrativeSyntaxHelpers.TagsHeaderKey, StringComparison.Ordinal))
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
                headerEntries.Add(new KeyValuePair<string, string>(NarrativeSyntaxHelpers.WhenHeaderKey, whenValue));
                headersMap[NarrativeSyntaxHelpers.WhenHeaderKey] = whenValue;
            }
        }

        // Validate mandatory node `context` header when schema is supplied
        NarrativeContextId? validatedContext = null;
        if (schema is not null)
        {
            if (string.IsNullOrWhiteSpace(contextRawValue))
            {
                diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.MissingContextHeader,
                    $"Node '{title}' is missing mandatory '{NarrativeSyntaxHelpers.ContextHeaderKey}' header.",
                    documentName,
                    titleLine,
                    1,
                    title));
            }
            else if (!NarrativeContextId.TryParse(contextRawValue, out var parsedContext)
                || !schema.IsContextRegistered(parsedContext))
            {
                diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.UnknownContext,
                    $"Node '{title}' declares unregistered execution context '{contextRawValue}'.",
                    documentName,
                    contextHeaderLine,
                    contextHeaderColumn,
                    title));
            }
            else
            {
                validatedContext = parsedContext;
            }
        }

        // Extract registered scope headers present on this node
        var scopeHeaders = new List<KeyValuePair<string, string>>();
        if (schema is not null)
        {
            foreach (var scopeKey in schema.ScopeHeaderKeys)
            {
                if (headersMap.TryGetValue(scopeKey, out var scopeValue) && !string.IsNullOrWhiteSpace(scopeValue))
                {
                    scopeHeaders.Add(new KeyValuePair<string, string>(scopeKey, scopeValue));
                }
            }
        }

        var commands = new List<NarrativeCommandInvocation>();
        var queries = new List<NarrativeQueryInvocation>();
        var jumpTargets = new List<string>();
        var seenJumps = new HashSet<string>(StringComparer.Ordinal);
        var validationContext = new NodeValidationContext(
            title,
            documentName,
            validatedContext,
            headersMap,
            schema,
            referenceCatalog,
            scriptVariables,
            diagnostics);

        // Walk when_header expressions as well as node body so query calls in `when:` headers are validated too
        if (whenHeaders is not null)
        {
            foreach (var whenHeader in whenHeaders)
            {
                foreach (var treeNode in EnumerateParseTree(whenHeader))
                {
                    if (treeNode is YarnSpinnerParser.Function_callContext fnCtx)
                    {
                        ValidateAndRecordQuery(fnCtx, in validationContext, queries);
                    }
                }
            }
        }

        var body = nodeCtx.body();
        if (body is not null)
        {
            foreach (var treeNode in EnumerateParseTree(body))
            {
                switch (treeNode)
                {
                    case YarnSpinnerParser.Command_statementContext cmdCtx:
                        ValidateAndRecordCommand(cmdCtx, in validationContext, commands);
                        break;

                    case YarnSpinnerParser.Function_callContext fnCtx:
                        ValidateAndRecordQuery(fnCtx, in validationContext, queries);
                        break;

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

        if (string.IsNullOrEmpty(title))
        {
            return null;
        }

        return new NarrativeNodeMetadata(
            title: title,
            documentName: documentName,
            titleLine: titleHeader?.Start?.Line ?? nodeCtx.Start?.Line ?? 0,
            headerStartLine: headerStartLine,
            bodyStartLine: bodyStartLine,
            bodyEndLine: bodyEndLine,
            headerEntries: headerEntries,
            tags: tags,
            commands: commands,
            jumpTargets: jumpTargets,
            validatedContext: validatedContext,
            scopeHeaders: scopeHeaders,
            queries: queries);
    }

    private static void ValidateAndRecordCommand(
        YarnSpinnerParser.Command_statementContext cmdCtx,
        in NodeValidationContext ctx,
        List<NarrativeCommandInvocation> commands)
    {
        var rawText = cmdCtx.command_formatted_text()?.GetText()?.Trim() ?? string.Empty;
        var cmdLine = cmdCtx.Start?.Line ?? 0;
        var cmdColumn = cmdCtx.Start is not null ? cmdCtx.Start.Column + 1 : 0;
        var cmdTags = cmdCtx.hashtag()?
            .Select(static h => h.text?.Text?.Trim())
            .Where(static t => !string.IsNullOrWhiteSpace(t))
            .Select(static t => t!.TrimStart('#'))
            .ToArray();

        var parsed = NarrativeCommandTextParser.ParseCommand(cmdCtx);
        var commandName = parsed.CommandName;

        if (cmdLine >= 1 && cmdColumn >= 1)
        {
            commands.Add(new NarrativeCommandInvocation(
                commandName,
                rawText,
                ctx.DocumentName,
                cmdLine,
                cmdColumn,
                cmdTags,
                parsed.Arguments.Select(static a => a.Argument),
                parsed.TemplateParts));
        }

        if (ctx.Schema is null)
        {
            return;
        }

        var hasSyntaxErrors = parsed.SyntaxErrors.Count > 0;
        foreach (var syntaxError in parsed.SyntaxErrors)
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.CommandSyntaxError,
                syntaxError.Message,
                ctx.DocumentName,
                syntaxError.Line,
                syntaxError.Column,
                ctx.NodeTitle));
        }

        if (string.IsNullOrEmpty(commandName))
        {
            return;
        }

        if (!ctx.Schema.TryGetCommand(commandName, out var cmdSchema))
        {
            // Yarn Spinner built-in `<<stop>>` terminates execution at VM level without a host command handler.
            if (string.Equals(commandName, "stop", StringComparison.Ordinal) && parsed.Arguments.Count == 0 && !hasSyntaxErrors)
            {
                return;
            }

            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.UnknownCommand,
                $"Unknown narrative command '{commandName}' in node '{ctx.NodeTitle}'.",
                ctx.DocumentName,
                Math.Max(1, cmdLine),
                Math.Max(1, cmdColumn),
                ctx.NodeTitle));
            return;
        }

        if (ctx.NodeContext is { IsValid: true } validContext && !cmdSchema.AllowedContexts.Contains(validContext))
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.CommandContextNotAllowed,
                $"Command '{commandName}' is not allowed in execution context '{validContext.Value}' (node '{ctx.NodeTitle}').",
                ctx.DocumentName,
                Math.Max(1, cmdLine),
                Math.Max(1, cmdColumn),
                ctx.NodeTitle));
        }

        if (hasSyntaxErrors)
        {
            return;
        }

        if (parsed.Arguments.Count != cmdSchema.Parameters.Count)
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.CommandArityMismatch,
                $"Command '{commandName}' expects {cmdSchema.Parameters.Count} argument(s), but received {parsed.Arguments.Count}.",
                ctx.DocumentName,
                Math.Max(1, cmdLine),
                Math.Max(1, cmdColumn),
                ctx.NodeTitle));
        }

        var checkCount = Math.Min(parsed.Arguments.Count, cmdSchema.Parameters.Count);
        for (var i = 0; i < checkCount; i++)
        {
            ValidateArgument(
                invocationName: commandName,
                isCommand: true,
                parsedArg: parsed.Arguments[i],
                parameter: cmdSchema.Parameters[i],
                in ctx);
        }
    }

    private static void ValidateAndRecordQuery(
        YarnSpinnerParser.Function_callContext fnCtx,
        in NodeValidationContext ctx,
        List<NarrativeQueryInvocation> queries)
    {
        var queryName = fnCtx.FUNC_ID()?.GetText()?.Trim() ?? string.Empty;
        if (string.IsNullOrEmpty(queryName))
        {
            return;
        }

        var line = Math.Max(1, fnCtx.Start?.Line ?? 1);
        var column = Math.Max(1, (fnCtx.Start?.Column ?? 0) + 1);
        var argExprs = fnCtx.expression() ?? [];
        var parsedArgs = argExprs
            .Select(static expr => NarrativeCommandTextParser.ParseExpressionArgument(expr, isInterpolated: false))
            .ToArray();

        if (ctx.Schema is null)
        {
            if (!IsYarnBuiltInFunction(queryName))
            {
                queries.Add(new NarrativeQueryInvocation(
                    queryName,
                    ctx.DocumentName,
                    line,
                    column,
                    parsedArgs.Select(static a => a.Argument)));
            }

            return;
        }

        if (!ctx.Schema.TryGetQuery(queryName, out var querySchema))
        {
            if (IsYarnBuiltInFunction(queryName))
            {
                return;
            }

            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.UnknownQuery,
                $"Unknown narrative query function '{queryName}' in node '{ctx.NodeTitle}'.",
                ctx.DocumentName,
                line,
                column,
                ctx.NodeTitle));
            return;
        }

        queries.Add(new NarrativeQueryInvocation(
            queryName,
            ctx.DocumentName,
            line,
            column,
            parsedArgs.Select(static a => a.Argument)));

        if (ctx.NodeContext is { IsValid: true } validContext && !querySchema.AllowedContexts.Contains(validContext))
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.QueryContextNotAllowed,
                $"Query '{queryName}' is not allowed in execution context '{validContext.Value}' (node '{ctx.NodeTitle}').",
                ctx.DocumentName,
                line,
                column,
                ctx.NodeTitle));
        }

        if (parsedArgs.Length != querySchema.Parameters.Count)
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.QueryArityMismatch,
                $"Query '{queryName}' expects {querySchema.Parameters.Count} argument(s), but received {parsedArgs.Length}.",
                ctx.DocumentName,
                line,
                column,
                ctx.NodeTitle));
        }

        var checkCount = Math.Min(parsedArgs.Length, querySchema.Parameters.Count);
        for (var i = 0; i < checkCount; i++)
        {
            ValidateArgument(
                invocationName: queryName,
                isCommand: false,
                parsedArg: parsedArgs[i],
                parameter: querySchema.Parameters[i],
                in ctx);
        }
    }

    private static void ValidateArgument(
        string invocationName,
        bool isCommand,
        ParsedInvocationArgument parsedArg,
        NarrativeParameterSpec parameter,
        in NodeValidationContext ctx)
    {
        var schema = ctx.Schema!;
        var arg = parsedArg.Argument;
        var kindLabel = isCommand ? "Command" : "Query";
        var typeMismatchCode = isCommand
            ? NarrativeDiagnosticCodes.CommandArgumentTypeMismatch
            : NarrativeDiagnosticCodes.QueryArgumentTypeMismatch;

        // Layer 2: Dynamic binding / variable argument -> static type check ONLY (never query IReferenceCatalog)
        if (arg.Kind == NarrativeInvocationArgumentKind.DynamicBinding)
        {
            var varName = arg.StringValue ?? arg.RawText;
            if (schema.TryGetDynamicBinding(varName, out var bindingSchema))
            {
                if (!bindingSchema.ValueType.IsAssignableTo(parameter.Type))
                {
                    ctx.Diagnostics.Add(new NarrativeDiagnostic(
                        NarrativeDiagnosticSeverity.Error,
                        NarrativeDiagnosticCodes.DynamicBindingTypeMismatch,
                        $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects type '{parameter.Type}', but dynamic binding '{varName}' has incompatible type '{bindingSchema.ValueType}'.",
                        ctx.DocumentName,
                        arg.Line,
                        arg.Column,
                        ctx.NodeTitle));
                }

                return;
            }

            if (ctx.ScriptVariables.TryGetValue(varName, out var scriptVarType))
            {
                if (!scriptVarType.IsAssignableTo(parameter.Type))
                {
                    ctx.Diagnostics.Add(new NarrativeDiagnostic(
                        NarrativeDiagnosticSeverity.Error,
                        NarrativeDiagnosticCodes.DynamicBindingTypeMismatch,
                        $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects type '{parameter.Type}', but script variable '{varName}' has incompatible type '{scriptVarType}'.",
                        ctx.DocumentName,
                        arg.Line,
                        arg.Column,
                        ctx.NodeTitle));
                }

                return;
            }

            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.UndeclaredDynamicBinding,
                $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' references undeclared dynamic binding '{varName}'.",
                ctx.DocumentName,
                arg.Line,
                arg.Column,
                ctx.NodeTitle));
            return;
        }

        // Complex runtime expression argument
        if (arg.Kind == NarrativeInvocationArgumentKind.Expression)
        {
            if (parameter.Type.IsReferenceDomain)
            {
                ctx.Diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    typeMismatchCode,
                    $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects reference domain '{parameter.Type.ReferenceDomain.Value}' (literal or typed dynamic binding), but received expression '{arg.RawText}'.",
                    ctx.DocumentName,
                    arg.Line,
                    arg.Column,
                    ctx.NodeTitle));
                return;
            }

            var inferred = InferExpressionType(parsedArg.ExpressionContext, schema, ctx.ScriptVariables);
            if (inferred.IsValid && !inferred.IsAssignableTo(parameter.Type))
            {
                ctx.Diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    typeMismatchCode,
                    $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects type '{parameter.Type}', but expression '{arg.RawText}' has type '{inferred}'.",
                    ctx.DocumentName,
                    arg.Line,
                    arg.Column,
                    ctx.NodeTitle));
            }

            return;
        }

        // Layer 1: Literal argument
        if (parameter.Type.IsScalar)
        {
            var literalType = arg.Kind switch
            {
                NarrativeInvocationArgumentKind.BoolLiteral => NarrativeValueType.Bool,
                NarrativeInvocationArgumentKind.IntLiteral => NarrativeValueType.Int,
                NarrativeInvocationArgumentKind.FloatLiteral => NarrativeValueType.Float,
                NarrativeInvocationArgumentKind.StringLiteral => NarrativeValueType.String,
                _ => NarrativeValueType.Invalid,
            };

            if (!literalType.IsAssignableTo(parameter.Type))
            {
                ctx.Diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    typeMismatchCode,
                    $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects type '{parameter.Type}', but received {literalType} literal '{arg.RawText}'.",
                    ctx.DocumentName,
                    arg.Line,
                    arg.Column,
                    ctx.NodeTitle));
            }

            return;
        }

        // Literal bound to a ReferenceDomain
        if (arg.Kind != NarrativeInvocationArgumentKind.StringLiteral)
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                typeMismatchCode,
                $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' expects reference literal for domain '{parameter.Type.ReferenceDomain.Value}', but received '{arg.RawText}'.",
                ctx.DocumentName,
                arg.Line,
                arg.Column,
                ctx.NodeTitle));
            return;
        }

        var referenceId = arg.StringValue ?? string.Empty;
        var domainSpec = schema.ReferenceDomains[parameter.Type.ReferenceDomain];

        if (domainSpec.ScopeMode == NarrativeReferenceScopeMode.Global)
        {
            if (ctx.ReferenceCatalog is not null && !ctx.ReferenceCatalog.ContainsGlobal(domainSpec.Id, referenceId))
            {
                ctx.Diagnostics.Add(new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.UnknownGlobalReference,
                    $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' references unknown global {domainSpec.Id.Value} '{referenceId}'.",
                    ctx.DocumentName,
                    arg.Line,
                    arg.Column,
                    ctx.NodeTitle));
            }

            return;
        }

        // ScopedByHeader domain
        var scopeHeaderKey = domainSpec.ScopeHeaderKey!;
        if (!ctx.NodeHeaders.TryGetValue(scopeHeaderKey, out var scopeHeaderValue) || string.IsNullOrWhiteSpace(scopeHeaderValue))
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.MissingScopeHeader,
                $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' references scoped {domainSpec.Id.Value} literal '{referenceId}', but node '{ctx.NodeTitle}' is missing required header '{scopeHeaderKey}'.",
                ctx.DocumentName,
                arg.Line,
                arg.Column,
                ctx.NodeTitle));
            return;
        }

        if (ctx.ReferenceCatalog is not null
            && !ctx.ReferenceCatalog.ContainsScoped(domainSpec.Id, scopeHeaderKey, scopeHeaderValue, referenceId))
        {
            ctx.Diagnostics.Add(new NarrativeDiagnostic(
                NarrativeDiagnosticSeverity.Error,
                NarrativeDiagnosticCodes.UnknownScopedReference,
                $"{kindLabel} '{invocationName}' parameter '{parameter.Name}' references unknown {domainSpec.Id.Value} '{referenceId}' in {scopeHeaderKey} '{scopeHeaderValue}'.",
                ctx.DocumentName,
                arg.Line,
                arg.Column,
                ctx.NodeTitle));
        }
    }

    private static Dictionary<string, NarrativeValueType> CollectScriptDeclaredVariables(
        CompilationResult yarnResult,
        NarrativeSchemaRegistry? schema)
    {
        var result = new Dictionary<string, NarrativeValueType>(StringComparer.Ordinal);

        // Scan parse trees first so script-declared integer literal initializers (e.g. `<<declare $count = 3>>`)
        // preserve NarrativeValueType.Int instead of being widened to Float by Yarn's single `number` type.
        if (yarnResult.ParseResults is not null)
        {
            foreach (var parseResult in yarnResult.ParseResults)
            {
                if (parseResult.Tree is null)
                {
                    continue;
                }

                foreach (var node in EnumerateParseTree(parseResult.Tree))
                {
                    if (node is not YarnSpinnerParser.Declare_statementContext declareCtx)
                    {
                        continue;
                    }

                    var varName = declareCtx.variable()?.VAR_ID()?.GetText();
                    if (string.IsNullOrWhiteSpace(varName) || result.ContainsKey(varName))
                    {
                        continue;
                    }

                    if (schema is not null && schema.TryGetDynamicBinding(varName, out _))
                    {
                        continue;
                    }

                    var expr = declareCtx.expression();
                    var typeToken = declareCtx.type?.Text?.Trim();
                    var inferred = typeToken switch
                    {
                        "bool" => NarrativeValueType.Bool,
                        "string" => NarrativeValueType.String,
                        "number" => expr is not null && IsIntegerLiteralExpression(expr)
                            ? NarrativeValueType.Int
                            : NarrativeValueType.Float,
                        _ => expr is not null
                            ? InferExpressionType(expr, schema, result)
                            : NarrativeValueType.Invalid,
                    };

                    if (inferred.IsValid)
                    {
                        result[varName] = inferred;
                    }
                }
            }
        }

        // Supplement with Yarn Declarations for any non-implicit script variable not already captured above.
        if (yarnResult.Declarations is not null)
        {
            foreach (var decl in yarnResult.Declarations)
            {
                if (!decl.IsVariable || string.IsNullOrWhiteSpace(decl.Name) || decl.IsImplicit)
                {
                    continue;
                }

                if (result.ContainsKey(decl.Name))
                {
                    continue;
                }

                if (schema is not null && schema.TryGetDynamicBinding(decl.Name, out _))
                {
                    continue;
                }

                var mapped = MapYarnTypeToScalarValueType(decl.Type);
                if (mapped.IsValid)
                {
                    result[decl.Name] = mapped;
                }
            }
        }

        return result;
    }

    private static bool IsIntegerLiteralExpression(YarnSpinnerParser.ExpressionContext? expr)
    {
        if (expr is null)
        {
            return false;
        }

        while (expr is YarnSpinnerParser.ExpParensContext parens && parens.expression() is not null)
        {
            expr = parens.expression();
        }

        if (expr is YarnSpinnerParser.ExpNegativeContext negCtx)
        {
            var inner = negCtx.expression();
            while (inner is YarnSpinnerParser.ExpParensContext innerParens && innerParens.expression() is not null)
            {
                inner = innerParens.expression();
            }

            if (inner is YarnSpinnerParser.ExpValueContext innerVal
                && innerVal.value() is YarnSpinnerParser.ValueNumberContext negNumCtx)
            {
                var numText = "-" + (negNumCtx.NUMBER()?.GetText() ?? string.Empty);
                return !numText.Contains('.')
                    && int.TryParse(numText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
            }

            return false;
        }

        if (expr is YarnSpinnerParser.ExpValueContext valCtx
            && valCtx.value() is YarnSpinnerParser.ValueNumberContext numCtx)
        {
            var numText = numCtx.NUMBER()?.GetText() ?? string.Empty;
            return !numText.Contains('.')
                && int.TryParse(numText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);
        }

        return false;
    }

    private static NarrativeValueType InferExpressionType(
        YarnSpinnerParser.ExpressionContext? expr,
        NarrativeSchemaRegistry? schema,
        Dictionary<string, NarrativeValueType> scriptVariables)
    {
        if (expr is null)
        {
            return NarrativeValueType.String;
        }

        while (expr is YarnSpinnerParser.ExpParensContext parens && parens.expression() is not null)
        {
            expr = parens.expression();
        }

        switch (expr)
        {
            case YarnSpinnerParser.ExpNotContext:
            case YarnSpinnerParser.ExpComparisonContext:
            case YarnSpinnerParser.ExpEqualityContext:
            case YarnSpinnerParser.ExpAndOrXorContext:
                return NarrativeValueType.Bool;

            case YarnSpinnerParser.ExpNegativeContext negCtx:
                return IsIntegerLiteralExpression(negCtx) ? NarrativeValueType.Int : NarrativeValueType.Float;

            case YarnSpinnerParser.ExpMultDivModContext:
                return NarrativeValueType.Float;

            case YarnSpinnerParser.ExpAddSubContext addSubCtx:
            {
                var yarnMapped = MapYarnTypeToScalarValueType(addSubCtx.Type);
                if (yarnMapped.IsValid)
                {
                    return yarnMapped;
                }

                var op = addSubCtx.op?.Text;
                if (string.Equals(op, "-", StringComparison.Ordinal))
                {
                    return NarrativeValueType.Float;
                }

                break;
            }

            case YarnSpinnerParser.ExpValueContext valCtx:
                switch (valCtx.value())
                {
                    case YarnSpinnerParser.ValueTrueContext:
                    case YarnSpinnerParser.ValueFalseContext:
                        return NarrativeValueType.Bool;

                    case YarnSpinnerParser.ValueNumberContext numCtx:
                    {
                        var numText = numCtx.NUMBER()?.GetText() ?? string.Empty;
                        return !numText.Contains('.')
                            && int.TryParse(numText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)
                            ? NarrativeValueType.Int
                            : NarrativeValueType.Float;
                    }

                    case YarnSpinnerParser.ValueStringContext:
                        return NarrativeValueType.String;

                    case YarnSpinnerParser.ValueVarContext varCtx:
                    {
                        var varName = varCtx.variable()?.VAR_ID()?.GetText();
                        if (!string.IsNullOrEmpty(varName))
                        {
                            if (schema is not null && schema.TryGetDynamicBinding(varName, out var binding))
                            {
                                return binding.ValueType;
                            }

                            if (scriptVariables.TryGetValue(varName, out var scriptType))
                            {
                                return scriptType;
                            }
                        }

                        break;
                    }

                    case YarnSpinnerParser.ValueFuncContext funcCtx:
                    {
                        var fnName = funcCtx.function_call()?.FUNC_ID()?.GetText()?.Trim();
                        if (!string.IsNullOrEmpty(fnName)
                            && schema is not null
                            && schema.TryGetQuery(fnName, out var querySchema))
                        {
                            return NarrativeValueType.FromScalar(querySchema.ReturnType);
                        }

                        if (!string.IsNullOrEmpty(fnName) && StandardLibrary.TryGetFunction(fnName, out var stdFn))
                        {
                            return MapYarnTypeToScalarValueType(stdFn.ReturnType);
                        }

                        break;
                    }
                }

                break;
        }

        return MapYarnTypeToScalarValueType(expr.Type);
    }

    private static NarrativeValueType MapYarnTypeToScalarValueType(IType? yarnType)
    {
        if (yarnType is null)
        {
            return NarrativeValueType.Invalid;
        }

        if (ReferenceEquals(yarnType, Types.Boolean))
        {
            return NarrativeValueType.Bool;
        }

        if (ReferenceEquals(yarnType, Types.Number))
        {
            return NarrativeValueType.Float;
        }

        if (ReferenceEquals(yarnType, Types.String))
        {
            return NarrativeValueType.String;
        }

        return NarrativeValueType.Invalid;
    }

    private static bool IsYarnBuiltInFunction(string functionName) =>
        EngineBuiltInFunctions.Contains(functionName)
        || StandardLibrary.TryGetFunction(functionName, out _);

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
}
