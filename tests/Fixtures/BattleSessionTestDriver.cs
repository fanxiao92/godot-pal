using System.Collections.Generic;
using System.Linq;
using Pal.Core.Battle;
using Pal.Core.State;

namespace Pal.Core.Battle;

/// <summary>Read-only observations and explicit offline receipts at the formal battle interface.</summary>
internal static class BattleSessionTestDriver
{
    internal static IReadOnlyDictionary<int, BattleRoleSnapshot> Roles(this BattleSession session) =>
        new System.Collections.ObjectModel.ReadOnlyDictionary<int, BattleRoleSnapshot>(
            session.State.Roles.ToDictionary(role => role.RoleId));

    internal static BattleRoleSnapshot Role(this BattleSession session) =>
        session.Roles()[session.Current.Players[0].RoleId];

    internal static ClassicBattleEndScript? EndScript(this BattleSession session) =>
        session.PendingPause is { Kind: "battleEnd", Caller: int slot } pause
            ? new(slot, session.Current.Enemies[slot].Id, pause.ScriptAddress) : null;

    internal static void AcknowledgePresentations(this BattleSession session)
    {
        while (session.PendingPause is { } pause)
            if (!session.Acknowledge(pause.Sequence))
                throw new System.InvalidOperationException("The current battle pause must accept its own sequence.");
    }

    internal static void AcknowledgeRoundBoundary(this BattleSession session)
    {
        if (session.PendingPause is { Kind: "roundBoundary" } pause && !session.Acknowledge(pause.Sequence))
            throw new System.InvalidOperationException("The current round control must accept its own sequence.");
    }
}
