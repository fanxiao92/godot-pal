using System;
using System.Collections.Immutable;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Pal.Analyzers;

/// <summary>Compile-time structured logging guardrails (PAL0015–PAL0016, ADR-0018):
/// forbids raw binary payloads and {@...} destructuring in ILogger / [LoggerMessage] calls,
/// and forbids ILogger.BeginScope, Pal.Summary.* logger categories, and [LoggerMessage] inside GodotObject/Node.</summary>
[DiagnosticAnalyzer(LanguageNames.CSharp)]
public sealed class LoggingContractAnalyzer : DiagnosticAnalyzer
{
    public const string LoggingPayloadAndDestructuringForbiddenId = "PAL0015";
    public const string LoggingContractViolationId = "PAL0016";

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
            LoggingPayloadAndDestructuringForbiddenRule,
            LoggingContractViolationRule);

    public override void Initialize(AnalysisContext context)
    {
        context.ConfigureGeneratedCodeAnalysis(GeneratedCodeAnalysisFlags.None);
        context.EnableConcurrentExecution();

        context.RegisterOperationAction(AnalyzeLoggingInvocation, OperationKind.Invocation);
        context.RegisterSymbolAction(AnalyzeLoggerMessageMethod, SymbolKind.Method);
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
            if (AnalyzerSymbolHelpers.DerivesFromType(enclosing, "Godot.GodotObject")
                || AnalyzerSymbolHelpers.DerivesFromType(enclosing, "Godot.Node"))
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
}
