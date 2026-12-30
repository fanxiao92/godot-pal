using System.Collections.Frozen;
using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;

namespace Pal.Rpg.Battle.Setup;

/// <summary>
/// Static command execution context classification used to enforce the battle-only script whitelist.
/// </summary>
public enum BattleScriptCommandContext
{
    BattleAllowed = 0,
    ExplorationOnly = 1,
    Unknown = 2,
}

/// <summary>
/// Immutable description of a single command invoked inside a narrative script.
/// </summary>
public sealed record BattleScriptCommandUsage(
    string CommandName,
    BattleScriptCommandContext Context);

/// <summary>
/// Immutable static metadata descriptor for an in-battle script, decoupled from the runtime narrative VM.
/// </summary>
public sealed class BattleScriptDescriptor
{
    public BattleScriptDescriptor(
        string scriptId,
        IEnumerable<string>? entryNodes = null,
        IEnumerable<BattleScriptCommandUsage>? commands = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(scriptId);

        ScriptId = scriptId;
        EntryNodes = FreezeEntryNodes(entryNodes);
        Commands = FreezeCommands(commands);
    }

    public string ScriptId { get; }

    public IReadOnlySet<string> EntryNodes { get; }

    public IReadOnlyList<BattleScriptCommandUsage> Commands { get; }

    private static IReadOnlySet<string> FreezeEntryNodes(IEnumerable<string>? entryNodes)
    {
        if (entryNodes is null)
        {
            return FrozenSet<string>.Empty;
        }

        var set = entryNodes
            .Where(static node => !string.IsNullOrWhiteSpace(node))
            .ToFrozenSet(StringComparer.Ordinal);
        return set.Count == 0 ? FrozenSet<string>.Empty : set;
    }

    private static IReadOnlyList<BattleScriptCommandUsage> FreezeCommands(
        IEnumerable<BattleScriptCommandUsage>? commands)
    {
        if (commands is null)
        {
            return ReadOnlyCollection<BattleScriptCommandUsage>.Empty;
        }

        BattleScriptCommandUsage[] copy = commands.ToArray();
        return copy.Length == 0
            ? ReadOnlyCollection<BattleScriptCommandUsage>.Empty
            : Array.AsReadOnly(copy);
    }
}

/// <summary>
/// Minimal read-only script catalog contract decoupling battle setup / encounter validation
/// from narrative script compilation and execution.
/// </summary>
public interface IBattleScriptCatalog
{
    bool TryGetScript(string scriptId, [NotNullWhen(true)] out BattleScriptDescriptor? descriptor);
}