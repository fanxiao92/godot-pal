using System.Collections.Frozen;
using System.Collections.ObjectModel;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable schema contract for a single host-declared narrative command (<c>&lt;&lt;name args...&gt;&gt;</c>).
/// </summary>
public sealed class NarrativeCommandSchema
{
    public NarrativeCommandSchema(
        string name,
        IEnumerable<NarrativeParameterSpec> parameters,
        IEnumerable<NarrativeContextId> allowedContexts,
        NarrativeSkipBehavior skipBehavior,
        bool stopsSkip = false)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Command name cannot be null or whitespace.", nameof(name));
        }

        var trimmedName = name.Trim();
        if (trimmedName.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException("Command name cannot contain whitespace.", nameof(name));
        }

        ArgumentNullException.ThrowIfNull(parameters);
        ArgumentNullException.ThrowIfNull(allowedContexts);

        if (!Enum.IsDefined(skipBehavior))
        {
            throw new ArgumentException("SkipBehavior must be a defined NarrativeSkipBehavior.", nameof(skipBehavior));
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
            throw new ArgumentException("Command must allow at least one execution context.", nameof(allowedContexts));
        }

        Name = trimmedName;
        Parameters = new ReadOnlyCollection<NarrativeParameterSpec>(paramList);
        AllowedContexts = contextSet.ToFrozenSet();
        SkipBehavior = skipBehavior;
        StopsSkip = stopsSkip;
    }

    public string Name { get; }

    public IReadOnlyList<NarrativeParameterSpec> Parameters { get; }

    public IReadOnlySet<NarrativeContextId> AllowedContexts { get; }

    public NarrativeSkipBehavior SkipBehavior { get; }

    public bool StopsSkip { get; }
}
