using System.Globalization;
using System.Text;
using Yarn;

namespace Pal.Gameplay.Narrative;

internal readonly record struct RuntimeCommandToken(string Text, bool IsQuoted);

internal sealed record RuntimeCommandResolution(
    NarrativeCommandPayload? Payload,
    NarrativeDiagnostic? ErrorDiagnostic,
    NarrativeCommandInvocation? MatchedInvocation,
    NarrativeCommandSchema? ResolvedSchema = null,
    bool IsDynamicBindingFailure = false);

/// <summary>
/// Matches and tokenizes Yarn runtime <see cref="Command.Text"/> and binds strongly typed arguments against
/// <see cref="NarrativeSchemaRegistry"/> and <see cref="NarrativeDynamicBindingResolver"/> without using Yarn 3's
/// buggy <c>StructuredCommandParser.ParseResult.IsValid</c>.
/// </summary>
internal static class NarrativeRuntimeCommandParser
{
    public static RuntimeCommandResolution Resolve(
        string rawCommandText,
        NarrativeCommandToken receiptToken,
        bool isSkipMode,
        string nodeTitle,
        ref int nodeCommandCursor,
        in RuntimeResolutionContext context)
    {
        var rawText = rawCommandText ?? string.Empty;
        var trimmed = rawText.Trim();
        var defaultDoc = context.NodeMetadata?.DocumentName ?? string.Empty;
        var defaultLine = context.NodeMetadata?.BodyStartLine ?? 0;

        var matchedInvocation = MatchInvocation(
            context.NodeMetadata,
            rawText,
            trimmed,
            context.VariableStorage,
            ref nodeCommandCursor,
            out var matchedByExactTemplate);

        // Command execution is a statement boundary; clear recorded VM variable reads after matching.
        context.VariableStorage.ClearRecentReads();

        var documentName = matchedInvocation?.DocumentName ?? defaultDoc;
        var sourceLine = matchedInvocation?.Line ?? defaultLine;
        var sourceColumn = matchedInvocation?.Column ?? (sourceLine > 0 ? 1 : 0);

        // Fast path: when matched directly by exact template and all authored arguments are literals or
        // dynamic bindings (no complex expressions), bind directly from the parsed invocation metadata.
        // This handles braced String bindings containing spaces, quotes, backslashes, or empty strings verbatim.
        if (matchedInvocation is not null
            && matchedByExactTemplate
            && !string.IsNullOrEmpty(matchedInvocation.CommandName)
            && HasOnlyDirectArguments(matchedInvocation))
        {
            return ResolveFromMatchedInvocation(
                matchedInvocation,
                trimmed,
                receiptToken,
                isSkipMode,
                nodeTitle,
                documentName,
                sourceLine,
                sourceColumn,
                in context);
        }

        if (!TryTokenize(trimmed, out var tokens, out var tokenizeError))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    tokenizeError ?? "Failed to parse narrative command text.",
                    documentName,
                    sourceLine,
                    column: sourceColumn,
                    nodeTitle: nodeTitle),
                MatchedInvocation: matchedInvocation);
        }

        if (tokens.Count == 0 || tokens[0].IsQuoted || string.IsNullOrWhiteSpace(tokens[0].Text))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    "Command statement cannot be empty or start with a quoted string.",
                    documentName,
                    sourceLine,
                    column: sourceColumn,
                    nodeTitle: nodeTitle),
                MatchedInvocation: matchedInvocation);
        }

        var commandName = tokens[0].Text;
        var argTokens = tokens.GetRange(1, tokens.Count - 1);

        if (context.Schema is null)
        {
            var inferredArgs = new List<NarrativeValue>(argTokens.Count);
            foreach (var tok in argTokens)
            {
                inferredArgs.Add(InferTokenValue(tok, context.VariableStorage));
            }

            var payload = new NarrativeCommandPayload(
                token: receiptToken,
                commandName: commandName,
                rawText: trimmed,
                arguments: inferredArgs,
                namedArguments: null,
                skipBehavior: NarrativeSkipBehavior.Execute,
                stopsSkip: false,
                isSkipMode: isSkipMode,
                nodeTitle: nodeTitle,
                documentName: documentName,
                sourceLine: sourceLine,
                sourceColumn: sourceColumn);

            return new RuntimeCommandResolution(payload, ErrorDiagnostic: null, matchedInvocation);
        }

        if (!context.Schema.TryGetCommand(commandName, out var cmdSchema))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    $"Unknown narrative command '{commandName}' encountered at runtime in node '{nodeTitle}'.",
                    documentName,
                    sourceLine,
                    sourceColumn,
                    nodeTitle),
                matchedInvocation);
        }

        if (argTokens.Count != cmdSchema.Parameters.Count)
        {
            if (matchedInvocation is not null && matchedInvocation.Arguments.Count == cmdSchema.Parameters.Count)
            {
                for (var i = 0; i < cmdSchema.Parameters.Count; i++)
                {
                    var authoredArg = matchedInvocation.Arguments[i];
                    if (authoredArg.Kind != NarrativeInvocationArgumentKind.DynamicBinding)
                    {
                        continue;
                    }

                    var bindingName = authoredArg.StringValue ?? authoredArg.RawText;
                    var param = cmdSchema.Parameters[i];
                    if (!NarrativeDynamicBindingResolver.TryResolveDynamicBinding(
                        bindingName,
                        param.Type,
                        in context,
                        out _,
                        out var bindingError))
                    {
                        return new RuntimeCommandResolution(
                            Payload: null,
                            ErrorDiagnostic: new NarrativeDiagnostic(
                                NarrativeDiagnosticSeverity.Error,
                                NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved,
                                $"Command '{commandName}' parameter '{param.Name}': {bindingError}",
                                documentName,
                                authoredArg.Line,
                                authoredArg.Column,
                                nodeTitle),
                            MatchedInvocation: matchedInvocation,
                            ResolvedSchema: cmdSchema,
                            IsDynamicBindingFailure: true);
                    }
                }
            }

            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    $"Command '{commandName}' expects {cmdSchema.Parameters.Count} argument(s), but received {argTokens.Count} at runtime.",
                    documentName,
                    sourceLine,
                    sourceColumn,
                    nodeTitle),
                MatchedInvocation: matchedInvocation,
                ResolvedSchema: cmdSchema);
        }

        var resolvedArgs = new List<NarrativeValue>(cmdSchema.Parameters.Count);
        var namedArgs = new Dictionary<string, NarrativeValue>(cmdSchema.Parameters.Count, StringComparer.Ordinal);

        for (var i = 0; i < cmdSchema.Parameters.Count; i++)
        {
            var param = cmdSchema.Parameters[i];
            var token = argTokens[i];
            var sourceArg = matchedInvocation is not null && i < matchedInvocation.Arguments.Count
                ? matchedInvocation.Arguments[i]
                : null;
            var argLine = sourceArg?.Line ?? sourceLine;
            var argColumn = sourceArg?.Column ?? sourceColumn;

            NarrativeValue boundValue;
            string? dynamicBindingName = null;
            if (!token.IsQuoted && NarrativeSyntaxHelpers.IsValidVariableReference(token.Text))
            {
                dynamicBindingName = token.Text;
            }
            else if (sourceArg is not null && sourceArg.Kind == NarrativeInvocationArgumentKind.DynamicBinding)
            {
                dynamicBindingName = sourceArg.StringValue ?? sourceArg.RawText;
            }

            if (dynamicBindingName is not null)
            {
                if (!NarrativeDynamicBindingResolver.TryResolveDynamicBinding(
                    dynamicBindingName,
                    param.Type,
                    in context,
                    out boundValue,
                    out var bindingError))
                {
                    return new RuntimeCommandResolution(
                        Payload: null,
                        ErrorDiagnostic: new NarrativeDiagnostic(
                            NarrativeDiagnosticSeverity.Error,
                            NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved,
                            $"Command '{commandName}' parameter '{param.Name}': {bindingError}",
                            documentName,
                            argLine,
                            argColumn,
                            nodeTitle),
                        MatchedInvocation: matchedInvocation,
                        ResolvedSchema: cmdSchema,
                        IsDynamicBindingFailure: true);
                }
            }
            else if (!TryBindLiteralToken(token, param, out boundValue, out var literalError))
            {
                return new RuntimeCommandResolution(
                    Payload: null,
                    ErrorDiagnostic: new NarrativeDiagnostic(
                        NarrativeDiagnosticSeverity.Error,
                        NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                        $"Command '{commandName}' parameter '{param.Name}': {literalError}",
                        documentName,
                        argLine,
                        argColumn,
                        nodeTitle),
                    MatchedInvocation: matchedInvocation,
                    ResolvedSchema: cmdSchema);
            }

            resolvedArgs.Add(boundValue);
            namedArgs[param.Name] = boundValue;
        }

        var effectiveIsSkipMode = cmdSchema.StopsSkip ? false : isSkipMode;
        var typedPayload = new NarrativeCommandPayload(
            token: receiptToken,
            commandName: commandName,
            rawText: trimmed,
            arguments: resolvedArgs,
            namedArguments: namedArgs,
            skipBehavior: cmdSchema.SkipBehavior,
            stopsSkip: cmdSchema.StopsSkip,
            isSkipMode: effectiveIsSkipMode,
            nodeTitle: nodeTitle,
            documentName: documentName,
            sourceLine: sourceLine,
            sourceColumn: sourceColumn);

        return new RuntimeCommandResolution(typedPayload, ErrorDiagnostic: null, matchedInvocation, cmdSchema);
    }

    private static RuntimeCommandResolution ResolveFromMatchedInvocation(
        NarrativeCommandInvocation matchedInvocation,
        string trimmedRawText,
        NarrativeCommandToken receiptToken,
        bool isSkipMode,
        string nodeTitle,
        string documentName,
        int sourceLine,
        int sourceColumn,
        in RuntimeResolutionContext context)
    {
        var commandName = matchedInvocation.CommandName;

        if (context.Schema is null)
        {
            var inferredArgs = new List<NarrativeValue>(matchedInvocation.Arguments.Count);
            foreach (var authored in matchedInvocation.Arguments)
            {
                inferredArgs.Add(InferAuthoredArgumentValue(authored, context.VariableStorage));
            }

            var schemaLessPayload = new NarrativeCommandPayload(
                token: receiptToken,
                commandName: commandName,
                rawText: trimmedRawText,
                arguments: inferredArgs,
                namedArguments: null,
                skipBehavior: NarrativeSkipBehavior.Execute,
                stopsSkip: false,
                isSkipMode: isSkipMode,
                nodeTitle: nodeTitle,
                documentName: documentName,
                sourceLine: sourceLine,
                sourceColumn: sourceColumn);

            return new RuntimeCommandResolution(schemaLessPayload, ErrorDiagnostic: null, matchedInvocation);
        }

        if (!context.Schema.TryGetCommand(commandName, out var cmdSchema))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    $"Unknown narrative command '{commandName}' encountered at runtime in node '{nodeTitle}'.",
                    documentName,
                    sourceLine,
                    sourceColumn,
                    nodeTitle),
                matchedInvocation);
        }

        if (matchedInvocation.Arguments.Count != cmdSchema.Parameters.Count)
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    $"Command '{commandName}' expects {cmdSchema.Parameters.Count} argument(s), but received {matchedInvocation.Arguments.Count} at runtime.",
                    documentName,
                    sourceLine,
                    sourceColumn,
                    nodeTitle),
                MatchedInvocation: matchedInvocation,
                ResolvedSchema: cmdSchema);
        }

        var resolvedArgs = new List<NarrativeValue>(cmdSchema.Parameters.Count);
        var namedArgs = new Dictionary<string, NarrativeValue>(cmdSchema.Parameters.Count, StringComparer.Ordinal);

        for (var i = 0; i < cmdSchema.Parameters.Count; i++)
        {
            var param = cmdSchema.Parameters[i];
            var authored = matchedInvocation.Arguments[i];

            NarrativeValue boundValue;
            if (authored.Kind == NarrativeInvocationArgumentKind.DynamicBinding)
            {
                var bindingName = authored.StringValue ?? authored.RawText;
                if (!NarrativeDynamicBindingResolver.TryResolveDynamicBinding(
                    bindingName,
                    param.Type,
                    in context,
                    out boundValue,
                    out var bindingError))
                {
                    return new RuntimeCommandResolution(
                        Payload: null,
                        ErrorDiagnostic: new NarrativeDiagnostic(
                            NarrativeDiagnosticSeverity.Error,
                            NarrativeDiagnosticCodes.RuntimeDynamicBindingUnresolved,
                            $"Command '{commandName}' parameter '{param.Name}': {bindingError}",
                            documentName,
                            authored.Line,
                            authored.Column,
                            nodeTitle),
                        MatchedInvocation: matchedInvocation,
                        ResolvedSchema: cmdSchema,
                        IsDynamicBindingFailure: true);
                }
            }
            else if (!TryBindAuthoredLiteral(authored, param, out boundValue, out var literalError))
            {
                return new RuntimeCommandResolution(
                    Payload: null,
                    ErrorDiagnostic: new NarrativeDiagnostic(
                        NarrativeDiagnosticSeverity.Error,
                        NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                        $"Command '{commandName}' parameter '{param.Name}': {literalError}",
                        documentName,
                        authored.Line,
                        authored.Column,
                        nodeTitle),
                    MatchedInvocation: matchedInvocation,
                    ResolvedSchema: cmdSchema);
            }

            resolvedArgs.Add(boundValue);
            namedArgs[param.Name] = boundValue;
        }

        var effectiveIsSkipMode = cmdSchema.StopsSkip ? false : isSkipMode;
        var typedPayload = new NarrativeCommandPayload(
            token: receiptToken,
            commandName: commandName,
            rawText: trimmedRawText,
            arguments: resolvedArgs,
            namedArguments: namedArgs,
            skipBehavior: cmdSchema.SkipBehavior,
            stopsSkip: cmdSchema.StopsSkip,
            isSkipMode: effectiveIsSkipMode,
            nodeTitle: nodeTitle,
            documentName: documentName,
            sourceLine: sourceLine,
            sourceColumn: sourceColumn);

        return new RuntimeCommandResolution(typedPayload, ErrorDiagnostic: null, matchedInvocation, cmdSchema);
    }

    internal static bool TryTokenize(string text, out List<RuntimeCommandToken> tokens, out string? errorMessage)
    {
        tokens = [];
        errorMessage = null;

        var i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            if (text[i] == '"')
            {
                i++; // consume opening quote
                var sb = new StringBuilder();
                var closed = false;
                while (i < text.Length)
                {
                    var c = text[i++];
                    if (c == '\\')
                    {
                        if (i >= text.Length)
                        {
                            errorMessage = "Unterminated escape sequence in command string literal.";
                            return false;
                        }

                        sb.Append(NarrativeSyntaxHelpers.UnescapeChar(text[i++]));
                        continue;
                    }

                    if (c == '"')
                    {
                        closed = true;
                        break;
                    }

                    sb.Append(c);
                }

                if (!closed)
                {
                    errorMessage = "Unterminated quoted string literal in command statement.";
                    return false;
                }

                tokens.Add(new RuntimeCommandToken(sb.ToString(), IsQuoted: true));
                continue;
            }

            var start = i;
            while (i < text.Length && !char.IsWhiteSpace(text[i]))
            {
                if (text[i] == '"')
                {
                    errorMessage = "Unexpected quote inside unquoted command argument token.";
                    return false;
                }

                i++;
            }

            tokens.Add(new RuntimeCommandToken(text.Substring(start, i - start), IsQuoted: false));
        }

        return true;
    }

    private static bool HasOnlyDirectArguments(NarrativeCommandInvocation invocation)
    {
        foreach (var arg in invocation.Arguments)
        {
            if (arg.Kind == NarrativeInvocationArgumentKind.Expression)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryBindAuthoredLiteral(
        NarrativeInvocationArgument authored,
        NarrativeParameterSpec parameter,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        var targetType = parameter.Type;
        if (targetType.IsReferenceDomain)
        {
            if (authored.Kind == NarrativeInvocationArgumentKind.StringLiteral
                && !string.IsNullOrWhiteSpace(authored.StringValue))
            {
                value = NarrativeValue.FromReference(targetType.ReferenceDomain, authored.StringValue);
                return true;
            }

            errorMessage = $"expected non-empty reference id for domain '{targetType.ReferenceDomain.Value}'.";
            return false;
        }

        switch (targetType.ScalarType)
        {
            case NarrativeScalarType.String:
                if (authored.Kind == NarrativeInvocationArgumentKind.StringLiteral)
                {
                    value = NarrativeValue.FromString(authored.StringValue ?? string.Empty);
                    return true;
                }

                value = NarrativeValue.FromString(authored.RawText);
                return true;

            case NarrativeScalarType.Bool:
                if (authored.Kind == NarrativeInvocationArgumentKind.BoolLiteral && authored.BoolValue.HasValue)
                {
                    value = NarrativeValue.FromBool(authored.BoolValue.Value);
                    return true;
                }

                errorMessage = $"cannot convert '{authored.RawText}' to Bool.";
                return false;

            case NarrativeScalarType.Int:
                if (authored.Kind == NarrativeInvocationArgumentKind.IntLiteral && authored.IntValue.HasValue)
                {
                    value = NarrativeValue.FromInt(authored.IntValue.Value);
                    return true;
                }

                if (authored.Kind == NarrativeInvocationArgumentKind.FloatLiteral
                    && authored.FloatValue.HasValue
                    && NarrativeValue.TryConvertFloatToInt(authored.FloatValue.Value, out var convertedInt))
                {
                    value = NarrativeValue.FromInt(convertedInt);
                    return true;
                }

                errorMessage = $"cannot convert '{authored.RawText}' to Int.";
                return false;

            case NarrativeScalarType.Float:
                if (authored.Kind == NarrativeInvocationArgumentKind.FloatLiteral
                    && authored.FloatValue.HasValue
                    && float.IsFinite(authored.FloatValue.Value))
                {
                    value = NarrativeValue.FromFloat(authored.FloatValue.Value);
                    return true;
                }

                if (authored.Kind == NarrativeInvocationArgumentKind.IntLiteral && authored.IntValue.HasValue)
                {
                    value = NarrativeValue.FromFloat(authored.IntValue.Value);
                    return true;
                }

                errorMessage = $"cannot convert '{authored.RawText}' to Float.";
                return false;

            default:
                errorMessage = $"unsupported parameter type '{targetType}'.";
                return false;
        }
    }

    private static NarrativeValue InferAuthoredArgumentValue(
        NarrativeInvocationArgument authored,
        NarrativeTrackingVariableStore variableStorage)
    {
        switch (authored.Kind)
        {
            case NarrativeInvocationArgumentKind.DynamicBinding:
            {
                var varName = authored.StringValue ?? authored.RawText;
                if (variableStorage.TryGetTypedValue(varName, out var typed) && typed.IsValid)
                {
                    return typed;
                }

                if (variableStorage.TryGetStoredValue<object>(varName, out var raw)
                    && NarrativeValue.TryFromRuntimeObjectInferred(raw, out var inferred))
                {
                    return inferred;
                }

                return NarrativeValue.FromString(varName);
            }

            case NarrativeInvocationArgumentKind.BoolLiteral when authored.BoolValue.HasValue:
                return NarrativeValue.FromBool(authored.BoolValue.Value);

            case NarrativeInvocationArgumentKind.IntLiteral when authored.IntValue.HasValue:
                return NarrativeValue.FromInt(authored.IntValue.Value);

            case NarrativeInvocationArgumentKind.FloatLiteral when authored.FloatValue.HasValue && float.IsFinite(authored.FloatValue.Value):
                return NarrativeValue.FromFloat(authored.FloatValue.Value);

            case NarrativeInvocationArgumentKind.StringLiteral:
                return NarrativeValue.FromString(authored.StringValue ?? string.Empty);

            default:
                return NarrativeValue.FromString(authored.RawText);
        }
    }

    private static bool TryBindLiteralToken(
        RuntimeCommandToken token,
        NarrativeParameterSpec parameter,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        var targetType = parameter.Type;
        if (targetType.IsReferenceDomain)
        {
            if (string.IsNullOrWhiteSpace(token.Text))
            {
                errorMessage = $"expected non-empty reference id for domain '{targetType.ReferenceDomain.Value}'.";
                return false;
            }

            value = NarrativeValue.FromReference(targetType.ReferenceDomain, token.Text);
            return true;
        }

        switch (targetType.ScalarType)
        {
            case NarrativeScalarType.String:
                value = NarrativeValue.FromString(token.Text);
                return true;

            case NarrativeScalarType.Bool:
                if (!token.IsQuoted && bool.TryParse(token.Text, out var boolVal))
                {
                    value = NarrativeValue.FromBool(boolVal);
                    return true;
                }

                errorMessage = $"cannot convert '{token.Text}' to Bool.";
                return false;

            case NarrativeScalarType.Int:
                if (!token.IsQuoted
                    && int.TryParse(token.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var intVal))
                {
                    value = NarrativeValue.FromInt(intVal);
                    return true;
                }

                if (!token.IsQuoted
                    && float.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var asFloat)
                    && NarrativeValue.TryConvertFloatToInt(asFloat, out var convertedInt))
                {
                    value = NarrativeValue.FromInt(convertedInt);
                    return true;
                }

                errorMessage = $"cannot convert '{token.Text}' to Int.";
                return false;

            case NarrativeScalarType.Float:
                if (!token.IsQuoted
                    && float.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatVal)
                    && float.IsFinite(floatVal))
                {
                    value = NarrativeValue.FromFloat(floatVal);
                    return true;
                }

                errorMessage = $"cannot convert '{token.Text}' to Float.";
                return false;

            default:
                errorMessage = $"unsupported parameter type '{targetType}'.";
                return false;
        }
    }

    private static NarrativeValue InferTokenValue(RuntimeCommandToken token, NarrativeTrackingVariableStore variableStorage)
    {
        if (token.IsQuoted)
        {
            return NarrativeValue.FromString(token.Text);
        }

        if (NarrativeSyntaxHelpers.IsValidVariableReference(token.Text)
            && variableStorage.TryGetStoredValue<object>(token.Text, out var raw)
            && NarrativeValue.TryFromRuntimeObjectInferred(raw, out var inferred))
        {
            return inferred;
        }

        if (string.Equals(token.Text, "true", StringComparison.Ordinal))
        {
            return NarrativeValue.FromBool(true);
        }

        if (string.Equals(token.Text, "false", StringComparison.Ordinal))
        {
            return NarrativeValue.FromBool(false);
        }

        if (!token.Text.Contains('.')
            && int.TryParse(token.Text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var i))
        {
            return NarrativeValue.FromInt(i);
        }

        if (float.TryParse(token.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv)
            && float.IsFinite(fv))
        {
            return NarrativeValue.FromFloat(fv);
        }

        return NarrativeValue.FromString(token.Text);
    }

    private static NarrativeCommandInvocation? MatchInvocation(
        NarrativeNodeMetadata? nodeMetadata,
        string rawCommandText,
        string trimmedCommandText,
        NarrativeTrackingVariableStore variableStorage,
        ref int cursor,
        out bool matchedByExactTemplate)
    {
        matchedByExactTemplate = false;
        if (nodeMetadata is null || nodeMetadata.Commands.Count == 0)
        {
            return null;
        }

        var commands = nodeMetadata.Commands;
        var count = commands.Count;
        var start = cursor >= 0 && cursor < count ? cursor : 0;
        var recentReads = variableStorage.RecentReads;

        NarrativeCommandInvocation? bestCandidate = null;
        var bestIdx = -1;
        var bestSpecificity = -1;
        var bestIsExact = false;

        for (var offset = 0; offset < count; offset++)
        {
            var idx = (start + offset) % count;
            var candidate = commands[idx];
            if (!TryMatchCommandCandidate(
                candidate,
                rawCommandText,
                trimmedCommandText,
                recentReads,
                out var specificity,
                out var isExact))
            {
                continue;
            }

            if (specificity > bestSpecificity || (specificity == bestSpecificity && isExact && !bestIsExact))
            {
                bestSpecificity = specificity;
                bestIsExact = isExact;
                bestCandidate = candidate;
                bestIdx = idx;
            }
        }

        if (bestCandidate is not null)
        {
            cursor = (bestIdx + 1) % count;
            matchedByExactTemplate = bestIsExact;
        }

        return bestCandidate;
    }

    private static bool TryMatchCommandCandidate(
        NarrativeCommandInvocation candidate,
        string rawCommandText,
        string trimmedCommandText,
        IReadOnlyList<VariableReadRecord> recentReads,
        out int specificity,
        out bool isExactTemplate)
    {
        specificity = 0;
        isExactTemplate = false;

        var parts = candidate.TemplateParts;
        var slotCount = 0;
        var hasComplexSlot = false;
        List<string>? bindingSlots = null;

        for (var i = 0; i < parts.Count; i++)
        {
            if (!parts[i].IsExpressionSlot)
            {
                continue;
            }

            slotCount++;
            if (parts[i].DynamicBindingName is not null)
            {
                bindingSlots ??= [];
                bindingSlots.Add(parts[i].DynamicBindingName!);
            }
            else
            {
                hasComplexSlot = true;
            }
        }

        // Case A: Non-interpolated command (0 expression slots) -> exact raw text match.
        if (slotCount == 0)
        {
            if (string.Equals(candidate.RawText, trimmedCommandText, StringComparison.Ordinal))
            {
                specificity = 0;
                isExactTemplate = true;
                return true;
            }

            return false;
        }

        // Case B: Pure dynamic-binding interpolation slots -> exact trailing read history + exact rendered match.
        if (!hasComplexSlot && bindingSlots is not null)
        {
            if (recentReads.Count < bindingSlots.Count)
            {
                return false;
            }

            var tailStart = recentReads.Count - bindingSlots.Count;
            var hasBoolSlot = false;
            for (var k = 0; k < bindingSlots.Count; k++)
            {
                var rec = recentReads[tailStart + k];
                if (!string.Equals(rec.VariableName, bindingSlots[k], StringComparison.Ordinal))
                {
                    return false;
                }

                if (NarrativeValue.UnwrapRuntimeValue(rec.Value) is bool)
                {
                    hasBoolSlot = true;
                }
            }

            var rendered = RenderTemplate(parts, recentReads, tailStart, lowerCaseBool: false);
            if (MatchesRawOrTrimmed(rendered, rawCommandText, trimmedCommandText)
                || (hasBoolSlot && MatchesRawOrTrimmed(RenderTemplate(parts, recentReads, tailStart, lowerCaseBool: true), rawCommandText, trimmedCommandText)))
            {
                specificity = bindingSlots.Count;
                isExactTemplate = true;
                return true;
            }

            return false;
        }

        // Case C: Mixed template containing complex expression slots -> match literal parts in order and dynamic reads.
        if (!MatchesTemplateLiteralsInOrder(parts, trimmedCommandText))
        {
            return false;
        }

        if (bindingSlots is not null && !MatchesReadsSubsequence(recentReads, bindingSlots))
        {
            return false;
        }

        specificity = bindingSlots?.Count ?? 0;
        isExactTemplate = false;
        return true;
    }

    private static string RenderTemplate(
        IReadOnlyList<NarrativeCommandTemplatePart> parts,
        IReadOnlyList<VariableReadRecord> recentReads,
        int tailStart,
        bool lowerCaseBool)
    {
        var sb = new StringBuilder();
        var slotIdx = 0;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (!part.IsExpressionSlot)
            {
                sb.Append(part.LiteralText);
            }
            else
            {
                var formatted = NarrativeDynamicBindingResolver.FormatYarnCommandInterpolation(
                    recentReads[tailStart + slotIdx++].Value);
                if (lowerCaseBool && (formatted == "True" || formatted == "False"))
                {
                    formatted = formatted == "True" ? "true" : "false";
                }

                sb.Append(formatted);
            }
        }

        return sb.ToString();
    }

    private static bool MatchesRawOrTrimmed(string rendered, string rawCommandText, string trimmedCommandText) =>
        string.Equals(rendered, rawCommandText, StringComparison.Ordinal)
        || string.Equals(rendered.Trim(), trimmedCommandText, StringComparison.Ordinal);

    private static bool MatchesTemplateLiteralsInOrder(
        IReadOnlyList<NarrativeCommandTemplatePart> parts,
        string trimmedCommandText)
    {
        var pos = 0;
        var lastPartIdx = parts.Count - 1;
        for (var i = 0; i < parts.Count; i++)
        {
            var part = parts[i];
            if (part.IsExpressionSlot || string.IsNullOrEmpty(part.LiteralText))
            {
                continue;
            }

            var literal = part.LiteralText;
            if (i == 0)
            {
                literal = literal.TrimStart();
                if (!trimmedCommandText.AsSpan(pos).StartsWith(literal.AsSpan(), StringComparison.Ordinal))
                {
                    return false;
                }

                pos += literal.Length;
            }
            else if (i == lastPartIdx)
            {
                literal = literal.TrimEnd();
                if (!trimmedCommandText.AsSpan(pos).EndsWith(literal.AsSpan(), StringComparison.Ordinal))
                {
                    return false;
                }

                pos = trimmedCommandText.Length;
            }
            else
            {
                var foundIdx = trimmedCommandText.IndexOf(literal, pos, StringComparison.Ordinal);
                if (foundIdx < 0)
                {
                    return false;
                }

                pos = foundIdx + literal.Length;
            }
        }

        return true;
    }

    private static bool MatchesReadsSubsequence(
        IReadOnlyList<VariableReadRecord> recentReads,
        IReadOnlyList<string> expectedBindings)
    {
        var readIdx = 0;
        for (var i = 0; i < expectedBindings.Count; i++)
        {
            var found = false;
            while (readIdx < recentReads.Count)
            {
                if (string.Equals(recentReads[readIdx++].VariableName, expectedBindings[i], StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                return false;
            }
        }

        return true;
    }
}
