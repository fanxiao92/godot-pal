using Pal.Core.Events;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ArchitectureContractTests
{
    [Fact]
    public void PalCoreLegacy_namespace_is_completely_retired()
    {
        var actual = typeof(TriggerScriptSession).Assembly
            .GetExportedTypes()
            .Where(t => t.Namespace == "Pal.Core.Legacy")
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Empty(actual);
    }

    [Fact]
    public void Trigger_and_Auto_executors_achieve_full_164_and_156_opcode_closure_with_zero_partial_gaps()
    {
        Assert.Equal(164, TriggerScriptSession.SupportedOpcodes.Count);
        Assert.All(TriggerScriptSession.SupportedOpcodes.Values, cap => Assert.Equal(OpcodeSupportLevel.Full, cap.Level));

        Assert.Equal(156, DynamicEventSession.SupportedOpcodes.Count);
        Assert.All(DynamicEventSession.SupportedOpcodes.Values, cap => Assert.Equal(OpcodeSupportLevel.Full, cap.Level));
    }
}
