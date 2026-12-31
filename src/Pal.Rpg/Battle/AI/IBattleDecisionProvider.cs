using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.AI;

/// <summary>
/// Pluggable, stateless decision contract shared by player proxies, built-in auto-party agents,
/// and enemy AI. Reads only an immutable <see cref="BattleSnapshotView"/> and consumes randomness
/// strictly through the battle's deterministic <see cref="BattleRandom"/>.
/// </summary>
public interface IBattleDecisionProvider
{
    BattleCommand DecideCommand(BattleSnapshotView snapshot, string actorUnitId, BattleRandom random);
}
