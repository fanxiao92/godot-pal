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
        StoryBattleSettlementPage? confirmed = null;
        bool Exploring() => !main.WorldBattleActive && main.Dynamic?.Phase == DynamicEventPhase.Exploring;
        bool NewPage() => main.WorldBattleMode == StoryBattlePresentation.Settlement
            && main.WorldBattleView?.SettlementPage is { } page && !ReferenceEquals(page, confirmed);

        while (true)
        {
            ulong now = Time.GetTicksMsec();
            if (now > deadline) throw new TimeoutException($"Timed out waiting for: {reason}");
            await host.WaitFor(() => Exploring() || NewPage(), reason, (int)(deadline - now));
            if (Exploring()) return;
            confirmed = main.WorldBattleView!.SettlementPage;
            host.Tap(Key.Enter);
        }
    }
}
