using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable schema contract for a host-declared read-only narrative query function callable inside Yarn expressions.
/// </summary>
public sealed class NarrativeQuerySchema
{
    public NarrativeQuerySchema(
        string name,
        IEnumerable<NarrativeParameterSpec> parameters,
        NarrativeScalarType returnType,
        IEnumerable<NarrativeContextId> allowedContexts)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Query name cannot be null or whitespace.", nameof(name));
        }

        var trimmedName = name.Trim();
        if (trimmedName.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Query name cannot contain whitespace.", nameof(name));
        }

        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(allowedContexts);

        if (!Enum.IsDefined(returnType))
        {
            throw new ArgumentException("ReturnType must be a defined NarrativeScalarType.", nameof(returnType));
        }

        var paramList = new List<NarrativeParameterSpec>();
        foreach (var param in parameters)
        {
            ArgumentNullException.ThrowIfNull(param);
            paramList.Add(param);
        }

        var contextSet = new HashSet<NarrativeContextId>();
        foreach (var context in allowedContexts)
        {
            if (!context.IsValid)
            {
                throw new ArgumentException("AllowedContexts cannot contain an invalid NarrativeContextId.", nameof(allowedContexts));
            }

            contextSet.Add(context);
        }

        if (contextSet.Count == 0)
        {
            throw new ArgumentException("Query must allow at least one execution context.", nameof(allowedContexts));
        }

        Name = trimmedName;
        Parameters = new ReadOnlyCollection<NarrativeParameterSpec>(paramList);
        ReturnType = returnType;
        AllowedContexts = contextSet.ToFrozenSet();
    }

    public string Name { get; }

    public IReadOnlyList<NarrativeParameterSpec> Parameters { get; }

    public NarrativeScalarType ReturnType { get; }

    public IReadOnlySet<NarrativeContextId> AllowedContexts { get; }
}
