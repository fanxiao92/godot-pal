using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Battle;

namespace Pal.Game;

public partial class Main
{
    private Key? storyMenuShortcut;
    private readonly List<int> storyMagicChoices = new();
    private readonly List<int> storyItemChoices = new();
    private int storyMagicIndex;
    private int storyItemIndex;
    private int storyAllySlot;
    private BattleCommandKind storyPendingCommand;
    private IReadOnlyList<BattleCommandOption> storyPendingOptions = [];
    private IReadOnlyList<BattleCommandOption> storyItemOptions = [];

    public IReadOnlyList<int> StoryBattleMagicChoices => storyMagicChoices;
    public IReadOnlyList<int> StoryBattleItemChoices => storyItemChoices;
    public int StoryBattleSelectedMagicIndex => storyMagicIndex;
    public int StoryBattleSelectedItemIndex => storyItemIndex;
    public int StoryBattleSelectedTargetSlot => storyTargetSlot;
    public int StoryBattleSelectedAllySlot => storyAllySlot;

    private bool HandleStoryBattleCommandKey(InputEventKey key)
    {
        if (storyRequest is null || StoryBattleMode != StoryBattlePresentation.AttackMenu
            || !key.Pressed || key.Echo || key.Keycode is not (Key.M or Key.I or Key.T or Key.C)) return false;
        storyMenuShortcut = key.Keycode;
        GetViewport().SetInputAsHandled();
        return true;
    }

    private void ResetStoryBattleCommands()
    {
        storyMenuShortcut = null;
        storyMagicChoices.Clear(); storyItemChoices.Clear();
        storyMagicIndex = storyItemIndex = storyAllySlot = 0;
        storyPendingCommand = BattleCommandKind.Attack;
        storyPendingOptions = storyItemOptions = [];
    }

    private void ProcessStoryBattleCommands(BattleSession session, bool confirm, bool cancel)
    {
        switch (StoryBattleMode)
        {
            case StoryBattlePresentation.AttackMenu:
                if (session.Current.Phase == ClassicBattlePhase.Resolving)
                {
                    StoryBattleMode = StoryBattlePresentation.Resolving;
                    return;
                }
                if (session.Current.SelectingPlayerIndex is not int actor) return;
                if (storyFlee || storyDefend)
                {
                    var kind = storyFlee ? BattleCommandKind.Flee : BattleCommandKind.Defend;
                    storyFlee = storyDefend = false;
                    CommitStoryBattleCommand(session, new(kind, actor));
                    return;
                }
                Key? shortcut = storyMenuShortcut;
                storyMenuShortcut = null;
                if (shortcut == Key.C)
                {
                    OpenStoryBattleTargets(session, session.QueryCommands(actor).Options
                        .Where(option => option.Command.Kind == BattleCommandKind.CooperativeMagic).ToArray());
                    return;
                }
                if (shortcut == Key.M)
                {
                    storyMagicChoices.Clear();
                    storyMagicChoices.AddRange(session.QueryCommands(actor).Options
                        .Where(option => option.Command.Kind == BattleCommandKind.Magic)
                        .Select(option => option.Command.ObjectId).Distinct());
                    if (storyMagicChoices.Count > 0)
                    {
                        storyMagicIndex = storyCycle = 0;
                        StoryBattleMode = StoryBattlePresentation.MagicMenu;
                    }
                    return;
                }
                if (shortcut is Key.I or Key.T)
                {
                    storyItemOptions = session.QueryCommands(actor).Options
                        .Where(option => option.Command.Kind is BattleCommandKind.UseItem or BattleCommandKind.ThrowItem)
                        .GroupBy(option => option.Command.ObjectId).SelectMany(group =>
                        {
                            var kind = shortcut == Key.T ? BattleCommandKind.ThrowItem
                                : group.Any(option => option.Command.Kind == BattleCommandKind.UseItem)
                                    ? BattleCommandKind.UseItem : BattleCommandKind.ThrowItem;
                            return group.Where(option => option.Command.Kind == kind);
                        }).ToArray();
                    storyItemChoices.Clear();
                    storyItemChoices.AddRange(storyItemOptions.Select(option => option.Command.ObjectId).Distinct());
                    if (storyItemChoices.Count > 0)
                    {
                        storyItemIndex = storyCycle = 0;
                        StoryBattleMode = StoryBattlePresentation.ItemMenu;
                    }
                    return;
                }
                if (cancel) { session.CancelSelection(); return; }
                if (confirm) OpenStoryBattleTargets(session, session.QueryCommands(actor).Options
                    .Where(option => option.Command.Kind is BattleCommandKind.Attack or BattleCommandKind.AttackAll).ToArray());
                return;

            case StoryBattlePresentation.MagicMenu:
                if (cancel) { storyCycle = 0; StoryBattleMode = StoryBattlePresentation.AttackMenu; return; }
                storyMagicIndex = CycleStoryBattleChoice(storyMagicIndex, storyMagicChoices.Count);
                if (confirm && storyMagicChoices.Count > 0)
                    OpenStoryBattleTargets(session, session.QueryCommands(session.Current.SelectingPlayerIndex!.Value).Options
                        .Where(option => option.Command.Kind == BattleCommandKind.Magic
                            && option.Command.ObjectId == storyMagicChoices[storyMagicIndex]).ToArray());
                return;

            case StoryBattlePresentation.ItemMenu:
                if (cancel) { storyCycle = 0; StoryBattleMode = StoryBattlePresentation.AttackMenu; return; }
                storyItemIndex = CycleStoryBattleChoice(storyItemIndex, storyItemChoices.Count);
                if (confirm && storyItemChoices.Count > 0)
                    OpenStoryBattleTargets(session, storyItemOptions
                        .Where(option => option.Command.ObjectId == storyItemChoices[storyItemIndex]).ToArray());
                return;

            case StoryBattlePresentation.TargetMenu:
            case StoryBattlePresentation.AllyTargetMenu:
                if (cancel)
                {
                    storyCycle = 0;
                    StoryBattleMode = storyPendingCommand switch
                    {
                        BattleCommandKind.Magic => StoryBattlePresentation.MagicMenu,
                        BattleCommandKind.UseItem or BattleCommandKind.ThrowItem => StoryBattlePresentation.ItemMenu,
                        _ => StoryBattlePresentation.AttackMenu
                    };
                    return;
                }
                bool ally = StoryBattleMode == StoryBattlePresentation.AllyTargetMenu;
                int target = ally ? storyAllySlot : storyTargetSlot;
                int[] slots = storyPendingOptions.Select(option => option.Command.TargetSlot).Distinct().ToArray();
                target = slots[CycleStoryBattleChoice(Array.IndexOf(slots, target), slots.Length)];
                if (ally) storyAllySlot = target;
                else storyTargetSlot = target;
                if (confirm) CommitStoryBattleCommand(session,
                    storyPendingOptions.Single(option => option.Command.TargetSlot == target).Command);
                return;
        }
    }

    private int CycleStoryBattleChoice(int current, int count)
    {
        if (storyCycle == 0 || count == 0) return current;
        int next = (current + (storyCycle > 0 ? 1 : count - 1)) % count;
        storyCycle = 0;
        return next;
    }

    private void OpenStoryBattleTargets(BattleSession session, IReadOnlyList<BattleCommandOption> options)
    {
        if (options.Count == 0) return;
        var first = options[0];
        storyPendingOptions = options;
        storyPendingCommand = first.Command.Kind;
        storyCycle = 0;
        if (first.Target is BattleCommandTarget.AllEnemies or BattleCommandTarget.AllAllies or BattleCommandTarget.None)
            CommitStoryBattleCommand(session, first.Command);
        else if (first.Target == BattleCommandTarget.Ally)
        {
            storyAllySlot = options.Any(option => option.Command.TargetSlot == first.Command.PartyIndex)
                ? first.Command.PartyIndex : first.Command.TargetSlot;
            StoryBattleMode = StoryBattlePresentation.AllyTargetMenu;
        }
        else
        {
            storyTargetSlot = first.Command.TargetSlot;
            StoryBattleMode = StoryBattlePresentation.TargetMenu;
        }
    }

    private void CommitStoryBattleCommand(BattleSession session, BattleCommand command)
    {
        session.Select(command);
        storyPendingCommand = BattleCommandKind.Attack;
        StoryBattleMode = session.Current.Phase == ClassicBattlePhase.Selecting
            ? StoryBattlePresentation.AttackMenu : StoryBattlePresentation.Resolving;
    }

    private string? StoryBattleCommandLabel()
    {
        if (StoryBattleMode == StoryBattlePresentation.MagicMenu && storyMagicChoices.Count > 0)
            return "MAG:" + StoryBattleObjectName(storyMagicChoices[storyMagicIndex]);
        if (StoryBattleMode == StoryBattlePresentation.ItemMenu && storyItemChoices.Count > 0)
        {
            int id = storyItemChoices[storyItemIndex];
            bool isThrow = storyItemOptions.First(option => option.Command.ObjectId == id).Command.Kind == BattleCommandKind.ThrowItem;
            return (isThrow ? "THR:" : "ITM:") + StoryBattleObjectName(id);
        }
        if (StoryBattleMode == StoryBattlePresentation.AllyTargetMenu) return $"ALLY:{storyAllySlot + 1}";
        return StoryBattleMode == StoryBattlePresentation.TargetMenu && storyPendingCommand == BattleCommandKind.CooperativeMagic
            ? "COOP" : null;
    }

    private string StoryBattleObjectName(int id) => story!.SelectedWords.TryGetValue(id, out string? name) ? name : id.ToString();

    private BattleHudCommand StoryBattleHudCommand => StoryBattleMode switch
    {
        StoryBattlePresentation.MagicMenu => BattleHudCommand.Magic,
        StoryBattlePresentation.ItemMenu => BattleHudCommand.Item,
        StoryBattlePresentation.TargetMenu or StoryBattlePresentation.AllyTargetMenu => storyPendingCommand switch
        {
            BattleCommandKind.Magic or BattleCommandKind.CooperativeMagic => BattleHudCommand.Magic,
            BattleCommandKind.UseItem or BattleCommandKind.ThrowItem => BattleHudCommand.Item,
            _ => BattleHudCommand.Attack
        },
        _ => BattleHudCommand.Attack
    };
}
