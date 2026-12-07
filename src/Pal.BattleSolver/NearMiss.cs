using Pal.Core.Battle;

namespace Pal.BattleSolver;

public sealed record NearMiss(long Score, ClassicBattlePhase Outcome, IReadOnlyList<RoundCommands> Rounds,
    string EventHash, uint RandomState, NearMissDiagnosis Diagnosis)
{
    public string Endpoint { get; init; } = "terminal";
    public int EventCount { get; init; }
}

public sealed record FatalState(int RoleId, int Round, IReadOnlyList<BattleStatus> Statuses, IReadOnlyList<int> PoisonIds);
public sealed record ExhaustedResource(string Kind, int Id, int Round);
public sealed record NearMissDiagnosis(long EnemyRemainingHp, int? FirstDeathRound, long DamageShortfallHp,
    long SurvivalShortfallHpLowerBound, int? ResourceExhaustionRound, IReadOnlyList<FatalState> FatalStates,
    IReadOnlyList<ExhaustedResource> ExhaustedResources)
{
    public string Meaning { get; init; } = "Damage shortfall is observed remaining enemy HP, not predicted extra attack power. Survival shortfall sums, for each distinct knocked-out member, observed lethal overkill damage + 1 (or 1 HP when no raw lethal damage was observed), not sufficient healing. Fatal states were present at first observed knockout; causation is unproven. Item exhaustion refers to bag stock, not loss of equipped copies. Round 0 means already knocked out at setup; null exhaustion means no positive-to-zero transition was observed, not unlimited resources.";

    internal static NearMissDiagnosis Observe(IReadOnlyList<BattleEvent> events, ClassicBattleView endpoint)
    {
        var deaths = new Dictionary<int, FatalState>();
        var deathShortfalls = new Dictionary<int, long>();
        var prevHp = new Dictionary<int, int>();
        var resources = new Dictionary<(string, int), ExhaustedResource>();
        var mp = new Dictionary<int, int>();
        var items = new Dictionary<int, int>();
        for (int index = 0; index < events.Count; index++)
        {
            var e = events[index];
            int round = index == 0 ? 0 : e.Combat.Round;
            var action = e.Combat.LastAction;
            foreach (var player in e.Combat.Players)
            {
                if (player.Hp <= 0 && !deaths.ContainsKey(player.RoleId))
                {
                    deaths.Add(player.RoleId, new(player.RoleId, round,
                        player.Statuses.Select((turns, status) => (turns, status)).Where(s => s.turns > 0)
                            .Select(s => (BattleStatus)s.status).ToArray(), player.PoisonIds.ToArray()));
                    long shortfall = 1L;
                    long observedDamage = action is null ? 0L : Math.Max((long)e.RawActionDamage, action.Damage);
                    if (action is not null && observedDamage > 0 && (action.TargetId == player.RoleId || action.TargetIndex == player.PartyIndex)
                        && (action.Attacker == ClassicBattleSide.Enemy || action.FriendlyFire)
                        && prevHp.TryGetValue(player.RoleId, out int before) && before > 0)
                    {
                        shortfall = Math.Max(1L, observedDamage - before + 1L);
                    }
                    else if (player.Hp < 0)
                    {
                        shortfall = (long)(-player.Hp) + 1L;
                    }
                    deathShortfalls[player.RoleId] = shortfall;
                }
                prevHp[player.RoleId] = player.Hp;
                if (mp.GetValueOrDefault(player.RoleId) > 0 && player.Mp == 0)
                    resources.TryAdd(("mp", player.RoleId), new("mp", player.RoleId, round));
                mp[player.RoleId] = player.Mp;
            }
            if (e.State.Inventory is { } inventory)
            {
                var current = inventory.ToDictionary(i => i.ItemId, i => i.Amount);
                foreach (var previous in items)
                    if (previous.Value > 0 && current.GetValueOrDefault(previous.Key) == 0)
                        resources.TryAdd(("item", previous.Key), new("item", previous.Key, round));
                items = current;
            }
        }
        long hp = endpoint.Enemies.Sum(e => (long)Math.Max(0, e.Hp));
        long survivalShortfall = deathShortfalls.Values.Sum();
        return new(hp, deaths.Count == 0 ? null : deaths.Values.Min(d => d.Round), hp, survivalShortfall,
            resources.Count == 0 ? null : resources.Values.Min(r => r.Round), deaths.Values.OrderBy(d => d.RoleId).ToArray(),
            resources.Values.OrderBy(r => r.Round).ThenBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Id).ToArray());
    }
}
