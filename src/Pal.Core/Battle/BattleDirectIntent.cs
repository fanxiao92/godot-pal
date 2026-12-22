namespace Pal.Core.Battle;

/// <summary>One learned battle-usable spell exposed for direct-intent selection, including MP sufficiency
/// so UI drawers can render insufficient-MP entries disabled while rejecting direct submission.</summary>
public sealed record BattleMagicIntentOption(
    int MagicObjectId,
    int CostMp,
    bool HasEnoughMp,
    bool IsUsable,
    BattleCommandTarget Target,
    IReadOnlyList<int> ValidTargetSlots)
{
    public bool RequiresTargetSelection => Target is BattleCommandTarget.Enemy or BattleCommandTarget.Ally;
}

/// <summary>Cooperative magic option available to the currently selecting party member.</summary>
public sealed record BattleCooperativeIntentOption(
    int MagicObjectId,
    BattleCommandTarget Target,
    IReadOnlyList<int> ValidTargetSlots)
{
    public bool RequiresTargetSelection => Target is BattleCommandTarget.Enemy or BattleCommandTarget.Ally;
}

/// <summary>One battle-usable or throwable item with remaining turn-available quantity (&gt; 0).</summary>
public sealed record BattleItemIntentOption(
    int ItemObjectId,
    BattleCommandKind Kind,
    int TotalAmount,
    int ReservedAmount,
    int AvailableAmount,
    bool ConsumesOnUse,
    BattleCommandTarget Target,
    IReadOnlyList<int> ValidTargetSlots)
{
    public bool RequiresTargetSelection => Target is BattleCommandTarget.Enemy or BattleCommandTarget.Ally;
}

/// <summary>Side-effect-free direct-intent query snapshot for the currently selecting party member.</summary>
public sealed record BattleDirectIntentCatalog(
    bool IsSelecting,
    int PartyIndex,
    bool CanAttackAll,
    BattleCommandTarget AttackTarget,
    IReadOnlyList<int> ValidAttackTargetSlots,
    bool CanCastMagic,
    IReadOnlyList<BattleMagicIntentOption> Magics,
    bool CanCooperate,
    BattleCooperativeIntentOption? CooperativeMagic,
    IReadOnlyList<BattleItemIntentOption> UsableItems,
    IReadOnlyList<BattleItemIntentOption> ThrowableItems,
    bool CanDefend,
    bool CanFlee,
    bool CanCancelSelection,
    bool IsAutoBattle)
{
    public static BattleDirectIntentCatalog Empty { get; } = new(
        IsSelecting: false,
        PartyIndex: -1,
        CanAttackAll: false,
        AttackTarget: BattleCommandTarget.None,
        ValidAttackTargetSlots: Array.Empty<int>(),
        CanCastMagic: false,
        Magics: Array.Empty<BattleMagicIntentOption>(),
        CanCooperate: false,
        CooperativeMagic: null,
        UsableItems: Array.Empty<BattleItemIntentOption>(),
        ThrowableItems: Array.Empty<BattleItemIntentOption>(),
        CanDefend: false,
        CanFlee: false,
        CanCancelSelection: false,
        IsAutoBattle: false);
}

public enum BattleDirectIntentStatus
{
    Accepted,
    NotSelecting,
    WrongPartyMember,
    Paused,
    Finished,
    InsufficientMp,
    Silenced,
    CooperativeUnavailable,
    ItemUnavailable,
    InvalidTarget,
    CommandUnavailable,
    NothingToCancel,
}

public readonly record struct BattleDirectIntentResult(
    BattleDirectIntentStatus Status,
    string? Reason = null)
{
    public bool Accepted => Status == BattleDirectIntentStatus.Accepted;
}
