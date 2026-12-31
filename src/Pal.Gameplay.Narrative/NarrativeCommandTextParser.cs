using System.Globalization;
using System.Text;
using Antlr4.Runtime.Tree;
using Yarn.Compiler;

namespace Pal.Gameplay.Narrative;

internal sealed record ParsedInvocationArgument(
    NarrativeInvocationArgument Argument,
    YarnSpinnerParser.ExpressionContext? ExpressionContext);

internal sealed record CommandSyntaxError(string Message, int Line, int Column);

internal sealed record ParsedCommandStatement(
    string CommandName,
    IReadOnlyList<ParsedInvocationArgument> Arguments,
    IReadOnlyList<CommandSyntaxError> SyntaxErrors,
    IReadOnlyList<NarrativeCommandTemplatePart> TemplateParts);

/// <summary>
/// Parses Yarn Spinner 3 command statements (<c>Command_formatted_textContext</c>) and Yarn expressions
/// into strongly classified arguments with exact 1-based line and column coordinates.
/// </summary>
internal static class NarrativeCommandTextParser
{
    private readonly record struct PositionedChar(char Char, int Line, int Column);

    private abstract record CommandSegment;

    private sealed record TextSegment(List<PositionedChar> Chars) : CommandSegment;

    private sealed record ExpressionSegment(
        YarnSpinnerParser.ExpressionContext Expression,
        int Line,
        int Column) : CommandSegment;

    public static ParsedCommandStatement ParseCommand(YarnSpinnerParser.Command_statementContext cmdCtx)
    {
        ArgumentNullException.ThrowIfNull(cmdCtx);

        var cmdLine = Math.Max(1, cmdCtx.Start?.Line ?? 1);
        var cmdColumn = Math.Max(1, (cmdCtx.Start?.Column ?? 0) + 1);
        var formatted = cmdCtx.command_formatted_text();
        if (formatted is null || formatted.ChildCount == 0)
        {
            return new ParsedCommandStatement(
                string.Empty,
                [],
                [new CommandSyntaxError("Command statement cannot be empty.", cmdLine, cmdColumn)],
                []);
        }

        // Coalesce adjacent COMMAND_TEXT terminal tokens (Yarn 3 lexer emits COMMAND_TEXT character-by-character)
        // while preserving exact 1-based (Line, Column) coordinates for every character.
        var segments = BuildSegments(formatted, cmdLine);
        var templateParts = BuildTemplateParts(segments);

        string? commandName = null;
        var args = new List<ParsedInvocationArgument>();
        var errors = new List<CommandSyntaxError>();

        var inQuotedString = false;
        var quoteStartLine = cmdLine;
        var quoteStartCol = cmdColumn;
        var quoteBuffer = new StringBuilder();
        var quoteRawBuffer = new StringBuilder();
        var quoteHasInterpolation = false;
        var quoteHasLiteralChars = false;
        var quoteExpressionCount = 0;
        ExpressionSegment? singleQuoteExpression = null;
        var pendingTokenGluedToNext = false;

        foreach (var segment in segments)
        {
            if (segment is ExpressionSegment exprSeg)
            {
                if (inQuotedString)
                {
                    quoteHasInterpolation = true;
                    quoteExpressionCount++;
                    singleQuoteExpression = quoteExpressionCount == 1 ? exprSeg : null;
                    quoteRawBuffer.Append('{').Append(exprSeg.Expression.GetText()).Append('}');
                    continue;
                }

                if (commandName is null)
                {
                    errors.Add(new CommandSyntaxError(
                        "Command name cannot be an interpolated runtime expression.",
                        exprSeg.Line,
                        exprSeg.Column));
                    commandName = string.Empty;
                    continue;
                }

                if (pendingTokenGluedToNext && args.Count > 0)
                {
                    var prev = args[^1].Argument;
                    var combinedRaw = prev.RawText + "{" + exprSeg.Expression.GetText() + "}";
                    args[^1] = new ParsedInvocationArgument(
                        new NarrativeInvocationArgument(
                            NarrativeInvocationArgumentKind.Expression,
                            combinedRaw,
                            prev.Line,
                            prev.Column,
                            isInterpolated: true),
                        ExpressionContext: null);
                    pendingTokenGluedToNext = true;
                    continue;
                }

                args.Add(ParseExpressionArgument(exprSeg.Expression, isInterpolated: true));
                pendingTokenGluedToNext = true;
                continue;
            }

            if (segment is not TextSegment textSeg)
            {
                continue;
            }

            var chars = textSeg.Chars;
            var idx = 0;

            while (idx < chars.Count)
            {
                if (inQuotedString)
                {
                    var current = chars[idx];
                    quoteRawBuffer.Append(current.Char);

                    if (current.Char == '\\' && idx + 1 < chars.Count)
                    {
                        var next = chars[idx + 1];
                        quoteRawBuffer.Append(next.Char);
                        quoteBuffer.Append(NarrativeSyntaxHelpers.UnescapeChar(next.Char));
                        quoteHasLiteralChars = true;
                        idx += 2;
                        continue;
                    }

                    if (current.Char == '"')
                    {
                        idx++;
                        inQuotedString = false;

                        var raw = quoteRawBuffer.ToString();
                        if (commandName is null)
                        {
                            errors.Add(new CommandSyntaxError(
                                "Command name cannot be a quoted string literal.",
                                quoteStartLine,
                                quoteStartCol));
                            commandName = string.Empty;
                        }
                        else if (quoteHasInterpolation
                            && quoteExpressionCount == 1
                            && !quoteHasLiteralChars
                            && singleQuoteExpression is not null)
                        {
                            var innerParsed = ParseExpressionArgument(singleQuoteExpression.Expression, isInterpolated: true);
                            var innerArg = innerParsed.Argument;
                            args.Add(new ParsedInvocationArgument(
                                new NarrativeInvocationArgument(
                                    innerArg.Kind,
                                    raw,
                                    quoteStartLine,
                                    quoteStartCol,
                                    stringValue: innerArg.StringValue,
                                    boolValue: innerArg.BoolValue,
                                    intValue: innerArg.IntValue,
                                    floatValue: innerArg.FloatValue,
                                    isInterpolated: true),
                                innerParsed.ExpressionContext));
                        }
                        else if (quoteHasInterpolation)
                        {
                            args.Add(new ParsedInvocationArgument(
                                new NarrativeInvocationArgument(
                                    NarrativeInvocationArgumentKind.Expression,
                                    raw,
                                    quoteStartLine,
                                    quoteStartCol,
                                    isInterpolated: true),
                                ExpressionContext: null));
                        }
                        else
                        {
                            args.Add(new ParsedInvocationArgument(
                                new NarrativeInvocationArgument(
                                    NarrativeInvocationArgumentKind.StringLiteral,
                                    raw,
                                    quoteStartLine,
                                    quoteStartCol,
                                    stringValue: quoteBuffer.ToString()),
                                ExpressionContext: null));
                        }

                        quoteBuffer.Clear();
                        quoteRawBuffer.Clear();
                        quoteHasInterpolation = false;
                        quoteHasLiteralChars = false;
                        quoteExpressionCount = 0;
                        singleQuoteExpression = null;
                        pendingTokenGluedToNext = false;
                        continue;
                    }

                    quoteBuffer.Append(current.Char);
                    quoteHasLiteralChars = true;
                    idx++;
                    continue;
                }

                // Skip whitespace outside quoted strings
                if (char.IsWhiteSpace(chars[idx].Char))
                {
                    pendingTokenGluedToNext = false;
                    while (idx < chars.Count && char.IsWhiteSpace(chars[idx].Char))
                    {
                        idx++;
                    }

                    continue;
                }

                // Start of quoted string literal
                if (chars[idx].Char == '"')
                {
                    inQuotedString = true;
                    quoteStartLine = chars[idx].Line;
                    quoteStartCol = chars[idx].Column;
                    quoteBuffer.Clear();
                    quoteRawBuffer.Clear();
                    quoteRawBuffer.Append('"');
                    quoteHasInterpolation = false;
                    quoteHasLiteralChars = false;
                    quoteExpressionCount = 0;
                    singleQuoteExpression = null;
                    idx++;
                    continue;
                }

                // Unquoted token
                var tokenStartIdx = idx;
                var tokenStartLine = chars[idx].Line;
                var tokenStartCol = chars[idx].Column;
                var tokenBuilder = new StringBuilder();
                while (idx < chars.Count && !char.IsWhiteSpace(chars[idx].Char) && chars[idx].Char != '"')
                {
                    tokenBuilder.Append(chars[idx].Char);
                    idx++;
                }

                var tokenText = tokenBuilder.ToString();
                var reachedEndOfSegmentWithoutWhitespace = idx == chars.Count;

                if (pendingTokenGluedToNext && args.Count > 0 && tokenStartIdx == 0)
                {
                    var prev = args[^1].Argument;
                    args[^1] = new ParsedInvocationArgument(
                        new NarrativeInvocationArgument(
                            NarrativeInvocationArgumentKind.Expression,
                            prev.RawText + tokenText,
                            prev.Line,
                            prev.Column,
                            isInterpolated: true),
                        ExpressionContext: null);
                    pendingTokenGluedToNext = reachedEndOfSegmentWithoutWhitespace;
                    continue;
                }

                if (commandName is null)
                {
                    if (tokenText.StartsWith('$'))
                    {
                        errors.Add(new CommandSyntaxError(
                            $"Command name '{tokenText}' cannot be a variable reference.",
                            tokenStartLine,
                            tokenStartCol));
                        commandName = string.Empty;
                    }
                    else
                    {
                        commandName = tokenText;
                    }

                    pendingTokenGluedToNext = false;
                    continue;
                }

                var parsedArg = ClassifyBareCommandToken(tokenText, tokenStartLine, tokenStartCol, errors);
                if (parsedArg is not null)
                {
                    args.Add(parsedArg);
                }

                pendingTokenGluedToNext = reachedEndOfSegmentWithoutWhitespace;
            }
        }

        if (inQuotedString)
        {
            errors.Add(new CommandSyntaxError(
                "Unterminated string literal in command statement.",
                quoteStartLine,
                quoteStartCol));
        }

        if (commandName is null)
        {
            errors.Add(new CommandSyntaxError("Command statement is missing a command name.", cmdLine, cmdColumn));
            commandName = string.Empty;
        }

        return new ParsedCommandStatement(commandName, args, errors, templateParts);
    }

    public static ParsedInvocationArgument ParseExpressionArgument(
        YarnSpinnerParser.ExpressionContext expr,
        bool isInterpolated = false)
    {
        ArgumentNullException.ThrowIfNull(expr);

        var line = Math.Max(1, expr.Start?.Line ?? 1);
        var column = Math.Max(1, (expr.Start?.Column ?? 0) + 1);
        var rawText = expr.GetText();

        var unwrapped = UnwrapParens(expr);
        switch (unwrapped)
        {
            case YarnSpinnerParser.ExpValueContext valCtx:
            {
                var value = valCtx.value();
                switch (value)
                {
                    case YarnSpinnerParser.ValueTrueContext:
                        return new ParsedInvocationArgument(
                            new NarrativeInvocationArgument(
                                NarrativeInvocationArgumentKind.BoolLiteral,
                                rawText,
                                line,
                                column,
                                boolValue: true,
                                isInterpolated: isInterpolated),
                            unwrapped);

                    case YarnSpinnerParser.ValueFalseContext:
                        return new ParsedInvocationArgument(
                            new NarrativeInvocationArgument(
                                NarrativeInvocationArgumentKind.BoolLiteral,
                                rawText,
                                line,
                                column,
                                boolValue: false,
                                isInterpolated: isInterpolated),
                            unwrapped);

                    case YarnSpinnerParser.ValueNumberContext numCtx:
                    {
                        var numText = numCtx.NUMBER()?.GetText() ?? rawText;
                        return CreateNumberArgument(numText, rawText, line, column, isInterpolated, unwrapped);
                    }

                    case YarnSpinnerParser.ValueStringContext strCtx:
                    {
                        var literalRaw = strCtx.STRING()?.GetText() ?? rawText;
                        var unquoted = UnquoteYarnString(literalRaw);
                        return new ParsedInvocationArgument(
                            new NarrativeInvocationArgument(
                                NarrativeInvocationArgumentKind.StringLiteral,
                                rawText,
                                line,
                                column,
                                stringValue: unquoted,
                                isInterpolated: isInterpolated),
                            unwrapped);
                    }

                    case YarnSpinnerParser.ValueVarContext varCtx:
                    {
                        var varName = varCtx.variable()?.VAR_ID()?.GetText() ?? rawText;
                        return new ParsedInvocationArgument(
                            new NarrativeInvocationArgument(
                                NarrativeInvocationArgumentKind.DynamicBinding,
                                rawText,
                                line,
                                column,
                                stringValue: varName,
                                isInterpolated: isInterpolated),
                            unwrapped);
                    }
                }

                break;
            }

            case YarnSpinnerParser.ExpNegativeContext negCtx:
            {
                var inner = negCtx.expression() is not null ? UnwrapParens(negCtx.expression()) : null;
                if (inner is YarnSpinnerParser.ExpValueContext innerVal
                    && innerVal.value() is YarnSpinnerParser.ValueNumberContext numCtx)
                {
                    var numText = "-" + (numCtx.NUMBER()?.GetText() ?? string.Empty);
                    return CreateNumberArgument(numText, rawText, line, column, isInterpolated, unwrapped);
                }

                break;
            }
        }

        return new ParsedInvocationArgument(
            new NarrativeInvocationArgument(
                NarrativeInvocationArgumentKind.Expression,
                rawText,
                line,
                column,
                isInterpolated: isInterpolated),
            unwrapped);
    }

    private static List<CommandSegment> BuildSegments(
        YarnSpinnerParser.Command_formatted_textContext formatted,
        int fallbackLine)
    {
        var segments = new List<CommandSegment>();
        TextSegment? currentText = null;

        for (var i = 0; i < formatted.ChildCount; i++)
        {
            var child = formatted.GetChild(i);

            if (child is YarnSpinnerParser.ExpressionContext exprCtx)
            {
                currentText = null;
                var exprLine = Math.Max(1, exprCtx.Start?.Line ?? fallbackLine);
                var exprCol = Math.Max(1, (exprCtx.Start?.Column ?? 0) + 1);
                segments.Add(new ExpressionSegment(exprCtx, exprLine, exprCol));
                continue;
            }

            if (child is not ITerminalNode terminal)
            {
                continue;
            }

            var symbol = terminal.Symbol;
            if (symbol.Type == YarnSpinnerParser.EXPRESSION_START || symbol.Type == YarnSpinnerParser.EXPRESSION_END)
            {
                currentText = null;
                continue;
            }

            var text = symbol.Text ?? string.Empty;
            if (text.Length == 0)
            {
                continue;
            }

            if (currentText is null)
            {
                currentText = new TextSegment([]);
                segments.Add(currentText);
            }

            var line = Math.Max(1, symbol.Line);
            var col = Math.Max(1, symbol.Column + 1);
            foreach (var c in text)
            {
                currentText.Chars.Add(new PositionedChar(c, line, col));
                AdvancePosition(c, ref line, ref col);
            }
        }

        return segments;
    }

    private static ParsedInvocationArgument? ClassifyBareCommandToken(
        string tokenText,
        int line,
        int column,
        List<CommandSyntaxError> errors)
    {
        if (tokenText.StartsWith('$'))
        {
            if (NarrativeSyntaxHelpers.IsValidVariableReference(tokenText))
            {
                return new ParsedInvocationArgument(
                    new NarrativeInvocationArgument(
                        NarrativeInvocationArgumentKind.DynamicBinding,
                        tokenText,
                        line,
                        column,
                        stringValue: tokenText,
                        isInterpolated: false),
                    ExpressionContext: null);
            }

            errors.Add(new CommandSyntaxError(
                $"Invalid variable reference '{tokenText}' in command argument.",
                line,
                column));
            return null;
        }

        if (string.Equals(tokenText, "true", StringComparison.Ordinal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.BoolLiteral,
                    tokenText,
                    line,
                    column,
                    boolValue: true),
                ExpressionContext: null);
        }

        if (string.Equals(tokenText, "false", StringComparison.Ordinal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.BoolLiteral,
                    tokenText,
                    line,
                    column,
                    boolValue: false),
                ExpressionContext: null);
        }

        if (!tokenText.Contains('.')
            && int.TryParse(tokenText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var intVal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.IntLiteral,
                    tokenText,
                    line,
                    column,
                    intValue: intVal,
                    floatValue: intVal),
                ExpressionContext: null);
        }

        if (float.TryParse(tokenText, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatVal)
            && float.IsFinite(floatVal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.FloatLiteral,
                    tokenText,
                    line,
                    column,
                    floatValue: floatVal),
                ExpressionContext: null);
        }

        return new ParsedInvocationArgument(
            new NarrativeInvocationArgument(
                NarrativeInvocationArgumentKind.StringLiteral,
                tokenText,
                line,
                column,
                stringValue: tokenText),
            ExpressionContext: null);
    }

    private static ParsedInvocationArgument CreateNumberArgument(
        string numberText,
        string rawText,
        int line,
        int column,
        bool isInterpolated,
        YarnSpinnerParser.ExpressionContext exprCtx)
    {
        if (!numberText.Contains('.')
            && int.TryParse(numberText, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var intVal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.IntLiteral,
                    rawText,
                    line,
                    column,
                    intValue: intVal,
                    floatValue: intVal,
                    isInterpolated: isInterpolated),
                exprCtx);
        }

        if (float.TryParse(numberText, NumberStyles.Float, CultureInfo.InvariantCulture, out var floatVal)
            && float.IsFinite(floatVal))
        {
            return new ParsedInvocationArgument(
                new NarrativeInvocationArgument(
                    NarrativeInvocationArgumentKind.FloatLiteral,
                    rawText,
                    line,
                    column,
                    floatValue: floatVal,
                    isInterpolated: isInterpolated),
                exprCtx);
        }

        return new ParsedInvocationArgument(
            new NarrativeInvocationArgument(
                NarrativeInvocationArgumentKind.Expression,
                rawText,
                line,
                column,
                isInterpolated: isInterpolated),
            exprCtx);
    }

    private static List<NarrativeCommandTemplatePart> BuildTemplateParts(List<CommandSegment> segments)
    {
        var parts = new List<NarrativeCommandTemplatePart>(segments.Count);
        foreach (var segment in segments)
        {
            if (segment is TextSegment ts)
            {
                var sb = new StringBuilder(ts.Chars.Count);
                foreach (var pc in ts.Chars)
                {
                    sb.Append(pc.Char);
                }

                parts.Add(NarrativeCommandTemplatePart.Literal(sb.ToString()));
            }
            else if (segment is ExpressionSegment es)
            {
                var parsedExpr = ParseExpressionArgument(es.Expression, isInterpolated: true);
                if (parsedExpr.Argument.Kind == NarrativeInvocationArgumentKind.DynamicBinding
                    && !string.IsNullOrEmpty(parsedExpr.Argument.StringValue))
                {
                    parts.Add(NarrativeCommandTemplatePart.DynamicBinding(parsedExpr.Argument.StringValue));
                }
                else
                {
                    parts.Add(NarrativeCommandTemplatePart.Expression());
                }
            }
        }

        return parts;
    }

    private static YarnSpinnerParser.ExpressionContext UnwrapParens(YarnSpinnerParser.ExpressionContext expr)
    {
        var current = expr;
        while (current is YarnSpinnerParser.ExpParensContext parens && parens.expression() is not null)
        {
            current = parens.expression();
        }

        return current;
    }

    private static string UnquoteYarnString(string literal)
    {
        if (literal.Length >= 2 && literal[0] == '"' && literal[^1] == '"')
        {
            var sb = new StringBuilder(literal.Length - 2);
            for (var i = 1; i < literal.Length - 1; i++)
            {
                if (literal[i] == '\\' && i + 1 < literal.Length - 1)
                {
                    sb.Append(NarrativeSyntaxHelpers.UnescapeChar(literal[i + 1]));
                    i++;
                }
                else
                {
                    sb.Append(literal[i]);
                }
            }

            return sb.ToString();
        }

        return literal;
    }

    private static void AdvancePosition(char c, ref int line, ref int col)
    {
        if (c == '\n')
        {
            line++;
            col = 1;
        }
        else if (c != '\r')
        {
            col++;
        }
    }
}
