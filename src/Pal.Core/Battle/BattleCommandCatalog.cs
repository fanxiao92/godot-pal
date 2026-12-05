namespace Pal.Core.Battle;

public enum BattleCommandTarget { None, Enemy, Ally, AllEnemies, AllAllies }

/// <summary>A canonical player command and the side its target belongs to.</summary>
public sealed record BattleCommandOption(BattleCommand Command, BattleCommandTarget Target);

/// <summary>Stable, side-effect-free choices for one member at the current selection boundary.</summary>
public sealed record BattleCommandCatalog(IReadOnlyList<BattleCommandOption> Options)
{
    public static BattleCommandCatalog Empty { get; } = new(Array.Empty<BattleCommandOption>());
}
