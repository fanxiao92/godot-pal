namespace Pal.Core.Battle;

public sealed partial class ClassicBattleSession
{
    /// <summary>Enumerates canonical manual commands without running scripts, drawing entropy, or reserving resources.</summary>
    public BattleCommandCatalog QueryCommands(int partyIndex)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting || partyIndex != Current.SelectingPlayerIndex)
            return BattleCommandCatalog.Empty;
        var options = new List<BattleCommandOption>();
        if (canAttackAll[partyIndex])
            options.Add(new(new(BattleCommandKind.AttackAll, partyIndex), BattleCommandTarget.AllEnemies));
        else
            for (int slot = 0; slot < enemyCount; slot++)
                if (enemyHp[slot] > 0)
                    options.Add(new(new(BattleCommandKind.Attack, partyIndex, slot), BattleCommandTarget.Enemy));
        if (CanCastMagic(partyIndex))
            foreach (int objectId in players[partyIndex].Magics.Distinct())
            {
                if (objectId is < 1 or > 65535) continue;
                var obj = boundObjectTable?.GetMagic(objectId);
                if (obj is { IsUsableInBattle: false }) continue;
                int number = obj?.MagicId ?? objectId;
                var magic = boundMagicTable is not null && boundMagicTable.TryGet(number, out var row) ? row : null;
                if (playerMp[partyIndex] < (magic?.CostMp ?? 0)) continue;
                bool allyEffect = IsDefensiveMagic(obj, magic);
                bool all = IsMagicApplyToAll(obj, magic, allyEffect);
                // Single slots must stay in the effect's index domain even when the flags disagree.
                bool ally = all && obj is not null ? !obj.IsUsableToEnemy : allyEffect;
                AddTargets(BattleCommandKind.Magic, objectId, ally, all);
            }
        if (CanCooperate(partyIndex))
        {
            int objectId = cooperativeMagic[partyIndex];
            var obj = boundObjectTable?.GetMagic(objectId);
            int number = obj?.MagicId ?? objectId;
            var magic = boundMagicTable is not null && boundMagicTable.TryGet(number, out var row) ? row : null;
            AddTargets(BattleCommandKind.CooperativeMagic, 0, ally: false,
                obj?.IsApplyToAll == true || magic is not null && (BattleMagicType)magic.Type != BattleMagicType.Normal);
        }
        if (boundInventory is not null)
            foreach (var slot in boundInventory.Slots)
            {
                if (slot.ItemId == 0 || !HasAvailableItem(slot.ItemId)) continue;
                var obj = boundObjectTable?.GetItem(slot.ItemId);
                if (obj?.IsUsable != false)
                    AddTargets(BattleCommandKind.UseItem, slot.ItemId, ally: true, obj?.IsApplyToAll == true);
                if (obj?.IsThrowable == true)
                    AddTargets(BattleCommandKind.ThrowItem, slot.ItemId, ally: false, obj.IsApplyToAll);
            }
        options.Add(new(new(BattleCommandKind.Defend, partyIndex), BattleCommandTarget.None));
        options.Add(new(new(BattleCommandKind.Flee, partyIndex), BattleCommandTarget.None));
        return new(Array.AsReadOnly(options.ToArray()));

        void AddTargets(BattleCommandKind kind, int objectId, bool ally, bool all)
        {
            if (all)
                options.Add(new(new(kind, partyIndex, AllTargets, objectId),
                    ally ? BattleCommandTarget.AllAllies : BattleCommandTarget.AllEnemies));
            else
                for (int slot = 0; slot < (ally ? players.Length : enemyCount); slot++)
                    if (ally || enemyHp[slot] > 0)
                        options.Add(new(new(kind, partyIndex, slot, objectId), ally ? BattleCommandTarget.Ally : BattleCommandTarget.Enemy));
        }
    }

    private bool HasAvailableItem(int itemId)
    {
        if (boundInventory is null) return true;
        // battle.c resets nAmountInUse on entry. Count only this turn's pending selections,
        // so canceling a command releases its copy without mutating the inventory snapshot.
        bool consumesOnUse = boundObjectTable?.GetItem(itemId)?.IsConsuming != false;
        int reserved = itemSelections.Count(selection => selection is { } item && item.ItemObjectId == itemId
            && (item.IsThrow || consumesOnUse));
        return boundInventory.GetAmount(itemId) > reserved;
    }

    /// <summary>The manual player command selection boundary.</summary>
    public void SelectPlayerCommand(BattleCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (!QueryCommands(command.PartyIndex).Options.Any(option => option.Command == command))
            throw new InvalidOperationException("This player command is not available at the current selection boundary.");
        switch (command.Kind)
        {
            case BattleCommandKind.Attack: SelectAttack(command.PartyIndex, command.TargetSlot); break;
            case BattleCommandKind.AttackAll: SelectAttackAll(command.PartyIndex); break;
            case BattleCommandKind.Magic: SelectMagic(command.PartyIndex, command.ObjectId, command.TargetSlot); break;
            case BattleCommandKind.CooperativeMagic: SelectCooperativeMagic(command.PartyIndex, command.TargetSlot); break;
            case BattleCommandKind.UseItem: SelectItem(command.PartyIndex, command.ObjectId, command.TargetSlot); break;
            case BattleCommandKind.ThrowItem: SelectItem(command.PartyIndex, command.ObjectId, command.TargetSlot, isThrow: true); break;
            case BattleCommandKind.Defend: SelectDefend(command.PartyIndex); break;
            case BattleCommandKind.Flee: SelectFlee(command.PartyIndex); break;
            default: throw new ArgumentOutOfRangeException(nameof(command));
        }
    }
}
