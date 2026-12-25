using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Pal.Analyzers;

/// <summary>Compile-time reliability guardrails (PAL0010):
/// forbids untyped empty catch {} outside Pal.Game.Editor and Windows-only
/// FileAttributes.Normal | FileAttributes.ReadOnly combinations.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class ReliabilityGuardAnalyzer : DiagnosticAnalyzer
{
    public const string SilentCatchAndPlatformAttrId = "PAL0010";

    public static readonly DiagnosticDescriptor SilentCatchAndPlatformAttrRule = new(
        id: SilentCatchAndPlatformAttrId,
        title: "Do not use untyped empty catch {} or Windows-only FileAttributes combinations",
        messageFormat: "违规事实：{0}。架构理由：{1} 自修复指引：{2}",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(SilentCatchAndPlatformAttrRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeCatchClause, SyntaxKind.CatchClause);
        context.RegisterSyntaxNodeAction(AnalyzeBitwiseOrFileAttributes, SyntaxKind.BitwiseOrExpression);
    }

    private static void AnalyzeCatchClause(SyntaxNodeAnalysisContext context)
    {
        var catchClause = (CatchClauseSyntax)context.Node;
        if (catchClause.Declaration is not null || catchClause.Filter is not null) return;
        if (catchClause.Block.Statements.Count != 0) return;

        string callerNs = AnalyzerSymbolHelpers.GetEnclosingNamespace(catchClause);
        if (string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)
            && AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor"))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            SilentCatchAndPlatformAttrRule,
            catchClause.CatchKeyword.GetLocation(),
            "使用了无类型的空 catch { } 静默吞没全部异常",
            "无类型空 catch 会掩盖测试断言异常、资源损坏与跨平台清理失败。",
            "请捕获具体异常类型（如 IOException），或在 IDisposable 清理中收集并抛出 AggregateException。"));
    }

    private static void AnalyzeBitwiseOrFileAttributes(SyntaxNodeAnalysisContext context)
    {
        var binary = (BinaryExpressionSyntax)context.Node;
        ITypeSymbol? exprType = context.SemanticModel.GetTypeInfo(binary, context.CancellationToken).Type;
        if (exprType?.ToDisplayString() != "System.IO.FileAttributes") return;

        bool hasNormal = false;
        bool hasReadOnly = false;
        foreach (IdentifierNameSyntax id in binary.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
        {
            if (context.SemanticModel.GetSymbolInfo(id, context.CancellationToken).Symbol is IFieldSymbol field
                && field.ContainingType?.ToDisplayString() == "System.IO.FileAttributes")
            {
                if (field.Name == "Normal") hasNormal = true;
                else if (field.Name == "ReadOnly") hasReadOnly = true;
            }
        }

        if (hasNormal && hasReadOnly)
        {
            context.ReportDiagnostic(Diagnostic.Create(
                SilentCatchAndPlatformAttrRule,
                binary.GetLocation(),
                "组合使用了 FileAttributes.Normal | FileAttributes.ReadOnly",
                "FileAttributes.Normal 仅在单独出现时有效，Linux/POSIX 文件系统会将其正规化为纯 ReadOnly，导致跨平台精确位断言失败。",
                "请单独使用 FileAttributes.ReadOnly，并用 HasFlag(FileAttributes.ReadOnly) 断言只读位。"));
        }
    }
}
