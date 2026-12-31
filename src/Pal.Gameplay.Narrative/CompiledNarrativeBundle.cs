using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using Google.Protobuf;
using Yarn;

namespace Pal.Gameplay.Narrative;

/// <summary>
/// Immutable compiled narrative bundle containing the compiled <see cref="Yarn.Program"/>,
/// string table, and pre-extracted node metadata for zero-reparse downstream consumption.
/// </summary>
public sealed class CompiledNarrativeBundle
{
    private readonly Program _program;
    private readonly byte[] _programBytes;

    internal CompiledNarrativeBundle(
        Program program,
        IEnumerable<string> documentNames,
        IEnumerable<NarrativeNodeMetadata> nodes,
        IDictionary<string, NarrativeStringEntry> stringTable,
        NarrativeSchemaRegistry? schema = null)
    {
        ArgumentNullException.ThrowIfNull(program);
        ArgumentNullException.ThrowIfNull(documentNames);
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(stringTable);

        _program = program.Clone();
        _programBytes = _program.ToByteArray();

        DocumentNames = new ReadOnlyCollection<string>(documentNames.ToArray());

        var nodeList = nodes.ToArray();
        Nodes = new ReadOnlyCollection<NarrativeNodeMetadata>(nodeList);

        var nodesByTitle = new Dictionary<string, NarrativeNodeMetadata>(StringComparer.Ordinal);
        foreach (var node in nodeList)
        {
            nodesByTitle[node.Title] = node;
        }

        NodesByTitle = new ReadOnlyDictionary<string, NarrativeNodeMetadata>(nodesByTitle);
        StringTable = new ReadOnlyDictionary<string, NarrativeStringEntry>(
            new Dictionary<string, NarrativeStringEntry>(stringTable, StringComparer.Ordinal));
        Schema = schema;
    }

    /// <summary>
    /// Returns an isolated deep clone of the compiled <see cref="Yarn.Program"/> so callers cannot mutate bundle state.
    /// </summary>
    public Program Program => _program.Clone();

    /// <summary>
    /// Read-only protobuf byte representation of the compiled <see cref="Yarn.Program"/>.
    /// </summary>
    public ReadOnlyMemory<byte> ProgramBytes => _programBytes;

    /// <summary>
    /// Schema registry used to validate this bundle, or <see langword="null"/> for schema-less compilation.
    /// </summary>
    public NarrativeSchemaRegistry? Schema { get; }

    public IReadOnlyList<string> DocumentNames { get; }

    public IReadOnlyList<NarrativeNodeMetadata> Nodes { get; }

    public IReadOnlyDictionary<string, NarrativeNodeMetadata> NodesByTitle { get; }

    public IReadOnlyDictionary<string, NarrativeStringEntry> StringTable { get; }

    public bool TryGetNode(string title, [NotNullWhen(true)] out NarrativeNodeMetadata? node)
    {
        if (string.IsNullOrEmpty(title))
        {
            node = null;
            return false;
        }

        return NodesByTitle.TryGetValue(title, out node);
    }
}
