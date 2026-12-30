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
/// Tokenizes Yarn runtime <see cref="Command.Text"/> and binds strongly typed arguments against
/// <see cref="NarrativeSchemaRegistry"/> and <see cref="NarrativeTrackingVariableStore"/> without using Yarn 3's buggy
/// <c>StructuredCommandParser.ParseResult.IsValid</c>.
/// </summary>
internal static class NarrativeRuntimeCommandParser
{
    public static RuntimeCommandResolution Resolve(
        string rawCommandText,
        NarrativeCommandToken receiptToken,
        bool isSkipMode,
        string nodeTitle,
        NarrativeNodeMetadata? nodeMetadata,
        ref int nodeCommandCursor,
        NarrativeSchemaRegistry? schema,
        NarrativeTrackingVariableStore variableStorage,
        IReferenceCatalog? referenceCatalog)
    {
        var trimmed = rawCommandText?.Trim() ?? string.Empty;
        var defaultDoc = nodeMetadata?.DocumentName ?? string.Empty;
        var defaultLine = nodeMetadata?.BodyStartLine ?? 0;

        if (!TryTokenize(trimmed, out var tokens, out var tokenizeError))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    tokenizeError ?? "Failed to parse narrative command text.",
                    defaultDoc,
                    defaultLine,
                    column: defaultLine > 0 ? 1 : 0,
                    nodeTitle: nodeTitle),
                MatchedInvocation: null);
        }

        if (tokens.Count == 0 || tokens[0].IsQuoted || string.IsNullOrWhiteSpace(tokens[0].Text))
        {
            return new RuntimeCommandResolution(
                Payload: null,
                ErrorDiagnostic: new NarrativeDiagnostic(
                    NarrativeDiagnosticSeverity.Error,
                    NarrativeDiagnosticCodes.RuntimeCommandInvalid,
                    "Command statement cannot be empty or start with a quoted string.",
                    defaultDoc,
                    defaultLine,
                    column: defaultLine > 0 ? 1 : 0,
                    nodeTitle: nodeTitle),
                MatchedInvocation: null);
        }

        var commandName = tokens[0].Text;
        var argTokens = tokens.GetRange(1, tokens.Count - 1);
        var matchedInvocation = MatchInvocation(nodeMetadata, commandName, trimmed, argTokens, ref nodeCommandCursor);

        var documentName = matchedInvocation?.DocumentName ?? defaultDoc;
        var sourceLine = matchedInvocation?.Line ?? defaultLine;
        var sourceColumn = matchedInvocation?.Column ?? (sourceLine > 0 ? 1 : 0);

        if (schema is null)
        {
            var inferredArgs = new List<NarrativeValue>(argTokens.Count);
            foreach (var tok in argTokens)
            {
                inferredArgs.Add(InferTokenValue(tok, variableStorage));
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

        if (!schema.TryGetCommand(commandName, out var cmdSchema))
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
                    if (!TryResolveDynamicBinding(
                        bindingName,
                        param.Type,
                        schema,
                        variableStorage,
                        nodeMetadata,
                        referenceCatalog,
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
            if (!token.IsQuoted && IsVariableReference(token.Text))
            {
                dynamicBindingName = token.Text;
            }
            else if (sourceArg is not null && sourceArg.Kind == NarrativeInvocationArgumentKind.DynamicBinding)
            {
                dynamicBindingName = sourceArg.StringValue ?? sourceArg.RawText;
            }

            if (dynamicBindingName is not null)
            {
                if (!TryResolveDynamicBinding(
                    dynamicBindingName,
                    param.Type,
                    schema,
                    variableStorage,
                    nodeMetadata,
                    referenceCatalog,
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

                        var esc = text[i++];
                        sb.Append(esc switch
                        {
                            'n' => '\n',
                            'r' => '\r',
                            't' => '\t',
                            '"' => '"',
                            '\\' => '\\',
                            _ => esc,
                        });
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
                    && float.IsFinite(asFloat)
                    && MathF.Truncate(asFloat) == asFloat
                    && asFloat >= int.MinValue
                    && asFloat <= int.MaxValue)
                {
                    value = NarrativeValue.FromInt((int)asFloat);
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

    internal static bool TryResolveDynamicBinding(
        string variableName,
        NarrativeValueType expectedType,
        NarrativeSchemaRegistry? schema,
        NarrativeTrackingVariableStore variableStorage,
        NarrativeNodeMetadata? nodeMetadata,
        IReferenceCatalog? referenceCatalog,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        var isRegisteredBinding = schema?.TryGetDynamicBinding(variableName, out _) == true;
        if (isRegisteredBinding && !variableStorage.IsExplicitlyBound(variableName))
        {
            errorMessage = $"dynamic binding '{variableName}' is missing.";
            return false;
        }

        if (variableStorage.TryGetTypedValue(variableName, out var typedVal))
        {
            if (!typedVal.IsValid)
            {
                errorMessage = $"dynamic binding '{variableName}' has an invalid value.";
                return false;
            }

            if (expectedType.IsReferenceDomain)
            {
                string refId;
                if (typedVal.ValueType.IsReferenceDomain)
                {
                    if (typedVal.ValueType.ReferenceDomain != expectedType.ReferenceDomain)
                    {
                        errorMessage = $"dynamic binding '{variableName}' has reference domain '{typedVal.ValueType.ReferenceDomain.Value}', expected '{expectedType.ReferenceDomain.Value}'.";
                        return false;
                    }

                    refId = typedVal.AsString();
                }
                else if (typedVal.ValueType == NarrativeValueType.String)
                {
                    refId = typedVal.AsString();
                    if (string.IsNullOrWhiteSpace(refId))
                    {
                        errorMessage = $"dynamic binding '{variableName}' for domain '{expectedType.ReferenceDomain.Value}' is empty or whitespace.";
                        return false;
                    }
                }
                else
                {
                    errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected reference domain '{expectedType.ReferenceDomain.Value}'.";
                    return false;
                }

                if (!TryValidateRuntimeReferenceCatalog(
                    variableName,
                    expectedType.ReferenceDomain,
                    refId,
                    schema,
                    nodeMetadata,
                    referenceCatalog,
                    out errorMessage))
                {
                    return false;
                }

                value = NarrativeValue.FromReference(expectedType.ReferenceDomain, refId);
                return true;
            }

            return TryConvertTypedScalarBinding(variableName, typedVal, expectedType, out value, out errorMessage);
        }

        if (!variableStorage.TryGetValue<object>(variableName, out var raw) || raw is null)
        {
            errorMessage = $"dynamic binding '{variableName}' is missing.";
            return false;
        }

        if (expectedType.IsReferenceDomain)
        {
            if (raw is string refId && !string.IsNullOrWhiteSpace(refId))
            {
                if (!TryValidateRuntimeReferenceCatalog(
                    variableName,
                    expectedType.ReferenceDomain,
                    refId,
                    schema,
                    nodeMetadata,
                    referenceCatalog,
                    out errorMessage))
                {
                    return false;
                }

                value = NarrativeValue.FromReference(expectedType.ReferenceDomain, refId);
                return true;
            }

            errorMessage = $"dynamic binding '{variableName}' for domain '{expectedType.ReferenceDomain.Value}' is missing or empty.";
            return false;
        }

        switch (expectedType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                if (raw is bool b)
                {
                    value = NarrativeValue.FromBool(b);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' is not a Bool.";
                return false;

            case NarrativeScalarType.Int:
                if (raw is int iVal)
                {
                    value = NarrativeValue.FromInt(iVal);
                    return true;
                }

                if (raw is float numInt
                    && float.IsFinite(numInt)
                    && MathF.Truncate(numInt) == numInt
                    && numInt >= int.MinValue
                    && numInt <= int.MaxValue)
                {
                    value = NarrativeValue.FromInt((int)numInt);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' is not an integral number.";
                return false;

            case NarrativeScalarType.Float:
                if (raw is float numFloat && float.IsFinite(numFloat))
                {
                    value = NarrativeValue.FromFloat(numFloat);
                    return true;
                }

                if (raw is int numIntToFloat)
                {
                    value = NarrativeValue.FromFloat(numIntToFloat);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' is not a finite number.";
                return false;

            case NarrativeScalarType.String:
                if (raw is string str)
                {
                    value = NarrativeValue.FromString(str);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' is not a String.";
                return false;

            default:
                errorMessage = $"unsupported dynamic binding type '{expectedType}'.";
                return false;
        }
    }

    private static bool TryConvertTypedScalarBinding(
        string variableName,
        NarrativeValue typedVal,
        NarrativeValueType expectedType,
        out NarrativeValue value,
        out string errorMessage)
    {
        value = NarrativeValue.Invalid;
        errorMessage = string.Empty;

        switch (expectedType.ScalarType)
        {
            case NarrativeScalarType.Bool:
                if (typedVal.TryGetBool(out var b))
                {
                    value = NarrativeValue.FromBool(b);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Bool.";
                return false;

            case NarrativeScalarType.Int:
                if (typedVal.TryGetInt(out var i))
                {
                    value = NarrativeValue.FromInt(i);
                    return true;
                }

                if (typedVal.ValueType == NarrativeValueType.Float
                    && typedVal.TryGetFloat(out var fInt)
                    && float.IsFinite(fInt)
                    && MathF.Truncate(fInt) == fInt
                    && fInt >= int.MinValue
                    && fInt <= int.MaxValue)
                {
                    value = NarrativeValue.FromInt((int)fInt);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Int.";
                return false;

            case NarrativeScalarType.Float:
                if (typedVal.TryGetFloat(out var f) && float.IsFinite(f))
                {
                    value = NarrativeValue.FromFloat(f);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected Float.";
                return false;

            case NarrativeScalarType.String:
                if (typedVal.ValueType == NarrativeValueType.String && typedVal.TryGetString(out var s))
                {
                    value = NarrativeValue.FromString(s);
                    return true;
                }

                errorMessage = $"dynamic binding '{variableName}' has type '{typedVal.ValueType}', expected String.";
                return false;

            default:
                errorMessage = $"unsupported dynamic binding type '{expectedType}'.";
                return false;
        }
    }

    private static bool TryValidateRuntimeReferenceCatalog(
        string variableName,
        NarrativeReferenceDomainId domainId,
        string referenceId,
        NarrativeSchemaRegistry? schema,
        NarrativeNodeMetadata? nodeMetadata,
        IReferenceCatalog? referenceCatalog,
        out string errorMessage)
    {
        errorMessage = string.Empty;
        if (referenceCatalog is null || schema is null || !schema.TryGetReferenceDomain(domainId, out var domainSpec))
        {
            return true;
        }

        var trimmedId = referenceId.Trim();
        if (domainSpec.ScopeMode == NarrativeReferenceScopeMode.Global)
        {
            if (!referenceCatalog.ContainsGlobal(domainId, trimmedId))
            {
                errorMessage = $"dynamic binding '{variableName}' resolved to unknown global reference '{trimmedId}' in domain '{domainId.Value}'.";
                return false;
            }

            return true;
        }

        if (domainSpec.ScopeMode == NarrativeReferenceScopeMode.ScopedByHeader && domainSpec.ScopeHeaderKey is not null)
        {
            if (nodeMetadata is null || !nodeMetadata.ScopeHeaders.TryGetValue(domainSpec.ScopeHeaderKey, out var scopeValue))
            {
                errorMessage = $"dynamic binding '{variableName}' cannot be verified in scoped domain '{domainId.Value}' because node header '{domainSpec.ScopeHeaderKey}' is missing.";
                return false;
            }

            if (!referenceCatalog.ContainsScoped(domainId, domainSpec.ScopeHeaderKey, scopeValue, trimmedId))
            {
                errorMessage = $"dynamic binding '{variableName}' resolved to unknown scoped reference '{trimmedId}' in domain '{domainId.Value}' ({domainSpec.ScopeHeaderKey}='{scopeValue}').";
                return false;
            }
        }

        return true;
    }

    private static NarrativeValue InferTokenValue(RuntimeCommandToken token, IVariableStorage variableStorage)
    {
        if (token.IsQuoted)
        {
            return NarrativeValue.FromString(token.Text);
        }

        if (IsVariableReference(token.Text)
            && variableStorage.TryGetValue<object>(token.Text, out var raw)
            && raw is not null)
        {
            switch (raw)
            {
                case bool b:
                    return NarrativeValue.FromBool(b);
                case int iv:
                    return NarrativeValue.FromInt(iv);
                case float f when float.IsFinite(f):
                    return NarrativeValue.FromFloat(f);
                case string s:
                    return NarrativeValue.FromString(s);
            }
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
        string commandName,
        string rawCommandText,
        List<RuntimeCommandToken> argTokens,
        ref int cursor)
    {
        if (nodeMetadata is null || nodeMetadata.Commands.Count == 0)
        {
            return null;
        }

        var commands = nodeMetadata.Commands;
        var count = commands.Count;
        var start = cursor >= 0 && cursor < count ? cursor : 0;

        // Pass 1: exact raw text match (handles non-interpolated commands deterministically).
        for (var offset = 0; offset < count; offset++)
        {
            var idx = (start + offset) % count;
            var candidate = commands[idx];
            if (string.Equals(candidate.CommandName, commandName, StringComparison.Ordinal)
                && string.Equals(candidate.RawText, rawCommandText, StringComparison.Ordinal))
            {
                cursor = (idx + 1) % count;
                return candidate;
            }
        }

        // Pass 2: match by command name + arity + static non-interpolated arguments (handles braced {$var} interpolation).
        for (var offset = 0; offset < count; offset++)
        {
            var idx = (start + offset) % count;
            var candidate = commands[idx];
            if (!string.Equals(candidate.CommandName, commandName, StringComparison.Ordinal))
            {
                continue;
            }

            if (candidate.Arguments.Count != argTokens.Count)
            {
                continue;
            }

            if (MatchesStaticArguments(candidate, argTokens))
            {
                cursor = (idx + 1) % count;
                return candidate;
            }
        }

        // Pass 2.5: match interpolated commands where an empty/whitespace braced dynamic binding collapsed a token.
        for (var offset = 0; offset < count; offset++)
        {
            var idx = (start + offset) % count;
            var candidate = commands[idx];
            if (!string.Equals(candidate.CommandName, commandName, StringComparison.Ordinal)
                || argTokens.Count >= candidate.Arguments.Count)
            {
                continue;
            }

            if (candidate.Arguments.Any(static a => a.IsInterpolated && a.Kind == NarrativeInvocationArgumentKind.DynamicBinding)
                && MatchesStaticSubsequence(candidate, argTokens))
            {
                cursor = (idx + 1) % count;
                return candidate;
            }
        }

        // Pass 3: fallback to next command with matching name.
        for (var offset = 0; offset < count; offset++)
        {
            var idx = (start + offset) % count;
            var candidate = commands[idx];
            if (string.Equals(candidate.CommandName, commandName, StringComparison.Ordinal))
            {
                cursor = (idx + 1) % count;
                return candidate;
            }
        }

        return null;
    }

    private static bool MatchesStaticArguments(
        NarrativeCommandInvocation candidate,
        List<RuntimeCommandToken> argTokens)
    {
        for (var i = 0; i < candidate.Arguments.Count; i++)
        {
            var authored = candidate.Arguments[i];
            if (authored.IsInterpolated
                || authored.Kind is NarrativeInvocationArgumentKind.DynamicBinding or NarrativeInvocationArgumentKind.Expression)
            {
                continue;
            }

            var runtime = argTokens[i].Text;
            var matched = authored.Kind switch
            {
                NarrativeInvocationArgumentKind.StringLiteral =>
                    string.Equals(authored.StringValue, runtime, StringComparison.Ordinal),
                NarrativeInvocationArgumentKind.BoolLiteral =>
                    bool.TryParse(runtime, out var b) && b == authored.BoolValue,
                NarrativeInvocationArgumentKind.IntLiteral =>
                    int.TryParse(runtime, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var iv)
                    && iv == authored.IntValue,
                NarrativeInvocationArgumentKind.FloatLiteral =>
                    float.TryParse(runtime, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv)
                    && authored.FloatValue.HasValue
                    && MathF.Abs(fv - authored.FloatValue.Value) < 1e-5f,
                _ => true,
            };

            if (!matched)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesStaticSubsequence(
        NarrativeCommandInvocation candidate,
        List<RuntimeCommandToken> argTokens)
    {
        var tokenIdx = 0;
        for (var i = 0; i < candidate.Arguments.Count; i++)
        {
            var authored = candidate.Arguments[i];
            if (authored.IsInterpolated
                || authored.Kind is NarrativeInvocationArgumentKind.DynamicBinding or NarrativeInvocationArgumentKind.Expression)
            {
                continue;
            }

            var found = false;
            while (tokenIdx < argTokens.Count)
            {
                var runtime = argTokens[tokenIdx++].Text;
                var matched = authored.Kind switch
                {
                    NarrativeInvocationArgumentKind.StringLiteral =>
                        string.Equals(authored.StringValue, runtime, StringComparison.Ordinal),
                    NarrativeInvocationArgumentKind.BoolLiteral =>
                        bool.TryParse(runtime, out var b) && b == authored.BoolValue,
                    NarrativeInvocationArgumentKind.IntLiteral =>
                        int.TryParse(runtime, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var iv)
                        && iv == authored.IntValue,
                    NarrativeInvocationArgumentKind.FloatLiteral =>
                        float.TryParse(runtime, NumberStyles.Float, CultureInfo.InvariantCulture, out var fv)
                        && authored.FloatValue.HasValue
                        && MathF.Abs(fv - authored.FloatValue.Value) < 1e-5f,
                    _ => true,
                };

                if (matched)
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

    internal static bool IsVariableReference(string token)
    {
        if (token.Length < 2 || token[0] != '$')
        {
            return false;
        }

        if (!(char.IsLetter(token[1]) || token[1] == '_'))
        {
            return false;
        }

        for (var i = 2; i < token.Length; i++)
        {
            if (!(char.IsLetterOrDigit(token[i]) || token[i] == '_'))
            {
                return false;
            }
        }

        return true;
    }
}
