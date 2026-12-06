using Pal.Core.Events;
using Pal.Core.Legacy;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class ArchitectureContractTests
{
    private static readonly string[] ExpectedFrozenLegacyPublicTypes =
    [
        "BattleClosure",
        "BattleClosureEntry",
        "BattleContextIdentity",
        "BattleContextLayout",
        "BattleContextProvenance",
        "BattleEventObjectSnapshot",
        "BattleEventObjectState",
        "BattleFieldSource",
        "BattleLeaderSnapshot",
        "BattleLeaderState",
        "BattleResourceReference",
        "BattleSceneEntrySnapshot",
        "BattleSceneEntryState",
        "BattleWorldSnapshot",
        "BattleWorldState",
        "FirstMandatoryBattleClosure",
        "FirstMandatoryBattleClosureReceipt",
        "FirstMandatoryBattleEnvelope",
        "FirstMandatoryBattleEnvelopeCodec",
        "FirstMandatoryBattleImageClosure",
        "FirstMandatoryBattleProfile",
        "FirstMandatoryBattleSession",
        "FirstMandatoryBattleSessionState",
        "FirstMandatoryBattleTriggerRequest",
    ];

    [Fact]
    public void Frozen_PalCoreLegacy_slice_exposes_exact_public_type_set_without_new_feature_expansion()
    {
        var actual = typeof(FirstMandatoryBattleSession).Assembly
            .GetExportedTypes()
            .Where(t => t.Namespace == "Pal.Core.Legacy")
            .Select(t => t.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(ExpectedFrozenLegacyPublicTypes, actual);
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
