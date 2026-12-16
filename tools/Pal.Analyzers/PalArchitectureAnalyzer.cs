using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Pal.Analyzers;

/// <summary>Compile-time architecture and taste guardrails for godot-pal (#274, #305, M10 retro, context-audit).
/// Enforces PAL0001 (complement layer invariants + frozen M3/M4 slice isolation), PAL0002 (InternalsVisibleTo allowlist),
/// PAL0003 (no test-only switches/hooks or PAL_E2E_* env reads in production src/), PAL0004 (no C# using/Dispose on Godot.RefCounted),
/// PAL0005 (no System.Diagnostics.Process in Pal.Game runtime),
/// PAL0006 (no non-zero positive / non-empty / true [Export] defaults on Godot.Resource),
/// PAL0007 (require CacheMode.IgnoreDeep and forbid manual ResourceCache registration in Pal.Game, Editor and Game.Tests),
/// PAL0008 (no new System.Text.Json offline parsing in Pal.Game runtime),
/// PAL0009 (no IBattleRandom/OriginalBattleRandom consumption in view layers and no SceneTree.Quit outside GameStartup/Editor),
/// PAL0010 (no untyped empty catch {} outside Editor and no Windows-only FileAttributes.Normal | FileAttributes.ReadOnly),
/// PAL0012 (no Dispose() inside Godot Node._ExitTree()),
/// PAL0013 (no OS.GetCmdlineArgs/OS.GetCmdlineUserArgs/Environment.GetCommandLineArgs in Pal.Game runtime outside GameStartup/Editor),
/// PAL0014 (no PalUiSpriteSheet.TryGetSlice silent-skip in Pal.Game runtime outside PalUiSpriteSheet/Editor),
/// PAL0015 (no raw binary payloads or {@...} destructuring in ILogger / [LoggerMessage] calls), and
/// PAL0016 (no ILogger.BeginScope, no Pal.Summary.* logger category, and no [LoggerMessage] inside Godot.GodotObject/Node).</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class PalArchitectureAnalyzer : DiagnosticAnalyzer
{
    public const string LayerViolationId = "PAL0001";
    public const string FriendAssemblyViolationId = "PAL0002";
    public const string ProductionTestHookId = "PAL0003";
    public const string GodotRefCountedDisposeId = "PAL0004";
    public const string RuntimeProcessForbiddenId = "PAL0005";
    public const string GodotResourceExportDefaultId = "PAL0006";
    public const string RuntimeResourceLoaderCacheModeId = "PAL0007";
    public const string RuntimeOfflineJsonForbiddenId = "PAL0008";
    public const string PresentationRandomAndQuitId = "PAL0009";
    public const string SilentCatchAndPlatformAttrId = "PAL0010";
    public const string ExitTreeDisposeForbiddenId = "PAL0012";
    public const string RuntimeCmdlineArgsForbiddenId = "PAL0013";
    public const string RuntimeUiSpriteTryGetSliceForbiddenId = "PAL0014";
    public const string LoggingPayloadAndDestructuringForbiddenId = "PAL0015";
    public const string LoggingContractViolationId = "PAL0016";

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

    public static readonly DiagnosticDescriptor LayerViolationRule = new(
        id: LayerViolationId,
        title: "Architecture layer boundary violation",
        messageFormat: "违规事实：{0} 依赖了禁止的命名空间 {1}。架构理由：{2} 自修复指引：{3}",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor FriendAssemblyViolationRule = new(
        id: FriendAssemblyViolationId,
        title: "Unauthorized InternalsVisibleTo friend assembly",
        messageFormat: "违规事实：程序集 {0} 声明了未授权的友元程序集 \"{1}\"。架构理由：{2} 自修复指引：{3}",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true,
        customTags: new[] { WellKnownDiagnosticTags.CompilationEnd });

    public static readonly DiagnosticDescriptor ProductionTestHookRule = new(
        id: ProductionTestHookId,
        title: "Test-only switch or hook in production code",
        messageFormat: "违规事实：生产代码声明了测试专用符号 '{0}'。架构理由：src/ 生产代码不得植入测试开关或可变静态测试钩子，避免测试路径与真实运行行为分叉。自修复指引：请通过构造函数参数或显式 public 接口注入依赖，并在 tests/ 内使用局部 IDisposable 夹具替代。",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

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

    public static readonly DiagnosticDescriptor SilentCatchAndPlatformAttrRule = new(
        id: SilentCatchAndPlatformAttrId,
        title: "Do not use untyped empty catch {} or Windows-only FileAttributes combinations",
        messageFormat: "违规事实：{0}。架构理由：{1} 自修复指引：{2}",
        category: "Reliability",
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

    public static readonly DiagnosticDescriptor LoggingPayloadAndDestructuringForbiddenRule = new(
        id: LoggingPayloadAndDestructuringForbiddenId,
        title: "Do not log raw binary payloads or use {@...} destructuring in structured logs",
        messageFormat: "违规事实：{0}。架构理由：结构化日志禁止序列化原始二进制载荷或使用 {{@...}} 对象解构（ADR-0018），以防日志膨胀、热路径分配与隐私/版权数据泄漏。自修复指引：{1}",
        category: "Reliability",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public static readonly DiagnosticDescriptor LoggingContractViolationRule = new(
        id: LoggingContractViolationId,
        title: "Enforce ADR-0018 structured logging contract (no BeginScope, Pal.Summary.*, or [LoggerMessage] in GodotObject)",
        messageFormat: "违规事实：{0}。架构理由：{1} 自修复指引：{2}",
        category: "Architecture",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics =>
        ImmutableArray.Create(
            LayerViolationRule,
            FriendAssemblyViolationRule,
            ProductionTestHookRule,
            GodotRefCountedDisposeRule,
            RuntimeProcessForbiddenRule,
            GodotResourceExportDefaultRule,
            RuntimeResourceLoaderCacheModeRule,
            RuntimeOfflineJsonForbiddenRule,
            PresentationRandomAndQuitRule,
            SilentCatchAndPlatformAttrRule,
            ExitTreeDisposeForbiddenRule,
            RuntimeCmdlineArgsForbiddenRule,
            RuntimeUiSpriteTryGetSliceForbiddenRule,
            LoggingPayloadAndDestructuringForbiddenRule,
            LoggingContractViolationRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterCompilationAction(AnalyzeCompilationAttributes);
        context.RegisterSyntaxNodeAction(AnalyzeUsingDirective, SyntaxKind.UsingDirective);
        context.RegisterSyntaxNodeAction(AnalyzeQualifiedOrIdentifierType, SyntaxKind.IdentifierName, SyntaxKind.QualifiedName);
        context.RegisterSyntaxNodeAction(AnalyzeUsingStatementForRefCounted, SyntaxKind.UsingStatement);
        context.RegisterSyntaxNodeAction(AnalyzeLocalUsingForRefCounted, SyntaxKind.LocalDeclarationStatement);
        context.RegisterSyntaxNodeAction(AnalyzeDisposeInvocationForRefCounted, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeExitTreeDisposeInvocation, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeRuntimeResourceLoaderCacheMode, SyntaxKind.InvocationExpression);
        context.RegisterSyntaxNodeAction(AnalyzeProductionAndPresentationInvocations, SyntaxKind.InvocationExpression);
        context.RegisterOperationAction(AnalyzeResourceLoaderMethodReference, OperationKind.MethodReference);
        context.RegisterOperationAction(AnalyzeLoggingInvocation, OperationKind.Invocation);
        context.RegisterSyntaxNodeAction(AnalyzeResourceExportPropertyDefault, SyntaxKind.PropertyDeclaration);
        context.RegisterSyntaxNodeAction(AnalyzeCatchClause, SyntaxKind.CatchClause);
        context.RegisterSyntaxNodeAction(AnalyzeBitwiseOrFileAttributes, SyntaxKind.BitwiseOrExpression);
        context.RegisterSymbolAction(AnalyzeProductionSymbol, SymbolKind.NamedType, SymbolKind.Method, SymbolKind.Property, SymbolKind.Field);
        context.RegisterSymbolAction(AnalyzeLoggerMessageMethod, SymbolKind.Method);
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

        // Walk base types to verify this is a Godot.Node subclass
        bool isNode = false;
        for (var cur = methodSymbol.ContainingType.BaseType; cur is not null; cur = cur.BaseType)
        {
            if (cur.ToDisplayString() == "Godot.Node")
            {
                isNode = true;
                break;
            }
        }
        if (!isNode) return;

        context.ReportDiagnostic(Diagnostic.Create(
            ExitTreeDisposeForbiddenRule,
            invocation.GetLocation(),
            methodSymbol.ContainingType.Name));
    }

    private static void AnalyzeCompilationAttributes(CompilationAnalysisContext context)
    {
        string assemblyName = context.Compilation.AssemblyName ?? string.Empty;
        if (assemblyName is not ("Pal.Core" or "Pal.Game")) return;

        foreach (AttributeData attr in context.Compilation.Assembly.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() != "System.Runtime.CompilerServices.InternalsVisibleToAttribute")
                continue;

            string friend = attr.ConstructorArguments.Length > 0
                ? attr.ConstructorArguments[0].Value as string ?? string.Empty
                : string.Empty;
            Location location = Location.None;
            if (attr.ApplicationSyntaxReference is { } syntaxRef)
            {
                string filePath = syntaxRef.SyntaxTree.FilePath ?? string.Empty;
                string head = syntaxRef.SyntaxTree.GetText(context.CancellationToken).ToString();
                bool isGenerated = head.Contains("<auto-generated", StringComparison.OrdinalIgnoreCase)
                    || filePath.Contains(".AssemblyInfo.", StringComparison.OrdinalIgnoreCase)
                    || filePath.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase);
                if (!isGenerated)
                    location = syntaxRef.GetSyntax(context.CancellationToken).GetLocation();
            }

            if (assemblyName == "Pal.Game")
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    FriendAssemblyViolationRule,
                    location,
                    assemblyName,
                    friend,
                    "Pal.Game 使用 InternalsVisibleTo 会导致 Godot 源码生成器 CS0436 冲突并破坏测试边界。",
                    "请移除 InternalsVisibleTo，改为显式 public 接缝。"));
            }
            else if (assemblyName == "Pal.Core" && !string.Equals(friend, "Pal.Extract", StringComparison.Ordinal))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    FriendAssemblyViolationRule,
                    location,
                    assemblyName,
                    friend,
                    "Pal.Core 友元白名单仅允许离线工具 Pal.Extract，禁止向测试或引擎层开放内部实现。",
                    "请移除该 InternalsVisibleTo 声明，或将需要被测试/引擎消费的契约提升为显式 public API。"));
            }
        }
    }

    private static void AnalyzeUsingDirective(SyntaxNodeAnalysisContext context)
    {
        var usingDirective = (UsingDirectiveSyntax)context.Node;
        if (usingDirective.Name is null) return;

        string callerNs = GetEnclosingNamespace(usingDirective);
        if (string.IsNullOrEmpty(callerNs)) return;

        SymbolInfo info = context.SemanticModel.GetSymbolInfo(usingDirective.Name, context.CancellationToken);
        string? targetNs = info.Symbol switch
        {
            INamespaceSymbol ns => ns.ToDisplayString(),
            INamedTypeSymbol t => t.ContainingNamespace?.ToDisplayString(),
            _ => usingDirective.Name.ToString()
        };

        if (string.IsNullOrEmpty(targetNs)) return;
        CheckRuntimeJsonRule(context, usingDirective.GetLocation(), usingDirective, callerNs, targetNs!);
        CheckLayerRule(context, usingDirective.GetLocation(), callerNs, targetNs!);
    }

    private static void AnalyzeQualifiedOrIdentifierType(SyntaxNodeAnalysisContext context)
    {
        if (context.Node.FirstAncestorOrSelf<UsingDirectiveSyntax>() is not null) return;
        if (context.Node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>() is { Name: var nsName } && nsName.Contains(context.Node))
            return;

        // Avoid double-reporting on the right side of a QualifiedName already inspected
        if (context.Node is IdentifierNameSyntax && context.Node.Parent is QualifiedNameSyntax qn && qn.Right == context.Node)
            return;

        string callerNs = GetEnclosingNamespace(context.Node);
        if (string.IsNullOrEmpty(callerNs)) return;

        SymbolInfo info = context.SemanticModel.GetSymbolInfo(context.Node, context.CancellationToken);
        CheckRuntimeProcessForbidden(context, context.Node.GetLocation(), callerNs, info.Symbol);
        CheckFrozenM3SliceReference(context, context.Node.GetLocation(), callerNs, info.Symbol);

        string? targetNs = info.Symbol switch
        {
            INamedTypeSymbol t => t.ContainingNamespace?.ToDisplayString(),
            IMethodSymbol m => m.ContainingType?.ContainingNamespace?.ToDisplayString(),
            IPropertySymbol p => p.ContainingType?.ContainingNamespace?.ToDisplayString(),
            IFieldSymbol f => f.ContainingType?.ContainingNamespace?.ToDisplayString(),
            _ => null
        };

        if (string.IsNullOrEmpty(targetNs) || string.Equals(callerNs, targetNs, StringComparison.Ordinal)) return;
        CheckRuntimeJsonRule(context, context.Node.GetLocation(), context.Node, callerNs, targetNs!);
        CheckLayerRule(context, context.Node.GetLocation(), callerNs, targetNs!);
    }

    private static void CheckRuntimeProcessForbidden(
        SyntaxNodeAnalysisContext context,
        Location location,
        string callerNs,
        ISymbol? symbol)
    {
        if (!string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)) return;
        if (IsInNamespace(callerNs, "Pal.Game.Editor")) return;

        INamedTypeSymbol? type = symbol switch
        {
            INamedTypeSymbol t => t,
            IMethodSymbol m => m.ContainingType,
            IPropertySymbol p => p.ContainingType,
            IFieldSymbol f => f.ContainingType,
            _ => null
        };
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
                    && DerivesFromGodotRefCounted(local.Type))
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
            if (DerivesFromGodotRefCounted(exprType))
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
                && DerivesFromGodotRefCounted(local.Type))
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
            _ => null
        };
        if (!string.Equals(invokedName, "Dispose", StringComparison.Ordinal)) return;

        ITypeSymbol? receiverType = invocation.Expression switch
        {
            MemberAccessExpressionSyntax ma => context.SemanticModel.GetTypeInfo(ma.Expression, context.CancellationToken).Type,
            MemberBindingExpressionSyntax when invocation.Parent is ConditionalAccessExpressionSyntax ca
                => context.SemanticModel.GetTypeInfo(ca.Expression, context.CancellationToken).Type,
            _ => null
        };
        if (receiverType is null)
        {
            SymbolInfo sym = context.SemanticModel.GetSymbolInfo(invocation, context.CancellationToken);
            if (sym.Symbol is IMethodSymbol method)
                receiverType = method.ReceiverType ?? method.ContainingType;
        }

        if (DerivesFromGodotRefCounted(receiverType))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                GodotRefCountedDisposeRule,
                invocation.GetLocation(),
                receiverType!.ToDisplayString()));
        }
    }

    private static bool DerivesFromGodotRefCounted(ITypeSymbol? type)
    {
        for (ITypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            if (string.Equals(cur.ToDisplayString(), "Godot.RefCounted", StringComparison.Ordinal))
                return true;
        }
        return false;
    }

    private static void CheckLayerRule(SyntaxNodeAnalysisContext context, Location location, string callerNs, string targetNs)
    {
        if (context.Compilation.AssemblyName is not ("Pal.Core" or "Pal.Game")) return;
        if (string.Equals(callerNs, targetNs, StringComparison.Ordinal)) return;

        // Rule 2: Pal.Game runtime must not depend on Pal.Game.Editor
        if (IsInNamespace(targetNs, "Pal.Game.Editor")
            && IsInNamespace(callerNs, "Pal.Game")
            && !IsInNamespace(callerNs, "Pal.Game.Editor"))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                LayerViolationRule,
                location,
                callerNs,
                targetNs,
                "Pal.Game.Editor 仅用于离线资源准备工具，运行时命名空间不得依赖编辑器脚本。",
                "请将共享运行时数据结构放在 Pal.Game.Resources 或 Pal.Core，避免运行时引用 Pal.Game.Editor。"));
            return;
        }

        // Rule 3: Foundation layers (Pal.Core.Shared, Pal.Core.State, Pal.Game.Resources) must not reverse-depend on upper layers
        if (IsInNamespace(callerNs, "Pal.Core.Shared") && IsUpperCoreNamespace(targetNs, allowState: false))
        {
            ReportFoundationReverseDependency(context, location, callerNs, targetNs);
            return;
        }
        if (IsInNamespace(callerNs, "Pal.Core.State") && IsUpperCoreNamespace(targetNs, allowState: true))
        {
            ReportFoundationReverseDependency(context, location, callerNs, targetNs);
            return;
        }
        if (IsInNamespace(callerNs, "Pal.Game.Resources") && IsUpperGameNamespace(targetNs))
        {
            ReportFoundationReverseDependency(context, location, callerNs, targetNs);
            return;
        }

        // Rule 4: Pal.Game view layers (Dialogue, Battle, UI) must not depend on each other
        if (IsGameViewNamespace(callerNs, out string callerView)
            && IsGameViewNamespace(targetNs, out string targetView)
            && !string.Equals(callerView, targetView, StringComparison.Ordinal))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                LayerViolationRule,
                location,
                callerNs,
                targetNs,
                "Pal.Game 视图层（Dialogue / Battle / UI）必须保持彼此独立，避免跨视图隐式耦合。",
                "请将跨视图协调逻辑上移至顶层宿主 Pal.Game（Main*.cs），或将共享纯契约接口下沉至 Pal.Core。"));
        }
    }

    private static void ReportFoundationReverseDependency(SyntaxNodeAnalysisContext context, Location location, string callerNs, string targetNs)
    {
        context.ReportDiagnostic(Diagnostic.Create(
            LayerViolationRule,
            location,
            callerNs,
            targetNs,
            "底座层（Pal.Core.Shared / Pal.Core.State / Pal.Game.Resources）不得反向依赖上层业务会话、加载器或视图层。",
            "请将共享值类型或接口下沉至底座层，或将依赖反转至上层调用方。"));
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
        if (!IsGodotResourceType(classSymbol)) return;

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

    private static bool IsGodotResourceType(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (current.ToDisplayString() == "Godot.Resource")
                return true;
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

    private static void AnalyzeProductionSymbol(SymbolAnalysisContext context)
    {
        string assemblyName = context.Compilation.AssemblyName ?? string.Empty;
        if (assemblyName is not ("Pal.Core" or "Pal.Game")) return;

        ISymbol symbol = context.Symbol;
        if (symbol.IsImplicitlyDeclared) return;
        if (symbol is IMethodSymbol method && method.MethodKind is MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove)
            return;

        string name = symbol.Name;
        if (HasForbiddenTestHookName(name))
        {
            ReportTestHook(context, symbol);
            return;
        }

        if (symbol is IFieldSymbol field && field.IsStatic && !field.IsReadOnly && !field.IsConst
            && HasSuspiciousMutableStaticTestName(field.Name))
        {
            ReportTestHook(context, symbol);
        }
        else if (symbol is IPropertySymbol prop && prop.IsStatic && prop.SetMethod is not null
            && HasSuspiciousMutableStaticTestName(prop.Name))
        {
            ReportTestHook(context, symbol);
        }
    }

    private static void ReportTestHook(SymbolAnalysisContext context, ISymbol symbol)
    {
        Location loc = symbol.Locations.FirstOrDefault() ?? Location.None;
        context.ReportDiagnostic(Diagnostic.Create(ProductionTestHookRule, loc, symbol.Name));
    }

    private static bool HasForbiddenTestHookName(string name) =>
        name.IndexOf("ForTest", StringComparison.OrdinalIgnoreCase) >= 0
        || name.IndexOf("TestMode", StringComparison.OrdinalIgnoreCase) >= 0
        || name.IndexOf("TestHook", StringComparison.OrdinalIgnoreCase) >= 0;

    private static bool HasSuspiciousMutableStaticTestName(string name) =>
        name.IndexOf("Test", StringComparison.OrdinalIgnoreCase) >= 0
        || name.IndexOf("Mock", StringComparison.OrdinalIgnoreCase) >= 0
        || name.IndexOf("Stub", StringComparison.OrdinalIgnoreCase) >= 0;

    private static void CheckRuntimeJsonRule(
        SyntaxNodeAnalysisContext context,
        Location location,
        SyntaxNode node,
        string callerNs,
        string targetNs)
    {
        if (!string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)) return;
        if (IsInNamespace(callerNs, "Pal.Game.Editor")) return;
        if (!IsInNamespace(targetNs, "System.Text.Json") && !IsInNamespace(targetNs, "Pal.Extract")) return;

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

    private static void CheckFrozenM3SliceReference(
        SyntaxNodeAnalysisContext context,
        Location location,
        string callerNs,
        ISymbol? symbol)
    {
        if (!string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)) return;
        if (callerNs == "Pal.Game" || IsInNamespace(callerNs, "Pal.Game.Editor") || IsInNamespace(callerNs, "Pal.Game.Profiles") || IsInNamespace(callerNs, "Pal.Game.Resources"))
            return;

        INamedTypeSymbol? type = symbol switch
        {
            INamedTypeSymbol t => t,
            IMethodSymbol m => m.ContainingType,
            IPropertySymbol p => p.ContainingType,
            IFieldSymbol f => f.ContainingType,
            _ => null
        };
        if (type is null) return;

        string fullName = type.ToDisplayString();
        if (fullName is "Pal.Game.Resources.PalNpcInteractionProfile" or "Pal.Game.Profiles.NativeNpcInteractionProfile")
        {
            context.ReportDiagnostic(Diagnostic.Create(
                LayerViolationRule,
                location,
                callerNs,
                fullName,
                "M3 独立对话切片（PalNpcInteractionProfile / NativeNpcInteractionProfile）已冻结，禁止正式视图/运行时子域反向依赖。",
                "请通过正式世界/剧情契约或 Pal.Core 共享模型通信，不要引用冻结的 M3 切片类型。"));
        }
    }

    private static void AnalyzeProductionAndPresentationInvocations(SyntaxNodeAnalysisContext context)
    {
        string assemblyName = context.Compilation.AssemblyName ?? string.Empty;
        var invocation = (InvocationExpressionSyntax)context.Node;
        if (context.SemanticModel.GetOperation(invocation, context.CancellationToken) is not IInvocationOperation op)
            return;

        IMethodSymbol method = op.TargetMethod;
        string? owner = method.ContainingType?.ToDisplayString();

        // 1. PAL0003: Forbid Environment.GetEnvironmentVariable("PAL_E2E_*") in production assemblies
        if (assemblyName is "Pal.Core" or "Pal.Game"
            && owner == "System.Environment"
            && method.Name == "GetEnvironmentVariable"
            && op.Arguments.Length > 0
            && op.Arguments[0].Value.ConstantValue is { HasValue: true, Value: string envName }
            && envName.StartsWith("PAL_E2E_", StringComparison.OrdinalIgnoreCase))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                ProductionTestHookRule,
                invocation.GetLocation(),
                envName));
            return;
        }

        // 2. PAL0009: Presentation RNG & SceneTree.Quit invariants in Pal.Game
        if (assemblyName == "Pal.Game")
        {
            string callerNs = GetEnclosingNamespace(invocation);
            if ((IsGameViewNamespace(callerNs, out _) || IsInNamespace(callerNs, "Pal.Game.Rendering"))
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

            if (!IsInNamespace(callerNs, "Pal.Game.Editor")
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

            // 3. PAL0013: Forbid OS.GetCmdlineArgs / OS.GetCmdlineUserArgs / Environment.GetCommandLineArgs
            // in Pal.Game runtime outside GameStartup and Editor.
            if (!IsInNamespace(callerNs, "Pal.Game.Editor")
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

            // 4. PAL0014: Forbid PalUiSpriteSheet.TryGetSlice silent-skip in Pal.Game runtime
            // outside PalUiSpriteSheet itself and Editor.
            if (!IsInNamespace(callerNs, "Pal.Game.Editor")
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

    private static void AnalyzeCatchClause(SyntaxNodeAnalysisContext context)
    {
        var catchClause = (CatchClauseSyntax)context.Node;
        if (catchClause.Declaration is not null || catchClause.Filter is not null) return;
        if (catchClause.Block.Statements.Count != 0) return;

        string callerNs = GetEnclosingNamespace(catchClause);
        if (string.Equals(context.Compilation.AssemblyName, "Pal.Game", StringComparison.Ordinal)
            && IsInNamespace(callerNs, "Pal.Game.Editor"))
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

    private static void AnalyzeLoggingInvocation(OperationAnalysisContext context)
    {
        if (context.Operation is not IInvocationOperation invocation) return;
        IMethodSymbol target = invocation.TargetMethod;
        string? owner = target.ContainingType?.ToDisplayString();

        // PAL0016: forbid ILogger.BeginScope / LoggerExtensions.BeginScope
        if (target.Name == "BeginScope"
            && (owner == "Microsoft.Extensions.Logging.ILogger"
                || owner == "Microsoft.Extensions.Logging.LoggerExtensions"
                || ImplementsInterface(target.ContainingType, "Microsoft.Extensions.Logging.ILogger")))
        {
            context.ReportDiagnostic(Diagnostic.Create(
                LoggingContractViolationRule,
                invocation.Syntax.GetLocation(),
                $"调用了禁止的日志作用域方法 '{owner}.{target.Name}'",
                "结构化日志禁止使用 ILogger.BeginScope（ADR-0018），以避免隐式作用域状态泄漏与跨帧异步上下文错乱。",
                "请改用 [LoggerMessage] 的显式强类型参数传递上下文属性。"));
            return;
        }

        // PAL0016: forbid Pal.Summary.* logger categories
        if (target.Name == "CreateLogger"
            && (owner == "Microsoft.Extensions.Logging.ILoggerFactory"
                || owner == "Microsoft.Extensions.Logging.LoggerFactoryExtensions"
                || ImplementsInterface(target.ContainingType, "Microsoft.Extensions.Logging.ILoggerFactory")))
        {
            foreach (IArgumentOperation arg in invocation.Arguments)
            {
                if (arg.Value.ConstantValue is { HasValue: true, Value: string category }
                    && (string.Equals(category, "Pal.Summary", StringComparison.OrdinalIgnoreCase)
                        || category.StartsWith("Pal.Summary.", StringComparison.OrdinalIgnoreCase)))
                {
                    context.ReportDiagnostic(Diagnostic.Create(
                        LoggingContractViolationRule,
                        arg.Syntax.GetLocation(),
                        $"创建了禁止的汇总日志类别 '{category}'",
                        "ADR-0018 要求每个类使用单类别 ILogger<TSelf> 配合 LogLevel 与 [LoggerMessage] EventName，禁止平行维护 Pal.Summary.* 类别。",
                        "请改为注入 ILogger<TSelf> 或以当前类型全名创建单一类别日志器。"));
                    break;
                }
            }
            return;
        }

        bool isLoggerExtensions = owner == "Microsoft.Extensions.Logging.LoggerExtensions"
            && target.Name is "LogTrace" or "LogDebug" or "LogInformation" or "LogWarning" or "LogError" or "LogCritical" or "Log";
        bool isILoggerLog = owner == "Microsoft.Extensions.Logging.ILogger" && target.Name == "Log";
        bool isLoggerMessageMethod = HasLoggerMessageAttribute(target);

        if (!isLoggerExtensions && !isILoggerLog && !isLoggerMessageMethod) return;

        foreach (IArgumentOperation arg in invocation.Arguments)
        {
            if (isLoggerExtensions
                && string.Equals(arg.Parameter?.Name, "message", StringComparison.Ordinal)
                && arg.Value.ConstantValue is { HasValue: true, Value: string template }
                && ContainsDestructuringPlaceholder(template))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    LoggingPayloadAndDestructuringForbiddenRule,
                    arg.Syntax.GetLocation(),
                    "日志消息模板使用了禁止的 {@...} 解构语法",
                    "请改为显式标量占位符（如计数、长度、资源 ID 或 SHA-256 摘要），勿使用 {@...} 解构对象。"));
                continue;
            }

            if (arg.Parameter?.IsParams == true
                && UnwrapConversions(arg.Value) is IArrayCreationOperation arrayCreation
                && arrayCreation.Initializer is not null)
            {
                foreach (IOperation elem in arrayCreation.Initializer.ElementValues)
                {
                    IOperation inner = UnwrapConversions(elem);
                    if (IsForbiddenBinaryPayloadType(inner.Type))
                    {
                        context.ReportDiagnostic(Diagnostic.Create(
                            LoggingPayloadAndDestructuringForbiddenRule,
                            elem.Syntax.GetLocation(),
                            $"向日志调用传入了原始二进制载荷类型 '{inner.Type!.ToDisplayString()}'",
                            "请改为记录字节长度、条目计数、资源 ID 或 SHA-256 摘要，禁止直接记录原始二进制缓冲区或字节数组字典。"));
                    }
                }
                continue;
            }

            IOperation unwrapped = UnwrapConversions(arg.Value);
            if (IsForbiddenBinaryPayloadType(unwrapped.Type))
            {
                context.ReportDiagnostic(Diagnostic.Create(
                    LoggingPayloadAndDestructuringForbiddenRule,
                    arg.Syntax.GetLocation(),
                    $"向日志调用传入了原始二进制载荷类型 '{unwrapped.Type!.ToDisplayString()}'",
                    "请改为记录字节长度、条目计数、资源 ID 或 SHA-256 摘要，禁止直接记录原始二进制缓冲区或字节数组字典。"));
            }
        }
    }

    private static void AnalyzeLoggerMessageMethod(SymbolAnalysisContext context)
    {
        if (context.Symbol is not IMethodSymbol method) return;

        AttributeData? loggerMessageAttr = null;
        foreach (AttributeData attr in method.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == "Microsoft.Extensions.Logging.LoggerMessageAttribute")
            {
                loggerMessageAttr = attr;
                break;
            }
        }

        if (loggerMessageAttr is null) return;

        // PAL0016: [LoggerMessage] must not be declared inside (or nested inside) a Godot.GodotObject / Godot.Node subclass
        for (INamedTypeSymbol? enclosing = method.ContainingType; enclosing is not null; enclosing = enclosing.ContainingType)
        {
            if (DerivesFromGodotObject(enclosing))
            {
                Location methodLocation = method.Locations.FirstOrDefault() ?? Location.None;
                context.ReportDiagnostic(Diagnostic.Create(
                    LoggingContractViolationRule,
                    methodLocation,
                    $"[LoggerMessage] 方法 '{method.Name}' 直接或嵌套声明在 GodotObject 子类 '{enclosing.Name}' 中",
                    "Godot 源生成器与 Microsoft.Extensions.Logging [LoggerMessage] 源生成器在同一 GodotObject/Node 类型层级中存在生成冲突与职责混杂（ADR-0018）。",
                    "请将 [LoggerMessage] 方法移至独立的非 GodotObject internal static partial class *Log 辅助类中。"));
                break;
            }
        }

        string? template = null;
        foreach (var named in loggerMessageAttr.NamedArguments)
        {
            if (named.Key == "Message" && named.Value.Value is string namedTemplate)
            {
                template = namedTemplate;
                break;
            }
        }

        if (template is null)
        {
            foreach (TypedConstant ctorArg in loggerMessageAttr.ConstructorArguments)
            {
                if (ctorArg.Value is string ctorTemplate)
                {
                    template = ctorTemplate;
                    break;
                }
            }
        }

        if (template is not null && ContainsDestructuringPlaceholder(template))
        {
            Location attrLocation = loggerMessageAttr.ApplicationSyntaxReference?.GetSyntax(context.CancellationToken).GetLocation()
                ?? method.Locations.FirstOrDefault()
                ?? Location.None;
            context.ReportDiagnostic(Diagnostic.Create(
                LoggingPayloadAndDestructuringForbiddenRule,
                attrLocation,
                $"[LoggerMessage] 方法 '{method.Name}' 的消息模板使用了禁止的 {{@...}} 解构语法",
                "请改为显式标量占位符（如计数、长度、资源 ID 或 SHA-256 摘要），勿使用 {@...} 解构对象。"));
        }

        foreach (IParameterSymbol param in method.Parameters)
        {
            if (IsForbiddenBinaryPayloadType(param.Type))
            {
                Location paramLocation = param.Locations.FirstOrDefault()
                    ?? method.Locations.FirstOrDefault()
                    ?? Location.None;
                context.ReportDiagnostic(Diagnostic.Create(
                    LoggingPayloadAndDestructuringForbiddenRule,
                    paramLocation,
                    $"[LoggerMessage] 方法 '{method.Name}' 参数 '{param.Name}' 使用了原始二进制载荷类型 '{param.Type.ToDisplayString()}'",
                    "请改为记录字节长度、条目计数、资源 ID 或 SHA-256 摘要，禁止在日志参数中传递原始二进制缓冲区或字节数组字典。"));
            }
        }
    }

    private static bool HasLoggerMessageAttribute(IMethodSymbol method)
    {
        foreach (AttributeData attr in method.GetAttributes())
        {
            if (attr.AttributeClass?.ToDisplayString() == "Microsoft.Extensions.Logging.LoggerMessageAttribute")
                return true;
        }
        return false;
    }

    private static bool ImplementsInterface(INamedTypeSymbol? type, string interfaceFullName)
    {
        if (type is null) return false;
        foreach (INamedTypeSymbol iface in type.AllInterfaces)
        {
            if (iface.ToDisplayString() == interfaceFullName)
                return true;
        }
        return false;
    }

    private static bool DerivesFromGodotObject(INamedTypeSymbol? type)
    {
        for (INamedTypeSymbol? cur = type; cur is not null; cur = cur.BaseType)
        {
            string display = cur.ToDisplayString();
            if (display is "Godot.GodotObject" or "Godot.Node")
                return true;
        }
        return false;
    }

    private static IOperation UnwrapConversions(IOperation operation)
    {
        IOperation current = operation;
        while (current is IConversionOperation conversion)
        {
            current = conversion.Operand;
        }
        return current;
    }

    private static bool IsForbiddenBinaryPayloadType(ITypeSymbol? type)
    {
        if (type is null) return false;

        if (type is IArrayTypeSymbol arrayType)
        {
            return arrayType.ElementType.SpecialType == SpecialType.System_Byte;
        }

        if (type is not INamedTypeSymbol named) return false;

        if (named.IsGenericType
            && named.TypeArguments.Length == 1
            && named.TypeArguments[0].SpecialType == SpecialType.System_Byte)
        {
            string originalDef = named.OriginalDefinition.ToDisplayString();
            if (originalDef is "System.ReadOnlyMemory<T>" or "System.Memory<T>" or "System.ReadOnlySpan<T>" or "System.Span<T>")
            {
                return true;
            }
        }

        if (IsByteArrayDictionaryType(named))
        {
            return true;
        }

        foreach (INamedTypeSymbol iface in named.AllInterfaces)
        {
            if (IsByteArrayDictionaryType(iface))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsByteArrayDictionaryType(INamedTypeSymbol named)
    {
        if (!named.IsGenericType || named.TypeArguments.Length != 2) return false;
        string originalDef = named.OriginalDefinition.ToDisplayString();
        if (originalDef is not ("System.Collections.Generic.IDictionary<TKey, TValue>"
            or "System.Collections.Generic.IReadOnlyDictionary<TKey, TValue>"))
        {
            return false;
        }

        return named.TypeArguments[1] is IArrayTypeSymbol valueArray
            && valueArray.ElementType.SpecialType == SpecialType.System_Byte;
    }

    private static bool ContainsDestructuringPlaceholder(string template)
    {
        int i = 0;
        while (i < template.Length)
        {
            if (template[i] != '{')
            {
                i++;
                continue;
            }

            int braceCount = 0;
            while (i < template.Length && template[i] == '{')
            {
                braceCount++;
                i++;
            }

            if ((braceCount & 1) == 1 && i < template.Length && template[i] == '@')
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUpperCoreNamespace(string ns, bool allowState) =>
        (ns == "Pal.Core" || IsInNamespace(ns, "Pal.Core"))
        && !IsInNamespace(ns, "Pal.Core.Shared")
        && !(allowState && IsInNamespace(ns, "Pal.Core.State"));

    private static bool IsUpperGameNamespace(string ns) =>
        IsInNamespace(ns, "Pal.Game") && !IsInNamespace(ns, "Pal.Game.Resources");

    private static bool IsGameViewNamespace(string ns, out string viewRoot)
    {
        if (IsInNamespace(ns, "Pal.Game.Dialogue")) { viewRoot = "Pal.Game.Dialogue"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Battle")) { viewRoot = "Pal.Game.Battle"; return true; }
        if (IsInNamespace(ns, "Pal.Game.UI")) { viewRoot = "Pal.Game.UI"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Cutscene")) { viewRoot = "Pal.Game.Cutscene"; return true; }
        if (IsInNamespace(ns, "Pal.Game.Audio")) { viewRoot = "Pal.Game.Audio"; return true; }
        viewRoot = string.Empty;
        return false;
    }

    private static bool IsInNamespace(string candidate, string root) =>
        string.Equals(candidate, root, StringComparison.Ordinal)
        || (candidate.Length > root.Length
            && candidate.StartsWith(root, StringComparison.Ordinal)
            && candidate[root.Length] == '.');

    private static string GetEnclosingNamespace(SyntaxNode node)
    {
        var decl = node.FirstAncestorOrSelf<BaseNamespaceDeclarationSyntax>();
        if (decl is not null) return decl.Name.ToString();

        var root = node.SyntaxTree.GetRoot();
        var fileScoped = root.DescendantNodes().OfType<FileScopedNamespaceDeclarationSyntax>().FirstOrDefault();
        if (fileScoped is not null) return fileScoped.Name.ToString();

        var firstNs = root.DescendantNodes().OfType<NamespaceDeclarationSyntax>().FirstOrDefault();
        return firstNs?.Name.ToString() ?? string.Empty;
    }
}
