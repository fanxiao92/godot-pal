using Pal.Extract;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class SchemaAndOpcodeContractTests
{
    private static readonly HashSet<string> ForbiddenStructuredVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "if", "loop", "choice", "sequence", "while", "switch",
    };

    private static readonly HashSet<string> RetiredCrossLayerNames = new(StringComparer.Ordinal)
    {
        "teamId", "giveItem",
    };

    [Fact]
    public void Faithful_OpcodeRegistry_never_introduces_high_level_structured_control_flow_verbs()
    {
        Assert.Equal(165, OpcodeRegistry.ByOpcode.Count);
        foreach (var descriptor in OpcodeRegistry.ByOpcode.Values)
        {
            Assert.DoesNotContain(descriptor.Op, ForbiddenStructuredVerbs);
        }
    }

    [Fact]
    public void OpcodeRegistry_and_DataTables_preserve_canonical_cross_layer_reference_field_names()
    {
        foreach (var descriptor in OpcodeRegistry.ByOpcode.Values)
        {
            Assert.DoesNotContain(descriptor.Op, RetiredCrossLayerNames);
            foreach (var field in descriptor.Fields)
            {
                if (!string.IsNullOrEmpty(field.Name))
                    Assert.DoesNotContain(field.Name, RetiredCrossLayerNames);
            }
        }
    }
}
