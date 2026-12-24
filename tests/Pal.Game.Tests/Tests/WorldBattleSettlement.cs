using System;
using System.Threading.Tasks;
using Godot;
using Pal.Core.Events;
using Pal.Game.Battle;

namespace Pal.Game.Tests;

internal static class WorldBattleSettlement
{
    public static async Task AdvanceToExploration(WorldBoundaryHost host, string reason)
    {
        var main = host.Main;
        ulong deadline = Time.GetTicksMsec() + 10000;
        bool Exploring() => !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring;
        bool Settling() => main.WorldBattleActive && main.WorldBattleMode == StoryBattlePresentation.Settlement;
        int RemainingMs()
        {
            ulong now = Time.GetTicksMsec();
            if (now > deadline) throw new TimeoutException($"Timed out waiting for: {reason}");
            return (int)(deadline - now);
        }

        while (true)
        {
            await host.WaitFor(() => Exploring() || Settling(), reason, RemainingMs());
            if (Exploring()) return;
            var page = main.WorldBattleView?.SettlementPage
                ?? throw new InvalidOperationException($"Settlement has no page while waiting for: {reason}");
            host.Tap(Key.Enter);
            // Settlement consumes Confirm on this update; a later automatic advance must not count.
            await host.AwaitUpdates(1, RemainingMs());
            if (Settling() && ReferenceEquals(page, main.WorldBattleView?.SettlementPage))
                throw new InvalidOperationException($"Enter left settlement on the same {page.GetType().Name} page: {reason}");
        }
    }
}
