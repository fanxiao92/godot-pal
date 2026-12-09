namespace Pal.Core.Battle;

public enum BattleCommandKind { Attack, AttackAll, Magic, CooperativeMagic, UseItem, ThrowItem, Defend, Flee }
/// <summary>A value command: actor and targets use the current battle's stable slot indices.</summary>
public sealed record BattleCommand(BattleCommandKind Kind, int PartyIndex = 0, int TargetSlot = -1, int ObjectId = 0);
