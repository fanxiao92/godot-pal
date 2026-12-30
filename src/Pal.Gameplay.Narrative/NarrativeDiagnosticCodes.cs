namespace Pal.Gameplay.Narrative;

/// <summary>
/// Stable diagnostic codes emitted by the offline static validation pipeline in <see cref="NarrativeCompiler"/>.
/// </summary>
public static class NarrativeDiagnosticCodes
{
    public const string MissingContextHeader = "NARR_MISSING_CONTEXT_HEADER";
    public const string UnknownContext = "NARR_UNKNOWN_CONTEXT";

    public const string CommandSyntaxError = "NARR_COMMAND_SYNTAX_ERROR";
    public const string UnknownCommand = "NARR_UNKNOWN_COMMAND";
    public const string CommandContextNotAllowed = "NARR_COMMAND_CONTEXT_NOT_ALLOWED";
    public const string CommandArityMismatch = "NARR_COMMAND_ARITY_MISMATCH";
    public const string CommandArgumentTypeMismatch = "NARR_COMMAND_ARGUMENT_TYPE_MISMATCH";

    public const string UnknownQuery = "NARR_UNKNOWN_QUERY";
    public const string QueryContextNotAllowed = "NARR_QUERY_CONTEXT_NOT_ALLOWED";
    public const string QueryArityMismatch = "NARR_QUERY_ARITY_MISMATCH";
    public const string QueryArgumentTypeMismatch = "NARR_QUERY_ARGUMENT_TYPE_MISMATCH";

    public const string UndeclaredDynamicBinding = "NARR_UNDECLARED_DYNAMIC_BINDING";
    public const string DynamicBindingTypeMismatch = "NARR_DYNAMIC_BINDING_TYPE_MISMATCH";

    public const string MissingScopeHeader = "NARR_MISSING_SCOPE_HEADER";
    public const string UnknownGlobalReference = "NARR_UNKNOWN_GLOBAL_REFERENCE";
    public const string UnknownScopedReference = "NARR_UNKNOWN_SCOPED_REFERENCE";
}
