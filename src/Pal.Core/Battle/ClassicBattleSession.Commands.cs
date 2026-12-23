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
            bool all = obj?.IsApplyToAll ?? (boundMagicTable is not null && boundMagicTable.TryGet(objectId, out var magic)
                && (BattleMagicType)magic.Type != BattleMagicType.Normal);
            AddTargets(BattleCommandKind.CooperativeMagic, 0, ally: obj is { IsUsableToEnemy: false }, all);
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

    private int ReservedItemCount(int itemId)
    {
        if (boundInventory is null) return 0;
        // battle.c resets nAmountInUse on entry. Count only this turn's pending selections,
        // so canceling a command releases its copy without mutating the inventory snapshot.
        bool consumesOnUse = boundObjectTable?.GetItem(itemId)?.IsConsuming != false;
        return itemSelections.Count(selection => selection is { } item && item.ItemObjectId == itemId
            && (item.IsThrow || consumesOnUse));
    }

    private bool HasAvailableItem(int itemId) =>
        boundInventory is null || boundInventory.GetAmount(itemId) > ReservedItemCount(itemId);

    private bool HasCancelableSelection(int selectingPartyIndex)
    {
        for (int i = selectingPartyIndex - 1; i >= 0; i--)
        {
            if (targets[i] is not null || coopTargets[i] is not null || defendingSelection[i]
                || scriptActions[i] is not null || magicSelections[i] is not null || itemSelections[i] is not null)
                return true;
        }
        return false;
    }

    /// <summary>Enumerates side-effect-free direct-intent options for <paramref name="partyIndex"/>
    /// using the exact same rules, target domains, and turn-reservation counts as <see cref="QueryCommands"/>.</summary>
    public BattleDirectIntentCatalog QueryDirectIntent(int partyIndex)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting || partyIndex != Current.SelectingPlayerIndex)
            return BattleDirectIntentCatalog.Empty with { IsAutoBattle = Current.AutoBattle };

        int[] liveEnemies = Enumerable.Range(0, enemyCount).Where(slot => enemyHp[slot] > 0).ToArray();
        int[] allAllies = Enumerable.Range(0, players.Length).ToArray();

        bool attackAll = canAttackAll[partyIndex];
        BattleCommandTarget attackTarget = attackAll ? BattleCommandTarget.AllEnemies : BattleCommandTarget.Enemy;
        IReadOnlyList<int> attackSlots = attackAll ? Array.Empty<int>() : Array.AsReadOnly(liveEnemies);

        bool canCast = CanCastMagic(partyIndex);
        var magics = new List<BattleMagicIntentOption>();
        foreach (int objectId in players[partyIndex].Magics.Distinct())
        {
            if (objectId is < 1 or > 65535) continue;
            var obj = boundObjectTable?.GetMagic(objectId);
            if (obj is { IsUsableInBattle: false }) continue;
            int number = obj?.MagicId ?? objectId;
            var magic = boundMagicTable is not null && boundMagicTable.TryGet(number, out var row) ? row : null;
            int costMp = magic?.CostMp ?? 0;
            bool hasEnoughMp = playerMp[partyIndex] >= costMp;
            bool allyEffect = IsDefensiveMagic(obj, magic);
            bool all = IsMagicApplyToAll(obj, magic, allyEffect);
            bool ally = all && obj is not null ? !obj.IsUsableToEnemy : allyEffect;
            BattleCommandTarget target = ResolveTarget(ally, all);
            IReadOnlyList<int> validSlots = all
                ? Array.Empty<int>()
                : Array.AsReadOnly(ally ? allAllies : liveEnemies);
            bool isUsable = canCast && hasEnoughMp && (all || validSlots.Count > 0);
            magics.Add(new BattleMagicIntentOption(objectId, costMp, hasEnoughMp, isUsable, target, validSlots));
        }

        bool canCoop = CanCooperate(partyIndex);
        BattleCooperativeIntentOption? coopOption = null;
        if (canCoop)
        {
            int coopObjectId = cooperativeMagic[partyIndex];
            var obj = boundObjectTable?.GetMagic(coopObjectId);
            bool all = obj?.IsApplyToAll ?? (boundMagicTable is not null && boundMagicTable.TryGet(coopObjectId, out var magic)
                && magic is not null && (BattleMagicType)magic.Type != BattleMagicType.Normal);
            bool ally = obj is { IsUsableToEnemy: false };
            BattleCommandTarget target = ResolveTarget(ally, all);
            IReadOnlyList<int> validSlots = all
                ? Array.Empty<int>()
                : Array.AsReadOnly(ally ? allAllies : liveEnemies);
            if (all || validSlots.Count > 0)
                coopOption = new BattleCooperativeIntentOption(coopObjectId, target, validSlots);
            else
                canCoop = false;
        }

        var usableItems = new List<BattleItemIntentOption>();
        var throwableItems = new List<BattleItemIntentOption>();
        if (boundInventory is not null)
        {
            var seenItems = new HashSet<int>();
            foreach (var slot in boundInventory.Slots)
            {
                if (slot.ItemId == 0 || !seenItems.Add(slot.ItemId)) continue;
                int total = boundInventory.GetAmount(slot.ItemId);
                int reserved = ReservedItemCount(slot.ItemId);
                int available = total - reserved;
                if (available <= 0) continue;

                var obj = boundObjectTable?.GetItem(slot.ItemId);
                bool consumesOnUse = obj?.IsConsuming != false;
                if (obj?.IsUsable != false)
                {
                    bool all = obj?.IsApplyToAll == true;
                    BattleCommandTarget target = all ? BattleCommandTarget.AllAllies : BattleCommandTarget.Ally;
                    IReadOnlyList<int> validSlots = all ? Array.Empty<int>() : Array.AsReadOnly(allAllies);
                    usableItems.Add(new BattleItemIntentOption(
                        slot.ItemId, BattleCommandKind.UseItem, total, reserved, available, consumesOnUse, target, validSlots));
                }
                if (obj?.IsThrowable == true)
                {
                    bool all = obj.IsApplyToAll;
                    BattleCommandTarget target = all ? BattleCommandTarget.AllEnemies : BattleCommandTarget.Enemy;
                    IReadOnlyList<int> validSlots = all ? Array.Empty<int>() : Array.AsReadOnly(liveEnemies);
                    if (all || validSlots.Count > 0)
                        throwableItems.Add(new BattleItemIntentOption(
                            slot.ItemId, BattleCommandKind.ThrowItem, total, reserved, available, ConsumesOnUse: true, target, validSlots));
                }
            }
        }

        return new BattleDirectIntentCatalog(
            IsSelecting: true,
            PartyIndex: partyIndex,
            CanAttackAll: attackAll,
            AttackTarget: attackTarget,
            ValidAttackTargetSlots: attackSlots,
            CanCastMagic: canCast,
            Magics: Array.AsReadOnly(magics.ToArray()),
            CanCooperate: canCoop,
            CooperativeMagic: coopOption,
            UsableItems: Array.AsReadOnly(usableItems.ToArray()),
            ThrowableItems: Array.AsReadOnly(throwableItems.ToArray()),
            CanDefend: true,
            CanFlee: true,
            CanCancelSelection: HasCancelableSelection(partyIndex),
            IsAutoBattle: Current.AutoBattle);

        static BattleCommandTarget ResolveTarget(bool ally, bool all) =>
            all ? (ally ? BattleCommandTarget.AllAllies : BattleCommandTarget.AllEnemies)
                : (ally ? BattleCommandTarget.Ally : BattleCommandTarget.Enemy);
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
