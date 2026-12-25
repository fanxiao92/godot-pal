using System;
using System.Collections.Immutable;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Pal.Analyzers;

/// <summary>Compile-time pure .NET boundary guardrail (PAL0017, ADR-0019):
/// forbids suppressing RS0030 via #pragma warning disable or SuppressMessageAttribute
/// in pure .NET assemblies.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PureBoundarySuppressionAnalyzer : DiagnosticAnalyzer
{
    public const string PureBoundarySuppressionForbiddenId = "PAL0017";

    private const string BannedApiRuleId = "RS0030";
    private const string SuppressMessageMetadataName = "System.Diagnostics.CodeAnalysis.SuppressMessageAttribute";

    private static readonly ImmutableHashSet<string> PureDotNetAssemblies = ImmutableHashSet.Create(
        StringComparer.Ordinal,
        "Pal.Core",
        "Pal.BattleSolver",
        "Pal.Core.UnitTests",
        "Pal.BattleSolver.UnitTests",
        "Pal.Extract.UnitTests");

    public static readonly DiagnosticDescriptor PureBoundarySuppressionForbiddenRule = new(
        id: PureBoundarySuppressionForbiddenId,
        title: "Do not suppress RS0030 in pure .NET assemblies",
        messageFormat: "违规事实：纯 .NET 程序集 {0} 中禁止通过 {1} 抑制 RS0030（禁用 API 规则）。架构理由：纯 .NET 核心与纯单测边界必须由编译期语义护栏（RS0030）完整兜底，任何局部或全局抑制都会绕过纯内存与确定性时间隔离（ADR-0019）。自修复指引：请移除该抑制并改用纯内存/确定性接口，或将宿主 I/O、进程及原生互操作代码移入 CLI、Game 或 Integration 工程。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(PureBoundarySuppressionForbiddenRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationStartAction(startContext =>
        {
            string? assemblyName = startContext.Compilation.AssemblyName;
            if (assemblyName is null || !PureDotNetAssemblies.Contains(assemblyName))
                return;

            INamedTypeSymbol? suppressMessageAttr = startContext.Compilation.GetTypeByMetadataName(SuppressMessageMetadataName);

            startContext.RegisterSyntaxTreeAction(treeContext =>
                AnalyzePragmaDirectives(treeContext, assemblyName));

            startContext.RegisterSyntaxNodeAction(
                nodeContext => AnalyzeAttribute(nodeContext, suppressMessageAttr, assemblyName),
                SyntaxKind.Attribute);
        });
    }

    private static void AnalyzePragmaDirectives(SyntaxTreeAnalysisContext context, string assemblyName)
    {
        SyntaxNode root = context.Tree.GetRoot(context.CancellationToken);
        if (!root.ContainsDirectives)
            return;

        for (DirectiveTriviaSyntax? directive = root.GetFirstDirective();
             directive is not null;
             directive = directive.GetNextDirective())
        {
            if (directive is not PragmaWarningDirectiveTriviaSyntax pragma)
                continue;

            if (!pragma.DisableOrRestoreKeyword.IsKind(SyntaxKind.DisableKeyword))
                continue;

            if (pragma.ErrorCodes.Count == 0)
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    PureBoundarySuppressionForbiddenRule,
                    pragma.GetLocation(),
                    assemblyName,
                    "#pragma warning disable（无编号全量屏蔽）"));
                continue;
            }

            foreach (ExpressionSyntax errorCode in pragma.ErrorCodes)
            {
                if (string.Equals(errorCode.ToString().Trim(), BannedApiRuleId, StringComparison.OrdinalIgnoreCase))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        PureBoundarySuppressionForbiddenRule,
                        errorCode.GetLocation(),
                        assemblyName,
                        "#pragma warning disable RS0030"));
                }
            }
        }
    }

    private static void AnalyzeAttribute(
        SyntaxNodeAnalysisContext context,
        INamedTypeSymbol? suppressMessageAttr,
        string assemblyName)
    {
        var attribute = (AttributeSyntax)context.Node;
        if (attribute.ArgumentList is null || attribute.ArgumentList.Arguments.Count < 2)
            return;

        if (!IsSuppressMessageAttribute(attribute, context.SemanticModel, suppressMessageAttr, context.CancellationToken))
            return;

        AttributeArgumentSyntax? checkIdArg = FindCheckIdArgument(attribute.ArgumentList);
        if (checkIdArg is null)
            return;

        Optional<object?> constant = context.SemanticModel.GetConstantValue(checkIdArg.Expression, context.CancellationToken);
        if (!constant.HasValue || constant.Value is not string checkId || !MatchesBannedApiRuleId(checkId))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            PureBoundarySuppressionForbiddenRule,
            attribute.GetLocation(),
            assemblyName,
            $"[SuppressMessage(..., \"{checkId}\")]"));
    }

    private static bool IsSuppressMessageAttribute(
        AttributeSyntax attribute,
        SemanticModel semanticModel,
        INamedTypeSymbol? suppressMessageAttr,
        CancellationToken cancellationToken)
    {
        SymbolInfo symbolInfo = semanticModel.GetSymbolInfo(attribute, cancellationToken);
        INamedTypeSymbol? attrType = (symbolInfo.Symbol as IMethodSymbol)?.ContainingType
            ?? semanticModel.GetTypeInfo(attribute, cancellationToken).Type as INamedTypeSymbol;

        if (attrType is null)
            return false;

        if (suppressMessageAttr is not null)
            return SymbolEqualityComparer.Default.Equals(attrType, suppressMessageAttr);

        return string.Equals(attrType.ToDisplayString(), SuppressMessageMetadataName, StringComparison.Ordinal);
    }

    private static AttributeArgumentSyntax? FindCheckIdArgument(AttributeArgumentListSyntax argumentList)
    {
        int positionalIndex = 0;
        AttributeArgumentSyntax? secondPositional = null;

        foreach (AttributeArgumentSyntax arg in argumentList.Arguments)
        {
            if (arg.NameEquals is not null)
                continue;

            if (arg.NameColon is not null)
            {
                if (string.Equals(arg.NameColon.Name.Identifier.ValueText, "checkId", StringComparison.Ordinal))
                    return arg;

                positionalIndex++;
                continue;
            }

            if (positionalIndex == 1)
                secondPositional = arg;

            positionalIndex++;
        }

        return secondPositional;
    }

    private static bool MatchesBannedApiRuleId(string checkId)
    {
        if (string.IsNullOrWhiteSpace(checkId))
            return false;

        foreach (string part in checkId.Split(':'))
        {
            if (string.Equals(part.Trim(), BannedApiRuleId, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
