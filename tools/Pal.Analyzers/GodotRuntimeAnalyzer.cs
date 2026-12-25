using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Pal.Analyzers;

/// <summary>Compile-time Godot runtime and presentation guardrails (PAL0004–PAL0009, PAL0012–PAL0014):
/// RefCounted Dispose, forbidden runtime Process/JSON/cmdline/TryGetSlice usage, Godot.Resource [Export] defaults,
/// ResourceLoader CacheMode.IgnoreDeep &amp; TakeOverPath ban, presentation RNG &amp; SceneTree.Quit, and _ExitTree Dispose.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class GodotRuntimeAnalyzer : DiagnosticAnalyzer
{
    public const string GodotRefCountedDisposeId = "PAL0004";
    public const string RuntimeProcessForbiddenId = "PAL0005";
    public const string GodotResourceExportDefaultId = "PAL0006";
    public const string RuntimeResourceLoaderCacheModeId = "PAL0007";
    public const string RuntimeOfflineJsonForbiddenId = "PAL0008";
    public const string PresentationRandomAndQuitId = "PAL0009";
    public const string ExitTreeDisposeForbiddenId = "PAL0012";
    public const string RuntimeCmdlineArgsForbiddenId = "PAL0013";
    public const string RuntimeUiSpriteTryGetSliceForbiddenId = "PAL0014";

    private static readonly ImmutableHashSet<string> RuntimeJsonAllowlist =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "DesktopSettingsStorage",
            "TriggerEventLoader");

    private static readonly ImmutableHashSet<string> LegacyResourceExportDefaultAllowlist =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "PalAudioManifest",
            "PalCampaignObject",
            "PalCutsceneManifest",
            "PalCutsceneSprite",
            "PalDialogueFont",
            "PalDialogueGlyph",
            "PalDialogueLanguage",
            "PalEventArchive",
            "PalFbpImage",
            "PalMap",
            "PalRngMovie",
            "PalWorldManifest",
            "PalWorldNewGameBaseline");

    public static readonly DiagnosticDescriptor GodotRefCountedDisposeRule = new(
        id: GodotRefCountedDisposeId,
        title: "Do not use C# using or Dispose on Godot.RefCounted resources",
        messageFormat: "违规事实：对 Godot RefCounted 资源类型 '{0}' 使用了 C# using 或显式 Dispose()。架构理由：Godot 4.7.2 .NET 下对 RefCounted 显式释放会与后台 GC.RunFinalizers() 产生 gchandle.is_released() 致命竞态崩溃（0xC000001D）。自修复指引：移除 using 或 .Dispose()，仅在必要时将 C# 引用置空，交由 Godot 原生引用计数自动回收。",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuntimeProcessForbiddenRule = new(
        id: RuntimeProcessForbiddenId,
        title: "External process execution is forbidden in Pal.Game runtime",
        messageFormat: "违规事实：运行时代码 {0} 引用了进程启动类型 {1}。架构理由：三段单向管道严禁在 src/Pal.Game/Scripts/ 运行时内启动外部进程或执行离线转换。自修复指引：请将外部工具调用移至 tools/ 或 scripts/ 离线准备管线，运行时仅消费准备好的 Godot 原生资源。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor GodotResourceExportDefaultRule = new(
        id: GodotResourceExportDefaultId,
        title: "Avoid non-default scalar [Export] initializers on Godot.Resource",
        messageFormat: "违规事实：Godot Resource 属性 '{0}.{1}' 声明了默认初始化值 {2}。架构理由：Godot 4 .tres 序列化会静默省略与 C# 默认值相等的 [Export] 字段，导致文本资源缺少显式键并在跨版本加载或静态审计时失真。自修复指引：请将 C# 默认值设为 0、\"\"、false 或负值哨兵（如 -1），由 Prepare 脚本显式写入业务值。",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuntimeResourceLoaderCacheModeRule = new(
        id: RuntimeResourceLoaderCacheModeId,
        title: "Keep resource loading and authoring out of ResourceCache in Pal.Game and Game.Tests",
        messageFormat: "违规事实：资源入口 {0} {1}。架构理由：Godot 4.7.2 .NET 下 C# Resource 子类进入引擎 ResourceCache 存在已知生命周期崩溃风险；Editor 与同进程测试也必须遵循同一隔离约束。自修复指引：{2} 仅刻意验证缓存语义的测试可用附明确理由的局部诊断豁免。",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuntimeOfflineJsonForbiddenRule = new(
        id: RuntimeOfflineJsonForbiddenId,
        title: "Offline JSON parsing is forbidden in Pal.Game runtime",
        messageFormat: "违规事实：运行时代码 {0} 引用了离线 JSON 解析命名空间或类型 {1}。架构理由：三段单向管道要求运行时仅消费离线准备好的 Godot 原生 Resource/PackedScene，禁止新增离线 JSON 解析入口。自修复指引：请在 tools/Pal.Extract 与 src/Pal.Game/Editor/Prepare*.cs 阶段完成 JSON 解析并保存为原生 .tres/.res。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor PresentationRandomAndQuitRule = new(
        id: PresentationRandomAndQuitId,
        title: "Presentation RNG isolation and host-owned SceneTree.Quit invariant",
        messageFormat: "违规事实：{0} 调用了受限 API '{1}'。架构理由：{2} 自修复指引：{3}",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor ExitTreeDisposeForbiddenRule = new(
        id: ExitTreeDisposeForbiddenId,
        title: "Do not call Dispose() inside Godot Node._ExitTree()",
        messageFormat: "违规事实：Godot 节点 '{0}' 在 _ExitTree() 中直接调用了 Dispose()。架构理由：节点 reparent（RemoveChild/AddChild）或临时移出场景树时都会触发 _ExitTree()，在此 Dispose 会导致后续访问抛出 ObjectDisposedException。自修复指引：将成员资源释放迁至 protected override void Dispose(bool disposing)。",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuntimeCmdlineArgsForbiddenRule = new(
        id: RuntimeCmdlineArgsForbiddenId,
        title: "Command-line argument reading is forbidden in Pal.Game runtime outside GameStartup and Editor",
        messageFormat: "违规事实：运行时代码 {0} 调用了命令行读取 API '{1}'。架构理由：生产客户端单一入口仅允许 GameStartup 解析唯一 --assets-pck-dir 参数，禁止在业务运行时私自读取命令行参数防调试开关回流。自修复指引：请通过 GameSceneConfiguration 显式结构化配置传入参数，勿在运行时直接读取命令行。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor RuntimeUiSpriteTryGetSliceForbiddenRule = new(
        id: RuntimeUiSpriteTryGetSliceForbiddenId,
        title: "Do not silently skip missing UI sprite slices with TryGetSlice in Pal.Game runtime",
        messageFormat: "违规事实：运行时代码 {0} 调用了 {1}。架构理由：正式外部 .pck 契约要求 71 帧 UiSprite 完整就位，视图层使用 TryGetSlice 会静默跳过缺帧掩盖资源缺陷（ADR-0017）。自修复指引：请改用严格 fail-closed 的 PalUiSpriteSheet.GetSlice(frameIndex)。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            GodotRefCountedDisposeRule,
            RuntimeProcessForbiddenRule,
            GodotResourceExportDefaultRule,
            RuntimeResourceLoaderCacheModeRule,
            RuntimeOfflineJsonForbiddenRule,
            PresentationRandomAndQuitRule,
            ExitTreeDisposeForbiddenRule,
            RuntimeCmdlineArgsForbiddenRule,
            RuntimeUiSpriteTryGetSliceForbiddenRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
        context.RegisterSyntaxNodeAction(AnalyzeQualifiedOrIdentifierType, SyntaxKind.IdentifierName, SyntaxKind.QualifiedName);
        context.RegisterSyntaxNodeAction(AnalyzeUsingStatementForRefCounted, SyntaxKind.UsingStatement);
        context.RegisterSyntaxNodeAction(AnalyzeLocalUsingForRefCounted, SyntaxKind.LocalDeclarationStatement);
        context.RegisterSyntaxNodeAction(AnalyzeDisposeInvocationForRefCounted, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeExitTreeDisposeInvocation, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeRuntimeResourceLoaderCacheMode, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeRuntimeAndPresentationInvocations, SyntaxKind.InvocationExpression);
        context.RegisterOperationAction(AnalyzeResourceLoaderMethodReference, OperationKind.MethodReference);
        context.RegisterSyntaxNodeAction(AnalyzeResourceExportPropertyDefault, SyntaxKind.PropertyDeclaration);
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var usingDirective = (UsingDirectiveSyntax)context.Node;
        string callerNs = AnalyzerSymbolHelpers.GetEnclosingNamespace(usingDirective);
        if (string.IsNullOrEmpty(callerNs)) return;

        string? targetNs = AnalyzerSymbolHelpers.GetUsingTargetNamespace(
            usingDirective, context.SemanticModel, context.CancellationToken);
        if (string.IsNullOrEmpty(targetNs)) return;

        CheckRuntimeJsonRule(context, usingDirective.GetLocation(), usingDirective, callerNs, targetNs!);
    }

    private static void AnalyzeQualifiedOrIdentifierType(SyntaxNodeAnalysisContext context)
    {
        if (AnalyzerSymbolHelpers.IsSkippedTypeReferenceNode(context.Node)) return;

        string callerNs = AnalyzerSymbolHelpers.GetEnclosingNamespace(context.Node);
        if (string.IsNullOrEmpty(callerNs)) return;

        SymbolInfo info = context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken);
        CheckRuntimeProcessForbidden(context, context.Node.GetLocation(), callerNs, info.Symbol);

        string? targetNs = AnalyzerSymbolHelpers.GetReferencedNamespace(info.Symbol);
        if (string.IsNullOrEmpty(targetNs) || string.Equals(callerNs, targetNs, StringComparison.Ordinal)) return;

        CheckRuntimeJsonRule(context, context.Node.GetLocation(), context.Node, callerNs, targetNs!);
    }

    private static void CheckRuntimeProcessForbidden(
        SyntaxNodeAnalysisContext context,
        Location location,
        string callerNs,
        ISymbol? symbol)
    {
        if (!string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)) return;
        if (AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor")) return;

        INamedTypeSymbol? type = AnalyzerSymbolHelpers.GetReferencedType(symbol);
        if (type is null) return;

        string fullName = type.ToDisplayString();
        if (fullName is "System.Diagnostics.Process" or "System.Diagnostics.ProcessStartInfo")
        {
            context.ReportDiagnostic(Diagnostic.Create(
                RuntimeProcessForbiddenRule,
                location,
                callerNs,
                fullName));
        }
    }

    private static void AnalyzeUsingStatementForRefCounted(SyntaxNodeAnalysisContext context)
    {
        var usingStmt = (UsingStatementSyntax)context.Node;
        if (usingStmt.Declaration is not null)
        {
            foreach (VariableDeclaratorSyntax variable in usingStmt.Declaration.Variables)
            {
                if (context.SemanticModel.GetDeclaredSymbol(variable, context.CancellationToken) is ILocalSymbol local
                    && AnalyzerSymbolHelpers.DerivesFromType(local.Type, "Godot.RefCounted"))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        GodotRefCountedDisposeRule,
                        usingStmt.UsingKeyword.GetLocation(),
                        local.Type.ToDisplayString()));
                }
            }
        }
        else if (usingStmt.Expression is not null)
        {
            ITypeSymbol? exprType = context.SemanticModel.GetTypeInfo(usingStmt.Expression, context.CancellationToken).Type;
            if (AnalyzerSymbolHelpers.DerivesFromType(exprType, "Godot.RefCounted"))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    GodotRefCountedDisposeRule,
                    usingStmt.UsingKeyword.GetLocation(),
                    exprType!.ToDisplayString()));
            }
        }
    }

    private static void AnalyzeLocalUsingForRefCounted(SyntaxNodeAnalysisContext context)
    {
        var localDecl = (LocalDeclarationStatementSyntax)context.Node;
        if (localDecl.UsingKeyword == default) return;

        foreach (VariableDeclaratorSyntax variable in localDecl.Declaration.Variables)
        {
            if (context.SemanticModel.GetDeclaredSymbol(variable, context.CancellationToken) is ILocalSymbol local
                && AnalyzerSymbolHelpers.DerivesFromType(local.Type, "Godot.RefCounted"))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    GodotRefCountedDisposeRule,
                    localDecl.UsingKeyword.GetLocation(),
                    local.Type.ToDisplayString()));
            }
        }
    }

    private static void AnalyzeDisposeInvocationForRefCounted(SyntaxNodeAnalysisContext context)
    {
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (invocation.ArgumentList.Arguments.Count != 0) return;

        string? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
            IdentifierNameSyntax id => id.Identifier.ValueText,
            _ => null,
        };
        if (!string.Equals(invokedName, "Dispose", StringComparison.Ordinal)) return;

        ITypeSymbol? receiverType = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => context.SemanticModel.GetTypeInfo(ma.Expression, context.CancellationToken).Type,
            MemberBindingExpressionSyntax when invocation.Parent is ConditionalAccessExpressionSyntax ca
                => context.SemanticModel.GetTypeInfo(ca.Expression, context.CancellationToken).Type,
            _ => null,
        };
        if (receiverType is null)
        {
            SymbolInfo sym = context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken);
            if (sym.Symbol is IMethodSymbol method)
                receiverType = method.ReceiverType ?? method.ContainingType;
        }

        if (AnalyzerSymbolHelpers.DerivesFromType(receiverType, "Godot.RefCounted"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GodotRefCountedDisposeRule,
                invocation.GetLocation(),
                receiverType!.ToDisplayString()));
        }
    }

    private static void AnalyzeExitTreeDisposeInvocation(SyntaxNodeAnalysisContext context)
    {
        if (context.Compilation.AssemblyName != "Pal.Game") return;
        if (context.Node is not InvocationExpressionSyntax invocation) return;
        if (invocation.ArgumentList.Arguments.Count != 0) return;

        string? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
            MemberBindingExpressionSyntax mb => mb.Name.Identifier.ValueText,
            _ => null,
        };
        if (invokedName != "Dispose") return;

        var enclosingMethod = invocation.Ancestors().OfType<MethodDeclarationSyntax>().FirstOrDefault();
        if (enclosingMethod is null || enclosingMethod.Identifier.ValueText != "_ExitTree") return;

        if (context.SemanticModel.GetDeclaredSymbol(enclosingMethod, context.CancellationToken) is not IMethodSymbol methodSymbol)
            return;
        if (methodSymbol.ContainingType is null) return;

        if (!AnalyzerSymbolHelpers.DerivesFromType(methodSymbol.ContainingType, "Godot.Node", includeSelf: false))
            return;

        context.ReportDiagnostic(Diagnostic.Create(
            ExitTreeDisposeForbiddenRule,
            invocation.GetLocation(),
            methodSymbol.ContainingType.Name));
    }

    private static void AnalyzeRuntimeResourceLoaderCacheMode(SyntaxNodeAnalysisContext context)
    {
        if (context.Compilation.AssemblyName is not ("Pal.Game" or "Pal.Game.Tests")) return;

        var invocation = (InvocationExpressionSyntax)context.Node;

        if (context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation operation) return;
        IMethodSymbol method = operation.TargetMethod;
        string? owner = method.ContainingType?.ToDisplayString();
        bool resourceLoader = owner == "Godot.ResourceLoader" && method.Name is "Load" or "LoadThreadedRequest";
        bool shortcut = owner == "Godot.GD" && method.Name == "Load";
        bool manualRegistration = IsManualResourceCacheRegistration(context.Compilation, method);
        if (!resourceLoader && !shortcut && !manualRegistration) return;

        // Bind by the API parameter symbol, not positional syntax: aliases, generic overloads,
        // using static and reordered named arguments must all have identical semantics.
        IArgumentOperation? cacheMode = operation.Arguments.FirstOrDefault(a =>
            a.Parameter?.Name == "cacheMode" && a.ArgumentKind == ArgumentKind.Explicit);
        INamedTypeSymbol? enumType = context.Compilation.GetTypeByMetadataName("Godot.ResourceLoader+CacheMode");
        IFieldSymbol? ignoreDeep = enumType?.GetMembers("IgnoreDeep").OfType<IFieldSymbol>().SingleOrDefault();
        if (resourceLoader && cacheMode is not null && ignoreDeep is { HasConstantValue: true }
            && cacheMode.Value.ConstantValue.HasValue
            && SymbolEqualityComparer.Default.Equals(cacheMode.Value.Type, enumType)
            && Equals(cacheMode.Value.ConstantValue.Value, ignoreDeep.ConstantValue)) return;

        context.ReportDiagnostic(CreateResourceCacheDiagnostic(
            invocation.GetLocation(), invocation.Expression.ToString(), manualRegistration, methodReference: false));
    }

    private static void AnalyzeResourceLoaderMethodReference(OperationAnalysisContext context)
    {
        if (context.Compilation.AssemblyName is not ("Pal.Game" or "Pal.Game.Tests")) return;
        var reference = (IMethodReferenceOperation)context.Operation;
        IMethodSymbol method = reference.Method;
        string? owner = method.ContainingType?.ToDisplayString();
        bool manualRegistration = IsManualResourceCacheRegistration(context.Compilation, method);
        if (!(owner == "Godot.ResourceLoader" && method.Name is "Load" or "LoadThreadedRequest")
            && !(owner == "Godot.GD" && method.Name == "Load") && !manualRegistration) return;

        // A delegate hides the eventual cache argument from this compilation boundary.
        // Callers can use a lambda with an explicit IgnoreDeep argument instead.
        context.ReportDiagnostic(CreateResourceCacheDiagnostic(
            reference.Syntax.GetLocation(), method.ToDisplayString(), manualRegistration, methodReference: true));
    }

    private static bool IsManualResourceCacheRegistration(Compilation compilation, IMethodSymbol method) =>
        method.Name == "TakeOverPath" && SymbolEqualityComparer.Default.Equals(
            method.ContainingType, compilation.GetTypeByMetadataName("Godot.Resource"));

    private static Diagnostic CreateResourceCacheDiagnostic(
        Location location, string expression, bool manualRegistration, bool methodReference)
    {
        string fact = manualRegistration
            ? "使用了显式注册或覆盖全局 ResourceCache 的 Resource.TakeOverPath"
            : methodReference ? "作为资源加载方法组逃逸，无法验证缓存参数"
            : "未显式传入 ResourceLoader.CacheMode.IgnoreDeep 常量";
        string repair = manualRegistration
            ? "保留作者化资源路径时使用 Resource.SetPathCache，不将资源注册到全局缓存。"
            : "使用 ResourceLoader.Load / LoadThreadedRequest 并显式传入 cacheMode: ResourceLoader.CacheMode.IgnoreDeep；方法组改为带该常量的 lambda，GD.Load 不提供此参数。";
        return Diagnostic.Create(RuntimeResourceLoaderCacheModeRule, location, expression, fact, repair);
    }

    private static void AnalyzeResourceExportPropertyDefault(SyntaxNodeAnalysisContext context)
    {
        if (context.Compilation.AssemblyName != "Pal.Game") return;

        var prop = (PropertyDeclarationSyntax)context.Node;
        if (prop.Initializer?.Value is null) return;
        if (!HasExportAttribute(prop.AttributeLists)) return;

        var enclosingClass = prop.FirstAncestorOrSelf<ClassDeclarationSyntax>();
        if (enclosingClass is null) return;
        if (LegacyResourceExportDefaultAllowlist.Contains(enclosingClass.Identifier.ValueText)) return;

        INamedTypeSymbol? classSymbol = context.SemanticModel.GetDeclaredSymbol(enclosingClass, context.CancellationToken);
        if (!AnalyzerSymbolHelpers.DerivesFromType(classSymbol, "Godot.Resource")) return;

        if (IsForbiddenResourceExportDefault(prop.Initializer.Value))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GodotResourceExportDefaultRule,
                prop.Initializer.Value.GetLocation(),
                enclosingClass.Identifier.ValueText,
                prop.Identifier.ValueText,
                prop.Initializer.Value.ToString()));
        }
    }

    private static bool HasExportAttribute(SyntaxList<AttributeListSyntax> lists)
    {
        foreach (AttributeListSyntax list in lists)
        {
            foreach (AttributeSyntax attr in list.Attributes)
            {
                string name = attr.Name.ToString();
                if (name is "Export" or "ExportAttribute" or "Godot.Export" or "Godot.ExportAttribute")
                    return true;
            }
        }
        return false;
    }

    private static bool IsForbiddenResourceExportDefault(ExpressionSyntax expr)
    {
        if (expr is LiteralExpressionSyntax literal)
        {
            if (literal.IsKind(SyntaxKind.TrueLiteralExpression))
                return true;
            if (literal.IsKind(SyntaxKind.StringLiteralExpression))
                return literal.Token.ValueText.Length > 0;
            if (literal.IsKind(SyntaxKind.NumericLiteralExpression))
            {
                return literal.Token.Value switch
                {
                    int i => i > 0,
                    long l => l > 0,
                    uint u => u > 0,
                    ulong ul => ul > 0,
                    float f => f > 0f,
                    double d => d > 0d,
                    decimal m => m > 0m,
                    _ => false,
                };
            }
        }
        return false;
    }

    private static void CheckRuntimeJsonRule(
        SyntaxNodeAnalysisContext context,
        Location location,
        SyntaxNode node,
        string callerNs,
        string targetNs)
    {
        if (!string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)) return;
        if (AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor")) return;
        if (!AnalyzerSymbolHelpers.IsInNamespace(targetNs, "System.Text.Json")
            && !AnalyzerSymbolHelpers.IsInNamespace(targetNs, "Pal.Extract"))
            return;

        if (node.FirstAncestorOrSelf<ClassDeclarationSyntax>() is { } enclosingClass)
        {
            if (RuntimeJsonAllowlist.Contains(enclosingClass.Identifier.ValueText)) return;
        }
        else
        {
            var classes = node.SyntaxTree.GetRoot(context.CancellationToken).DescendantNodes().OfType<ClassDeclarationSyntax>().ToArray();
            if (classes.Length > 0 && classes.Any(c => RuntimeJsonAllowlist.Contains(c.Identifier.ValueText))) return;
        }

        context.ReportDiagnostic(Diagnostic.Create(
            RuntimeOfflineJsonForbiddenRule,
            location,
            callerNs,
            targetNs));
    }

    private static void AnalyzeRuntimeAndPresentationInvocations(SyntaxNodeAnalysisContext context)
    {
        if (context.Compilation.AssemblyName != "Pal.Game") return;

        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation op)
            return;

        IMethodSymbol method = op.TargetMethod;
        string? owner = method.ContainingType?.ToDisplayString();
        string callerNs = AnalyzerSymbolHelpers.GetEnclosingNamespace(invocation);

        // PAL0009: Presentation RNG & SceneTree.Quit invariants in Pal.Game
        if ((AnalyzerSymbolHelpers.IsGameViewNamespace(callerNs, out _)
                || AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Rendering"))
            && method.Name == "NextInclusive"
            && owner is "Pal.Core.Battle.IBattleRandom" or "Pal.Core.Battle.OriginalBattleRandom")
        {
            context.ReportDiagnostic(Diagnostic.Create(
                PresentationRandomAndQuitRule,
                invocation.GetLocation(),
                callerNs,
                $"{owner}.{method.Name}",
                "表现层/视图层不得直接消费战斗确定性随机流，否则动画或预览步进会污染正式战斗 LCG 状态。",
                "战斗随机抽样必须留在 Pal.Core.Battle 内完成；对话预览仅允许调用 IForkableBattleRandom.Fork() 创建隔离分支。"));
        }

        if (!AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor")
            && method.Name == "Quit"
            && owner == "Godot.SceneTree")
        {
            var enclosingClass = invocation.FirstAncestorOrSelf<ClassDeclarationSyntax>();
            if (enclosingClass?.Identifier.ValueText != "GameStartup")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    PresentationRandomAndQuitRule,
                    invocation.GetLocation(),
                    callerNs,
                    "SceneTree.Quit",
                    "业务与过场/结局脚本不得直接调用 GetTree().Quit()，否则会强杀同进程自动化测试宿主。",
                    "请发出完成/退出信号交由顶层宿主或 GameStartup 决定是否退出进程。"));
            }
        }

        // PAL0013: Forbid OS.GetCmdlineArgs / OS.GetCmdlineUserArgs / Environment.GetCommandLineArgs
        // in Pal.Game runtime outside GameStartup and Editor.
        if (!AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor")
            && ((owner == "Godot.OS" && method.Name is "GetCmdlineArgs" or "GetCmdlineUserArgs")
                || (owner == "System.Environment" && method.Name == "GetCommandLineArgs")))
        {
            var enclosingClass = invocation.FirstAncestorOrSelf<ClassDeclarationSyntax>();
            if (enclosingClass?.Identifier.ValueText != "GameStartup")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    RuntimeCmdlineArgsForbiddenRule,
                    invocation.GetLocation(),
                    callerNs,
                    $"{owner}.{method.Name}"));
            }
        }

        // PAL0014: Forbid PalUiSpriteSheet.TryGetSlice silent-skip in Pal.Game runtime
        // outside PalUiSpriteSheet itself and Editor.
        if (!AnalyzerSymbolHelpers.IsInNamespace(callerNs, "Pal.Game.Editor")
            && owner == "Pal.Game.Rendering.PalUiSpriteSheet"
            && method.Name == "TryGetSlice")
        {
            var enclosingClass = invocation.FirstAncestorOrSelf<ClassDeclarationSyntax>();
            if (enclosingClass?.Identifier.ValueText != "PalUiSpriteSheet")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    RuntimeUiSpriteTryGetSliceForbiddenRule,
                    invocation.GetLocation(),
                    callerNs,
                    $"{owner}.{method.Name}"));
            }
        }
    }
}
