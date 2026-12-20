using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

public sealed partial class ClassicBattleSession
{
    private bool useSetupObjectScriptEntries;
    internal void UseSetupObjectScriptEntries() => useSetupObjectScriptEntries = true;
    internal void AcknowledgeSetupRoleHook()
    {
        if (Current.Phase == ClassicBattlePhase.RoleHook) { AcknowledgeRoleHook(); return; }
        if (pendingRoleHook is null || Completion is null)
            throw new InvalidOperationException("No completed setup role hook is waiting for a receipt.");
        pendingRoleHook = null;
        Current = Current with { PendingRoleHook = null };
        Publish();
    }
    internal ClassicBattleEndScript[] CaptureEnemyEndScripts() => Enumerable.Range(0, enemyCount)
        .Where(slot => !enemies[slot].IsEmpty && enemyBattleEndScripts[slot] != 0)
        .Select(slot => new ClassicBattleEndScript(slot, enemies[slot].Id, enemyBattleEndScripts[slot])).ToArray();
    public bool IsBossBattle => isBossBattle;
    public bool IsEnemyMoving
    {
        get => isEnemyMoving;
        set { isEnemyMoving = value; Publish(); }
    }
    public int MovingPlayerIndex
    {
        get => movingPlayerIndex;
        set
        {
            if (value < 0 || value >= players.Length) throw new ArgumentOutOfRangeException(nameof(value));
            movingPlayerIndex = value;
            Publish();
        }
    }

    private static ClassicBattleEnemy EmptyEnemySlot() =>
        new(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true };

    private void ApplyEnemyTemplate(int slot, ClassicBattleEnemy enemy)
    {
        enemies[slot] = enemy;
        enemyMaxHp[slot] = enemy.MaxHealth;
        enemyObjectIds[slot] = enemy.IsEmpty ? 0 : (enemy.ObjectId != 0 ? enemy.ObjectId : enemy.Id);
        enemyMagicIds[slot] = enemy.MagicId;
        enemyMagicRates[slot] = enemy.MagicRate;
        enemyStealItems[slot] = enemy.StealItem;
        enemyStealCounts[slot] = enemy.StealItemCount;
    }

    private void InitEnemySlot(int slot, ClassicBattleEnemy enemy)
    {
        ApplyEnemyTemplate(slot, enemy);
        enemyHp[slot] = enemy.Hp;
        Array.Clear(enemyStatuses[slot]);
        if (enemy.Statuses.Count > 0)
            for (int s = 0; s < Math.Min(BattleEquipmentState.StatusCount, enemy.Statuses.Count); s++)
                enemyStatuses[slot][s] = enemy.Statuses[s];
        for (int p = 0; p < MaxEnemyPoisons; p++)
            enemyPoisons[slot][p] = p < enemy.Poisons.Count && enemy.Poisons[p] != 0
                ? new PoisonSlot(enemy.Poisons[p], 0)
                : new PoisonSlot(0, 0);
        enemyTurnStartScripts[slot] = enemy.TurnStartScript;
        enemyReadyScripts[slot] = enemy.ReadyScript;
        enemyBattleEndScripts[slot] = enemy.BattleEndScript;
    }

    private bool IsValidEnemySlot(int slot) => slot >= 0 && slot < enemyCount && !enemies[slot].IsEmpty && enemyObjectIds[slot] != 0;

    private bool IsEnemyUnresponsive(int slot) =>
        enemyStatuses[slot][StatusSleep] != 0 || enemyStatuses[slot][StatusDisabled] != 0 || enemyStatuses[slot][StatusConfused] != 0;

    private void ApplyEnemyDamage(int slot, int damage, int actorIndex = -1)
    {
        if (!IsValidEnemySlot(slot) || enemyHp[slot] == 0) return;
        enemyHp[slot] = Math.Max(0, enemyHp[slot] - Math.Max(0, damage));
        if (enemyHp[slot] == 0) RetireDefeatedEnemy(slot, actorIndex);
    }

    private void RetireDefeatedEnemy(int slot, int actorIndex)
    {
        // fight.c:748-757: retire the target, not its action identity or victory script.
        enemyHp[slot] = 0;
        enemyObjectIds[slot] = 0;
        experienceGained += enemies[slot].Experience;
        cashGained += enemies[slot].Cash;
        EmitBattleSfx(BattleSfxKind.EnemyDeath, enemies[slot].DeathSound, actorIndex, slot);
    }

    private int ResolveEnemySorceryResistance(int slot, RuntimeObjectUnionTable? objectTable)
    {
        if (objectTable is not null && objectTable.GetEnemy(enemyObjectIds[slot]) is { } info)
            return info.ResistanceToSorcery;
        return enemies[slot].ResistanceToSorcery;
    }

    /// <summary>script.c 0x0030 boostStat: writes kBodyPartExtra stat boost for any battle role.</summary>
    public bool BoostPlayerStatByRole(int roleId, int statField, int percent)
    {
        int partyIndex = PartyIndexOfRole(roleId);
        if (partyIndex < 0) return false;
        if (!BattleEquipmentState.SupportsStatBoost(statField)) return false;
        BoostRoleHookStat(partyIndex, statField, percent);
        return true;
    }

    /// <summary>script.c 0x0031 changeBattleSprite: temporary battle sprite override for a player role.</summary>
    public bool SetBattleSpriteOverrideByRole(int roleId, int spriteNum)
    {
        int partyIndex = PartyIndexOfRole(roleId);
        if (partyIndex < 0) return false;
        battleSpriteOverride[partyIndex] = unchecked((ushort)spriteNum);
        Publish();
        return true;
    }

    /// <summary>script.c 0x003A playerFlee: fails in boss battles, otherwise immediately escapes.</summary>
    public bool TryPlayerScriptFlee()
    {
        if (isBossBattle) return false;
        EmitBattleSfx(BattleSfxKind.PlayerEscape, BattleSfxIds.Escape, actorIndex: movingPlayerIndex);
        WriteScriptOutcome(ClassicBattlePhase.Escaped);
        return true;
    }

    /// <summary>script.c 0x008A enableAutoBattle.</summary>
    public void EnableAutoBattle()
    {
        autoBattle = true;
        autoAttack = false;
        CommitAutomaticCommands();
    }

    /// <summary>Cancels the player's auto-attack, never the story's auto-battle.</summary>
    public void DisableAutoBattle()
    {
        if (!autoAttack) return;
        autoAttack = false;
        Publish();
    }

    /// <summary>Toggles auto-battle mode; when enabled during Selecting, immediately commits auto-attack selections.</summary>
    public void SetAutoBattle(bool enabled)
    {
        if (enabled) SelectAutoBattle();
        else DisableAutoBattle();
    }

    /// <summary>Player auto-attack only fills uncommitted commands; it grants no script privileges.</summary>
    public void SelectAutoBattle()
    {
        if (autoBattle) return;
        autoAttack = true;
        CommitAutomaticCommands();
    }

    private void CommitAutomaticCommands()
    {
        if (Current.Phase == ClassicBattlePhase.Selecting)
        {
            ApplyAutoBattleSelections();
            CommitRoundWhenComplete();
        }
        Publish();
    }

    private void ApplyAutoBattleSelections()
    {
        int defaultEnemy = FirstLivingEnemySlot();
        if (defaultEnemy < 0) return;
        for (int i = 0; i < players.Length; i++)
        {
            if (!NeedsSelection(i)) continue;
            if (autoBattle && PickAutoMagic(i) is { } spell)
                magicSelections[i] = (spell.ObjectId, spell.All ? AllTargets : defaultEnemy, false);
            else
                targets[i] = canAttackAll[i] ? AllTargets : defaultEnemy;
        }
    }

    // PAL_BattleUIPickAutoMagic: story mode checks affordability but does not spend the MP.
    private (int ObjectId, bool All)? PickAutoMagic(int actor)
    {
        if (!CanCastMagic(actor) || boundMagicTable is null) return null;
        (int ObjectId, bool All)? choice = null;
        int best = 0;
        foreach (int objectId in players[actor].Magics)
        {
            if (objectId == 0) continue;
            var obj = boundObjectTable?.GetMagic(objectId);
            if (!boundMagicTable.TryGet(obj?.MagicId ?? objectId, out var magic) || magic is null
                || magic.CostMp == 1 || magic.CostMp > playerMp[actor] || (short)magic.BaseDamage <= 0
                || IsDefensiveMagic(obj, magic)) continue;
            int power = (short)magic.BaseDamage + random.NextInclusive(0, 9999);
            if (power <= best) continue;
            best = power;
            choice = (objectId, IsMagicApplyToAll(obj, magic, isDefensive: false));
        }
        return choice;
    }

    /// <summary>Binds optional runtime inventory, trigger script runner, object-script writeback, and live role
    /// state used by first-class player Magic/Item commands, enemy non-damage magic scripts, and wAttackEquivItem.</summary>
    public void BindCommandContext(
        InventoryLiveState? inventory = null,
        Func<int, int, (int NextEntry, bool Success)>? runTriggerScript = null,
        Action<int, int, int>? writeObjectScriptSlot = null,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? objectScriptOverrides = null,
        RoleLiveState? roleLiveState = null)
    {
        boundInventory = inventory;
        runCombatTriggerScript = runTriggerScript;
        this.writeObjectScriptSlot = writeObjectScriptSlot;
        boundObjectScriptOverrides = objectScriptOverrides;
        boundRoleLiveState = roleLiveState;
    }

    /// <summary>First-class player Magic command (fight.c:4174-4330): validates learned magic, Silence, MP cost,
    /// and target polarity (enemy/ally/all), then executes spell scripts, damage, MP deduction, and SFX on resolve.</summary>
    public void SelectMagic(int partyIndex, int magicObjectId, int targetSlot = -1)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        if (!CanCastMagic(partyIndex))
            throw new InvalidOperationException("This member cannot cast magic (silenced or unable to act).");
        if (magicObjectId is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(magicObjectId));

        var player = players[partyIndex];
        if (player.Magics.Count > 0 && !player.Magics.Contains(magicObjectId))
            throw new InvalidOperationException($"Role {player.RoleId} has not learned magic {magicObjectId}.");

        MagicObjectInfo? magicObj = boundObjectTable?.GetMagic(magicObjectId);
        int magicNumber = magicObj?.MagicId ?? magicObjectId;
        BattleMagicRecord? magicRec = boundMagicTable is not null && boundMagicTable.TryGet(magicNumber, out var rec) ? rec : null;

        int costMp = magicRec?.CostMp ?? 0;
        if (playerMp[partyIndex] < costMp)
            throw new InvalidOperationException($"Role {player.RoleId} has insufficient MP ({playerMp[partyIndex]} < {costMp}) for magic {magicObjectId}.");

        bool isDefensive = IsDefensiveMagic(magicObj, magicRec);
        bool hitAll = IsMagicApplyToAll(magicObj, magicRec, isDefensive);
        int normalizedTarget = hitAll ? AllTargets : targetSlot;

        if (!hitAll)
        {
            if (isDefensive)
            {
                if (normalizedTarget < 0 || normalizedTarget >= players.Length)
                    throw new ArgumentOutOfRangeException(nameof(targetSlot), "Defensive magic requires a valid ally party index.");
            }
            else
            {
                if (normalizedTarget < 0 || normalizedTarget >= enemyCount || enemyHp[normalizedTarget] == 0)
                    throw new ArgumentOutOfRangeException(nameof(targetSlot), "Offensive magic requires a living enemy slot.");
            }
        }

        magicSelections[partyIndex] = (magicObjectId, normalizedTarget, magicObj is null ? isDefensive : !magicObj.IsUsableToEnemy);
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex, targetIndex: normalizedTarget);
        Publish();
    }

    /// <summary>First-class player Item command (fight.c:4332-4407): validates inventory availability, item flags
    /// (usable vs throwable, single vs all), and target, then consumes item and runs item script on resolve.</summary>
    public void SelectItem(int partyIndex, int itemObjectId, int targetSlot = -1, bool isThrow = false)
    {
        if (Current.Phase != ClassicBattlePhase.Selecting) throw new InvalidOperationException("This battle is not selecting an action.");
        if (partyIndex != Current.SelectingPlayerIndex) throw new ArgumentOutOfRangeException(nameof(partyIndex));
        if (itemObjectId is < 1 or > 65535) throw new ArgumentOutOfRangeException(nameof(itemObjectId));
        if (!HasAvailableItem(itemObjectId))
            throw new InvalidOperationException($"Item {itemObjectId} is not available in inventory.");

        ItemObjectInfo? itemObj = boundObjectTable?.GetItem(itemObjectId);
        bool resolvedThrow = isThrow || (itemObj is { IsThrowable: true, IsUsable: false });
        if (itemObj is not null)
        {
            if (resolvedThrow && !itemObj.IsThrowable)
                throw new InvalidOperationException($"Item {itemObjectId} is not throwable.");
            if (!resolvedThrow && !itemObj.IsUsable)
                throw new InvalidOperationException($"Item {itemObjectId} is not usable.");
        }

        bool hitAll = itemObj?.IsApplyToAll == true || targetSlot == AllTargets;
        int normalizedTarget = hitAll ? AllTargets : targetSlot;
        if (!hitAll)
        {
            if (resolvedThrow)
            {
                if (normalizedTarget < 0 || normalizedTarget >= enemyCount || enemyHp[normalizedTarget] == 0)
                    throw new ArgumentOutOfRangeException(nameof(targetSlot), "Throwable item requires a living enemy slot.");
            }
            else
            {
                if (normalizedTarget < 0 || normalizedTarget >= players.Length)
                    throw new ArgumentOutOfRangeException(nameof(targetSlot), "Usable item requires a valid ally party index.");
            }
        }

        itemSelections[partyIndex] = (itemObjectId, normalizedTarget, resolvedThrow);
        CommitRoundWhenComplete();
        EmitBattleSfx(BattleSfxKind.MenuConfirm, 0, actorIndex: partyIndex, targetIndex: normalizedTarget);
        Publish();
    }

    private static bool IsDefensiveMagic(MagicObjectInfo? magicObj, BattleMagicRecord? magicRec)
    {
        if (magicRec is not null)
        {
            return (BattleMagicType)magicRec.Type is BattleMagicType.ApplyToPlayer
                or BattleMagicType.ApplyToParty
                or BattleMagicType.Trance;
        }
        return magicObj is { IsUsableToEnemy: false };
    }

    private static bool IsMagicApplyToAll(MagicObjectInfo? magicObj, BattleMagicRecord? magicRec, bool isDefensive)
    {
        if (magicObj?.IsApplyToAll == true) return true;
        if (magicRec is null) return false;
        var type = (BattleMagicType)magicRec.Type;
        return isDefensive
            ? type is BattleMagicType.ApplyToParty or BattleMagicType.Trance
            : type != BattleMagicType.Normal;
    }

    private (int NextEntry, bool Success) InvokeCombatTriggerScript(int scriptAddress, int caller)
    {
        if (scriptAddress == 0 || runCombatTriggerScript is null)
            return (scriptAddress, true);
        SyncCombatToRoleLiveState();
        var result = runCombatTriggerScript(scriptAddress, caller);
        SyncRoleLiveStateToCombat();
        return result;
    }

    private void SyncCombatToRoleLiveState()
    {
        if (boundRoleLiveState is null) return;
        for (int i = 0; i < players.Length; i++)
        {
            int roleId = players[i].RoleId;
            if (!boundRoleLiveState.Roles.ContainsKey(roleId)) continue;
            boundRoleLiveState.SetField(roleId, 9, playerHp[i]);
            if (players[i].MaxMp > 0)
                boundRoleLiveState.SetField(roleId, 10, playerMp[i]);
        }
    }

    private void SyncRoleLiveStateToCombat()
    {
        if (boundRoleLiveState is null) return;
        for (int i = 0; i < players.Length; i++)
        {
            int roleId = players[i].RoleId;
            if (!boundRoleLiveState.Roles.TryGetValue(roleId, out var live)) continue;
            playerHp[i] = Math.Clamp(live.Hp, 0, players[i].MaxHp);
            if (players[i].MaxMp > 0)
                playerMp[i] = Math.Clamp(live.Mp, 0, players[i].MaxMp);
        }
    }

    internal void ApplySetupScriptCastingState(BattleRoleSnapshot previous, BattleRoleSnapshot next)
    {
        bool magicsChanged = !previous.Magics.SequenceEqual(next.Magics);
        if (!magicsChanged && previous.Mp == next.Mp) return;
        int party = Array.FindIndex(players, player => player.RoleId == next.RoleId);
        if (party < 0) return;
        if (magicsChanged)
            players[party] = players[party] with { Magics = Array.AsReadOnly(next.Magics.ToArray()) };
        // Enemy opening/ready scripts bypass InvokeCombatTriggerScript. Import the resulting
        // word, not the delta, before selection or execution can read the old combat MP.
        if (previous.Mp != next.Mp) SetRoleHookMp(party, next.Mp);
    }

    private void ExecuteEnemyAttackEquivItem(int itemObjectId, int targetPartyIndex)
    {
        int scriptAddr = boundObjectTable?.GetScriptSlot(itemObjectId, 0, boundObjectScriptOverrides) ?? 0;
        if (scriptAddr == 0) return;
        int roleId = players[targetPartyIndex].RoleId;
        var (nextEntry, _) = InvokeCombatTriggerScript(scriptAddr, roleId);
        writeObjectScriptSlot?.Invoke(itemObjectId, 0, nextEntry);
    }

    private bool TryExecutePlayerMagic(int actor, int magicObjectId, int targetSlot)
    {
        var caster = players[actor];
        MagicObjectInfo? magicObj = boundObjectTable?.GetMagic(magicObjectId);
        int magicNumber = magicObj?.MagicId ?? magicObjectId;
        BattleMagicRecord? magicRec = boundMagicTable is not null && boundMagicTable.TryGet(magicNumber, out var rec) ? rec : null;

        int costMp = magicRec?.CostMp ?? 0;
        // fight.c:3286-3349: a faster script can remove the selected object, silence the caster or drain MP.
        if (caster.Magics.Count > 0 && !caster.Magics.Contains(magicObjectId)) return false;
        if (playerStatuses[actor][StatusSilence] > 0 || playerMp[actor] < costMp) return false;
        if (!autoBattle) playerMp[actor] -= costMp;

        NotifyPlayerMagicCast(actor);

        int scriptOnUse = boundObjectTable?.GetScriptSlot(magicObjectId, 1, boundObjectScriptOverrides) ?? 0;
        int scriptOnSuccess = boundObjectTable?.GetScriptSlot(magicObjectId, 0, boundObjectScriptOverrides) ?? 0;
        var records = new List<ClassicBattleAction>();

        // fight.c 4182: the effect follows the spell type, not the command's priority/fallback flag.
        if (IsDefensiveMagic(magicObj, magicRec))
        {
            bool isTrance = magicRec is not null && (BattleMagicType)magicRec.Type == BattleMagicType.Trance;
            int successCaller = targetSlot != AllTargets
                ? players[targetSlot].RoleId
                : (isTrance ? caster.RoleId : 0);

            var (nextUse, useOk) = InvokeCombatTriggerScript(scriptOnUse, caster.RoleId);
            if (scriptOnUse != 0) writeObjectScriptSlot?.Invoke(magicObjectId, 1, nextUse);

            if (useOk)
            {
                if (magicRec is { SoundId: not 0 })
                    EmitBattleSfx(BattleSfxKind.MagicEffect, magicRec.SoundId, actorIndex: actor, targetIndex: targetSlot);
                var (nextSuccess, _) = InvokeCombatTriggerScript(scriptOnSuccess, successCaller);
                if (scriptOnSuccess != 0) writeObjectScriptSlot?.Invoke(magicObjectId, 0, nextSuccess);
            }

            int shownTarget = targetSlot == AllTargets ? actor : targetSlot;
            records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, players[shownTarget].RoleId, 0, false, false)
            {
                ActorIndex = actor,
                TargetIndex = shownTarget,
                AttackAll = targetSlot == AllTargets,
                MagicObjectId = magicObjectId,
                TargetsAlly = true
            });
        }
        else
        {
            int resolvedTarget = targetSlot == AllTargets ? AllTargets : ResolveLivingEnemySlot(targetSlot);
            var (nextUse, useOk) = InvokeCombatTriggerScript(scriptOnUse, caster.RoleId);
            if (scriptOnUse != 0) writeObjectScriptSlot?.Invoke(magicObjectId, 1, nextUse);

            if (useOk)
            {
                if (magicRec is { SoundId: not 0 })
                    EmitBattleSfx(BattleSfxKind.MagicEffect, magicRec.SoundId, actorIndex: actor, targetIndex: resolvedTarget);

                int successCaller = resolvedTarget == AllTargets ? 0xFFFF : resolvedTarget;
                var (nextSuccess, _) = InvokeCombatTriggerScript(scriptOnSuccess, successCaller);
                if (scriptOnSuccess != 0) writeObjectScriptSlot?.Invoke(magicObjectId, 0, nextSuccess);

                if (magicRec is not null && (short)magicRec.BaseDamage > 0)
                {
                    int str = EffectivePanel(caster.MagicPower, boostMagicPower[actor]);
                    if (resolvedTarget == AllTargets)
                    {
                        for (int i = 0; i < enemyCount; i++)
                        {
                            if (!IsValidEnemySlot(i) || enemyHp[i] == 0) continue;
                            int dmg = Math.Max(1, CalcMagicDamageAgainstEnemy(i, str, magicRec, boundBattlefieldMagicEffects));
                            ApplyEnemyDamage(i, dmg);
                            records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemies[i].Id, dmg, false, false)
                            {
                                ActorIndex = actor,
                                TargetIndex = i,
                                AttackAll = true,
                                MagicObjectId = magicObjectId
                            });
                        }
                    }
                    else if (resolvedTarget >= 0 && IsValidEnemySlot(resolvedTarget) && enemyHp[resolvedTarget] > 0)
                    {
                        int dmg = Math.Max(1, CalcMagicDamageAgainstEnemy(resolvedTarget, str, magicRec, boundBattlefieldMagicEffects));
                        ApplyEnemyDamage(resolvedTarget, dmg);
                        records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemies[resolvedTarget].Id, dmg, false, false)
                        {
                            ActorIndex = actor,
                            TargetIndex = resolvedTarget,
                            MagicObjectId = magicObjectId
                        });
                    }
                }
            }

            if (records.Count == 0)
            {
                int fallbackSlot = resolvedTarget >= 0 && resolvedTarget < enemyCount ? resolvedTarget : Math.Max(0, FirstLivingEnemySlot());
                int enemyId = fallbackSlot < enemyCount ? enemies[fallbackSlot].Id : 0;
                records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemyId, 0, false, false)
                {
                    ActorIndex = actor,
                    TargetIndex = fallbackSlot,
                    AttackAll = resolvedTarget == AllTargets,
                    MagicObjectId = magicObjectId
                });
            }
        }

        // fight.c:4328-4329: hidden magic/magicPower experience counters.
        counts[actor] = counts[actor] with
        {
            Magic = unchecked((ushort)(counts[actor].Magic + random.NextInclusive(2, 3))),
            MagicPower = unchecked((ushort)(counts[actor].MagicPower + 1))
        };
        ActivatePendingHiding();

        if (records.Count > 0)
        {
            Current = Current with
            {
                LastAction = records[^1],
                LastActionTargets = Array.AsReadOnly(records.ToArray())
            };
        }
        return true;
    }

    private void ExecutePlayerItem(int actor, int itemObjectId, int targetSlot, bool isThrow)
    {
        ItemObjectInfo? itemObj = boundObjectTable?.GetItem(itemObjectId);
        if (isThrow)
        {
            int resolvedTarget = targetSlot == AllTargets ? AllTargets : ResolveLivingEnemySlot(targetSlot);
            EmitBattleSfx(BattleSfxKind.PlayerMagicCast, players[actor].MagicSound, actorIndex: actor, targetIndex: resolvedTarget);

            int scriptAddr = boundObjectTable?.GetScriptSlot(itemObjectId, 2, boundObjectScriptOverrides) ?? 0;
            int caller = resolvedTarget == AllTargets ? 0xFFFF : resolvedTarget;
            var (nextEntry, _) = InvokeCombatTriggerScript(scriptAddr, caller);
            if (scriptAddr != 0) writeObjectScriptSlot?.Invoke(itemObjectId, 2, nextEntry);

            boundInventory?.RemoveItem(itemObjectId, 1);
            ActivatePendingHiding();

            int shownSlot = resolvedTarget >= 0 && resolvedTarget < enemyCount ? resolvedTarget : Math.Max(0, FirstLivingEnemySlot());
            int enemyId = shownSlot < enemyCount ? enemies[shownSlot].Id : 0;
            var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemyId, 0, false, false)
            {
                ActorIndex = actor,
                TargetIndex = shownSlot,
                AttackAll = resolvedTarget == AllTargets,
                ItemObjectId = itemObjectId
            };
            Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
        }
        else
        {
            int scriptAddr = boundObjectTable?.GetScriptSlot(itemObjectId, 0, boundObjectScriptOverrides) ?? 0;
            int caller = targetSlot == AllTargets ? 0xFFFF : players[targetSlot].RoleId;
            var (nextEntry, _) = InvokeCombatTriggerScript(scriptAddr, caller);
            if (scriptAddr != 0) writeObjectScriptSlot?.Invoke(itemObjectId, 0, nextEntry);

            if (itemObj is null || itemObj.IsConsuming)
                boundInventory?.RemoveItem(itemObjectId, 1);
            ActivatePendingHiding();

            int shownTarget = targetSlot == AllTargets ? actor : targetSlot;
            var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, players[shownTarget].RoleId, 0, false, false)
            {
                ActorIndex = actor,
                TargetIndex = shownTarget,
                AttackAll = targetSlot == AllTargets,
                ItemObjectId = itemObjectId,
                TargetsAlly = true
            };
            Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
        }
    }

    private ClassicBattlePhase? pendingScriptOutcome;
    private bool deferScriptOutcome;

    // Actions and turn scans own their nested scripts. A standalone invocation owns
    // its result until it actually returns, including across dialogue/choice pauses.
    internal readonly struct ScriptResultScope : IDisposable
    {
        internal ClassicBattleSession? Owner { get; }

        internal ScriptResultScope(ClassicBattleSession battle)
        {
            if (battle.deferScriptOutcome) return;
            Owner = battle;
            battle.deferScriptOutcome = true;
        }

        internal void Complete()
        {
            if (Owner?.pendingScriptOutcome is null) return;
            Owner.SettleScriptOutcome();
            Owner.Publish();
        }

        public void Dispose()
        {
            if (Owner is null) return;
            Owner.pendingScriptOutcome = null;
            Owner.deferScriptOutcome = false;
        }
    }

    /// <summary>script.c:2563 stores the word; battle.c:774 checks the last write, not each instruction.</summary>
    public void SetScriptBattleResult(int resultWord)
    {
        scriptBattleResult = unchecked((ushort)resultWord);
        WriteScriptOutcome(scriptBattleResult switch
        {
            0 or 3 => ClassicBattlePhase.Won,
            1 => ClassicBattlePhase.Lost,
            0xFFFF => ClassicBattlePhase.Escaped,
            1000 => null,
            1001 when openingPending => null,
            _ => pendingScriptOutcome
        });
    }

    private void WriteScriptOutcome(ClassicBattlePhase? outcome)
    {
        pendingScriptOutcome = outcome;
        if (!deferScriptOutcome) SettleScriptOutcome();
        Publish();
    }

    private void SettleScriptOutcome()
    {
        if (pendingScriptOutcome is not { } outcome) return;
        pendingScriptOutcome = null;
        Finish(outcome);
    }

    /// <summary>script.c 0x0021 inflictDamageToEnemy.</summary>
    public void InflictDamageToEnemy(int scope, int callerSlot, int damage)
    {
        // script.c:1035-1048 subtracts an unsigned operand before the signed KO check.
        for (int slot = 0; slot < enemyCount; slot++)
        {
            if ((scope == 0 && slot != callerSlot) || !IsValidEnemySlot(slot)) continue;
            enemyHp[slot] = unchecked((ushort)(enemyHp[slot] - damage));
            if (unchecked((short)enemyHp[slot]) <= 0) RetireDefeatedEnemy(slot, -1);
        }
        Publish();
    }

    /// <summary>script.c 0x0039 drainHpFromEnemy: damages enemy slot and heals moving player up to MaxHp.</summary>
    public void DrainHpFromEnemy(int callerSlot, int amount, RoleLiveState? roleLiveState = null)
    {
        int drain = unchecked((ushort)amount);
        if (IsValidEnemySlot(callerSlot))
            ApplyEnemyDamage(callerSlot, drain);
        if (movingPlayerIndex >= 0 && movingPlayerIndex < players.Length)
        {
            int nextHp = Math.Min(players[movingPlayerIndex].MaxHp, playerHp[movingPlayerIndex] + drain);
            playerHp[movingPlayerIndex] = nextHp;
            int roleId = players[movingPlayerIndex].RoleId;
            if (roleLiveState is not null && roleLiveState.Roles.ContainsKey(roleId))
                roleLiveState.SetField(roleId, 9, nextHp);
        }
        Publish();
    }

    /// <summary>script.c 0x005B halveEnemyHp: w = min(wHealth / 2 + 1, maxDamage); wHealth -= w.</summary>
    public void HalveEnemyHp(int callerSlot, int maxDamage)
    {
        if (!IsValidEnemySlot(callerSlot)) return;
        int w = enemyHp[callerSlot] / 2 + 1;
        int cap = unchecked((ushort)maxDamage);
        if (w > cap) w = cap;
        ApplyEnemyDamage(callerSlot, w);
        Publish();
    }

    /// <summary>script.c 0x0060 killEnemy: wHealth = 0.</summary>
    public void KillEnemy(int callerSlot)
    {
        if (!IsValidEnemySlot(callerSlot)) return;
        ApplyEnemyDamage(callerSlot, enemyHp[callerSlot]);
        Publish();
    }

    /// <summary>script.c 0x0064 enemyHpAboveJump: true when current HP * 100 > template MaxHP * percent.</summary>
    public bool IsEnemyHpAbovePercent(int callerSlot, int percent, RuntimeObjectUnionTable? objectTable = null,
        BattleEnemyTemplateTable? enemyTemplates = null)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        int maxHp = enemyMaxHp[callerSlot];
        if (objectTable is not null && enemyTemplates is not null
            && objectTable.GetEnemy(enemyObjectIds[callerSlot]) is { } info
            && enemyTemplates.TryGet(info.EnemyId, out var template) && template is not null)
        {
            maxHp = template.MaxHealth;
        }
        return enemyHp[callerSlot] * 100 > maxHp * percent;
    }

    /// <summary>script.c 0x0033 collectEnemyForItems: accumulates wCollectValue or returns false to jump.</summary>
    public bool TryCollectEnemy(int callerSlot, DynamicEventWorld? world = null)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        int value = enemies[callerSlot].CollectValue;
        if (value == 0) return false;
        CollectValueDelta += value;
        if (world is not null) world.CollectValue += value;
        Publish();
        return true;
    }

    /// <summary>script.c 0x006A / fight.c PAL_BattleStealFromEnemy.</summary>
    public BattleStealResult StealFromEnemy(int callerSlot, int stealRate, CashLiveState? cash = null,
        InventoryLiveState? inventory = null)
    {
        if (!IsValidEnemySlot(callerSlot))
        {
            lastStealResult = new BattleStealResult(callerSlot, false, 0, 0);
            Publish();
            return lastStealResult;
        }
        bool succeeded = false;
        int stolenCash = 0;
        int stolenItemId = 0;
        if (enemyStealCounts[callerSlot] > 0 && (random.NextInclusive(0, 10) <= stealRate || stealRate == 0))
        {
            succeeded = true;
            if (enemyStealItems[callerSlot] == 0)
            {
                int c = enemyStealCounts[callerSlot] / random.NextInclusive(2, 3);
                enemyStealCounts[callerSlot] -= c;
                stolenCash = c;
                if (c > 0) cash?.Credit((uint)c);
            }
            else
            {
                enemyStealCounts[callerSlot]--;
                stolenItemId = enemyStealItems[callerSlot];
                inventory?.AddItem(stolenItemId, 1);
            }
        }
        lastStealResult = new BattleStealResult(callerSlot, succeeded, stolenCash, stolenItemId);
        Publish();
        return lastStealResult;
    }

    /// <summary>script.c 0x0028 applyPoisonToEnemy.</summary>
    public void ApplyPoisonToEnemy(int scope, int callerSlot, int poisonId, RuntimeObjectUnionTable? objectTable = null,
        DynamicEventWorld? world = null, Func<int, int, int>? runEnemyPoisonScript = null,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? scriptOverrides = null)
    {
        var currentScripts = scriptOverrides ?? world?.ObjectScripts;
        if (scope != 0)
        {
            for (int i = 0; i < enemyCount; i++)
                if (IsValidEnemySlot(i))
                    TryPoisonOneEnemy(i, callerSlot, poisonId, objectTable, currentScripts, runEnemyPoisonScript);
        }
        else if (IsValidEnemySlot(callerSlot))
        {
            TryPoisonOneEnemy(callerSlot, callerSlot, poisonId, objectTable, currentScripts, runEnemyPoisonScript);
        }
        Publish();
    }

    private void TryPoisonOneEnemy(int slot, int scriptCaller, int poisonId, RuntimeObjectUnionTable? objectTable,
        IReadOnlyDictionary<(int ObjectId, int SlotIndex), int>? currentScripts, Func<int, int, int>? runEnemyPoisonScript)
    {
        int res = ResolveEnemySorceryResistance(slot, objectTable);
        if (random.NextInclusive(0, 9) < res) return;
        for (int j = 0; j < MaxEnemyPoisons; j++)
            if (enemyPoisons[slot][j].PoisonId == poisonId) return;
        for (int j = 0; j < MaxEnemyPoisons; j++)
        {
            if (enemyPoisons[slot][j].PoisonId == 0)
            {
                int enemyScript = objectTable?.GetScriptSlot(poisonId, 2, currentScripts) ?? 0;
                int returnedEntry = enemyScript != 0 && runEnemyPoisonScript is not null
                    ? runEnemyPoisonScript(enemyScript, scriptCaller)
                    : enemyScript;
                enemyPoisons[slot][j] = new PoisonSlot(poisonId, returnedEntry);
                EmitBattleSfx(BattleSfxKind.PoisonTick, 0, targetIndex: slot);
                return;
            }
        }
    }

    /// <summary>script.c 0x002A curePoisonByObjectIdForEnemy.</summary>
    public void CurePoisonByObjectIdForEnemy(int scope, int callerSlot, int poisonId)
    {
        if (scope != 0)
        {
            for (int i = 0; i < enemyCount; i++)
                if (IsValidEnemySlot(i))
                    CureOneEnemyPoison(i, poisonId);
        }
        else if (IsValidEnemySlot(callerSlot))
        {
            CureOneEnemyPoison(callerSlot, poisonId);
        }
        Publish();
    }

    private void CureOneEnemyPoison(int slot, int poisonId)
    {
        for (int j = 0; j < MaxEnemyPoisons; j++)
        {
            if (enemyPoisons[slot][j].PoisonId == poisonId)
            {
                enemyPoisons[slot][j] = new PoisonSlot(0, 0);
                return;
            }
        }
    }

    /// <summary>script.c 0x002E setStatusEnemy (PAL_CLASSIC: RandomLong(0, 9) > wResistanceToSorcery).</summary>
    public bool TrySetEnemyStatus(int callerSlot, int status, int rounds, RuntimeObjectUnionTable? objectTable = null)
    {
        if (!IsValidEnemySlot(callerSlot) || status is < 0 or >= BattleEquipmentState.StatusCount) return false;
        int res = ResolveEnemySorceryResistance(callerSlot, objectTable);
        if (random.NextInclusive(0, 9) > res)
        {
            enemyStatuses[callerSlot][status] = unchecked((ushort)rounds);
            Publish();
            return true;
        }
        return false;
    }

    /// <summary>script.c 0x005E enemyLacksPoisonJump helper.</summary>
    public bool EnemyHasPoison(int callerSlot, int poisonId)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        for (int j = 0; j < MaxEnemyPoisons; j++)
            if (enemyPoisons[callerSlot][j].PoisonId == poisonId) return true;
        return false;
    }

    /// <summary>script.c 0x0066 throwWeapon: w = damageUnits * 5 + movingPlayer.Attack * RandomLong(0, 3).</summary>
    public BattleSimulatedMagicEvent ThrowWeapon(int callerSlot, int magicObjectId, int damageUnits,
        RuntimeObjectUnionTable? objectTable = null, BattleMagicTable? magicTable = null,
        IReadOnlyList<int>? battlefieldMagicEffects = null)
    {
        int baseAttack = movingPlayerIndex >= 0 && movingPlayerIndex < basePlayers.Length
            ? basePlayers[movingPlayerIndex].Attack : 0;
        int w = unchecked((ushort)(damageUnits * 5 + baseAttack * random.NextInclusive(0, 3)));
        EmitBattleSfx(BattleSfxKind.GatherPower, BattleSfxIds.GatherPower, actorIndex: movingPlayerIndex, targetIndex: callerSlot);
        return SimulateMagic(callerSlot, magicObjectId, w, objectTable, magicTable, battlefieldMagicEffects);
    }

    /// <summary>Number of PAL_BattleUpdateFighters() boundaries completed (e.g. via 0x0092 ack).</summary>
    public int FightersUpdateCount { get; private set; }

    /// <summary>Records completion of a PAL_BattleUpdateFighters() step boundary.</summary>
    public void MarkFightersUpdated() => FightersUpdateCount++;

    /// <summary>
    /// Validates 0x0092 playerOperand (0 = skip pre-magic, 1..PartyCount = 1-based party slot),
    /// triggers WIN95 frame-0 rgwMagicSound when applicable, and returns the structured segment spec.
    /// </summary>
    public BattleMagicCastSegmentSpec BeginMagicCastAnimation(int playerOperand)
    {
        int? partyIndex = null;
        int? roleId = null;
        int preMagicSound = 0;
        bool includePreMagic = playerOperand != 0;

        if (includePreMagic)
        {
            int idx = playerOperand - 1;
            if (idx < 0 || idx >= players.Length)
                throw new InvalidDataException($"0x0092 showMagicCastAnimation: 1-based party slot {playerOperand} is outside active party size {players.Length}.");
            partyIndex = idx;
            roleId = players[idx].RoleId;
            preMagicSound = players[idx].MagicSound;
            NotifyPlayerMagicCast(idx);
        }

        return new BattleMagicCastSegmentSpec(
            PartyIndex: partyIndex,
            RoleId: roleId,
            IncludePreMagicAnim: includePreMagic,
            PreMagicFrames: includePreMagic ? BattleMagicCastSegmentSpec.CanonicalPreMagicFrames : 0,
            PreMagicSoundId: preMagicSound,
            PostPreMagicPlayerFrame: includePreMagic ? BattleMagicCastSegmentSpec.CanonicalPostPreMagicFrame : -1,
            PartyColorShiftSteps: BattleMagicCastSegmentSpec.CanonicalColorShiftSteps,
            RequiresBackupScreen: true,
            RequiresUpdateFighters: true,
            FadeOuterPasses: BattleSpellFrameClock.BattleFadeOuterPasses,
            FadeInterleavePhases: BattleSpellFrameClock.BattleFadeInterleavePhases,
            FadeStepMs: BattleSpellFrameClock.BattleFadeStepMs);
    }

    /// <summary>Projects full MAGIC visual metadata (including wType==9 summon chained reverse lookup).</summary>
    public BattleMagicVisualSpec? ProjectMagicVisual(
        int magicObjectId,
        RuntimeObjectUnionTable objectTable,
        BattleMagicTable magicTable) =>
        BattleMagicVisualProjector.Project(magicObjectId, objectTable, magicTable);

    /// <summary>Projects full MAGIC visual metadata using tables previously passed to <see cref="BindMagicContext"/>.</summary>
    public BattleMagicVisualSpec? ProjectBoundMagicVisual(int magicObjectId) =>
        boundObjectTable is not null && boundMagicTable is not null
            ? ProjectMagicVisual(magicObjectId, boundObjectTable, boundMagicTable)
            : null;

    /// <summary>fight.c:3856-4050 kBattleActionCoopMagic: settles cooperative magic HP cost (floor 1),
    /// combined party strength ((Attack + MagicPower) / 4), and single/all enemy magic damage.</summary>
    public BattleCooperativeMagicResult ExecuteCooperativeMagic(
        int casterPartyIndex,
        int targetSlot = -1,
        RuntimeObjectUnionTable? objectTable = null,
        BattleMagicTable? magicTable = null,
        IReadOnlyList<int>? battlefieldMagicEffects = null)
    {
        if (casterPartyIndex < 0 || casterPartyIndex >= players.Length)
            throw new ArgumentOutOfRangeException(nameof(casterPartyIndex));

        if (!CanCooperate(casterPartyIndex))
            throw new InvalidOperationException("Cooperative magic requires a healthy caster and partner.");
        return CastCooperativeMagic(casterPartyIndex, targetSlot, CooperativeContributors(), objectTable, magicTable, battlefieldMagicEffects);
    }

    // Freeze contributors before paying HP: the cost itself can make a member dying.
    private int[] CooperativeContributors() => Enumerable.Range(0, players.Length).Where(CanContribute).ToArray();

    private void ResolveCooperativeMagic(int actor, int targetSlot)
    {
        var contributors = CooperativeContributors();
        if (contributors.Length < 2)
        {
            // fight.c:3500-3506: a lost single enemy target cycles from the old slot, not slot zero.
            if (!canAttackAll[actor] && targetSlot >= 0 && targetSlot < enemyCount && enemyHp[targetSlot] == 0
                && boundObjectTable?.GetMagic(cooperativeMagic[actor]) is not { IsUsableToEnemy: false })
            {
                for (int offset = 1; offset < enemyCount; offset++)
                {
                    int slot = (targetSlot + offset) % enemyCount;
                    if (!IsValidEnemySlot(slot) || enemyHp[slot] == 0) continue;
                    targetSlot = slot;
                    break;
                }
            }
            PerformFallback(actor, targetSlot, offensive: true);
            return;
        }
        CastCooperativeMagic(actor, targetSlot, contributors, boundObjectTable, boundMagicTable, boundBattlefieldMagicEffects);
        actionIndex++;
    }

    private BattleCooperativeMagicResult CastCooperativeMagic(int casterPartyIndex, int targetSlot, int[] contributors,
        RuntimeObjectUnionTable? objectTable, BattleMagicTable? magicTable, IReadOnlyList<int>? battlefieldMagicEffects)
    {
        int magicObjectId = cooperativeMagic[casterPartyIndex];

        var effectiveObjectTable = objectTable ?? boundObjectTable;
        var effectiveMagicTable = magicTable ?? boundMagicTable;
        var effectiveBattlefield = battlefieldMagicEffects ?? boundBattlefieldMagicEffects;

        MagicObjectInfo? magicObj = effectiveObjectTable?.GetMagic(magicObjectId);
        int magicNumber = magicObj?.MagicId ?? magicObjectId;
        BattleMagicRecord? magicRec = effectiveMagicTable is not null && effectiveMagicTable.TryGet(magicNumber, out var rec) ? rec : null;

        thisTurnCoop = true;
        NotifyCooperativeMagic(casterPartyIndex, magicRec?.SoundId ?? 0);

        int hpCost = magicRec?.CostMp ?? 0;
        int combinedStr = 0;
        foreach (int idx in contributors)
        {
            int nextHp = playerHp[idx] - hpCost;
            playerHp[idx] = nextHp <= 0 ? 1 : nextHp;
            combinedStr += EffectivePanel(players[idx].Attack, boostAttack[idx]);
            combinedStr += EffectivePanel(players[idx].MagicPower, boostMagicPower[idx]);
        }
        int str = combinedStr / 4;

        // fight.c:3399-3409,3552-3573: the object flags select first, then the spell type
        // can narrow a group to slot zero or expand a single selection to the whole enemy team.
        int resolvedTarget = magicObj?.IsApplyToAll == true || targetSlot == AllTargets
            ? AllTargets : ResolveLivingEnemySlot(targetSlot);
        if (magicObj is not null && magicRec is not null)
        {
            resolvedTarget = (BattleMagicType)magicRec.Type switch
            {
                BattleMagicType.Normal or BattleMagicType.ApplyToPlayer or BattleMagicType.Trance
                    when resolvedTarget == AllTargets => 0,
                BattleMagicType.AttackAll or BattleMagicType.AttackWhole or BattleMagicType.AttackField
                    or BattleMagicType.ApplyToParty or BattleMagicType.Summon => AllTargets,
                _ => resolvedTarget
            };
        }
        else if (magicRec is not null && (BattleMagicType)magicRec.Type != BattleMagicType.Normal)
            resolvedTarget = AllTargets;
        bool hitAll = resolvedTarget == AllTargets;

        var damageBySlot = new Dictionary<int, int>();
        var actionRecords = new List<ClassicBattleAction>();
        if (hitAll)
        {
            for (int i = 0; i < enemyCount; i++)
            {
                if (!IsValidEnemySlot(i) || enemyHp[i] == 0) continue;
                int dmg = Math.Max(1, CalcMagicDamageAgainstEnemy(i, str, magicRec, effectiveBattlefield));
                ApplyEnemyDamage(i, dmg);
                damageBySlot[i] = dmg;
                actionRecords.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemies[i].Id, dmg, false, false)
                { ActorIndex = casterPartyIndex, TargetIndex = i, AttackAll = true, MagicObjectId = magicObjectId });
            }
        }
        else if (resolvedTarget >= 0 && IsValidEnemySlot(resolvedTarget) && enemyHp[resolvedTarget] > 0)
        {
            int dmg = Math.Max(1, CalcMagicDamageAgainstEnemy(resolvedTarget, str, magicRec, effectiveBattlefield));
            ApplyEnemyDamage(resolvedTarget, dmg);
            damageBySlot[resolvedTarget] = dmg;
            actionRecords.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, enemies[resolvedTarget].Id, dmg, false, false)
            { ActorIndex = casterPartyIndex, TargetIndex = resolvedTarget, MagicObjectId = magicObjectId });
        }

        lastCooperativeMagic = new BattleCooperativeMagicResult(
            casterPartyIndex, magicObjectId, resolvedTarget, Array.AsReadOnly(contributors), damageBySlot);
        if (actionRecords.Count > 0)
        {
            Current = Current with
            {
                LastAction = actionRecords[^1],
                LastActionTargets = Array.AsReadOnly(actionRecords.ToArray())
            };
        }
        Publish();
        return lastCooperativeMagic;
    }

    /// <summary>fight.c:4656-4855 PAL_BattleEnemyPerformAction enemy magic branch.
    /// Returns true if the enemy performed a magic action (or 0xFFFF no-op sentinel), false to fall through to physical attack.</summary>
    private bool TryPerformEnemyMagic(int enemySlot, int singleTarget)
    {
        int magicObjectId = enemyMagicIds[enemySlot];
        int magicRate = enemyMagicRates[enemySlot];
        if (magicObjectId == 0 || magicRate <= 0 || enemyStatuses[enemySlot][StatusSilence] != 0)
            return false;

        if (random.NextInclusive(0, 9) >= magicRate)
            return false;

        // fight.c:4663: wMagic == 0xFFFF -> do nothing (skips physical attack).
        if (magicObjectId == 0xFFFF)
            return true;

        if (boundMagicTable is null && boundObjectTable?.GetMagic(magicObjectId) is null)
            return false;

        MagicObjectInfo? magicObj = boundObjectTable?.GetMagic(magicObjectId);
        int magicNumber = magicObj?.MagicId ?? magicObjectId;
        BattleMagicRecord? magicRec = boundMagicTable is not null && boundMagicTable.TryGet(magicNumber, out var rec) ? rec : null;
        int scriptOnUse = boundObjectTable?.GetScriptSlot(magicObjectId, 1, boundObjectScriptOverrides) ?? 0;
        int scriptOnSuccess = boundObjectTable?.GetScriptSlot(magicObjectId, 0, boundObjectScriptOverrides) ?? 0;
        if (magicRec is null && scriptOnUse == 0 && scriptOnSuccess == 0)
            return false;

        var enemy = enemies[enemySlot];
        int str = Math.Max(0, enemy.MagicStrength + (enemy.Level + 6) * 6);
        NotifyEnemyMagicCast(enemySlot, magicRec?.SoundId ?? 0);

        bool hitAll = (magicRec is not null && (BattleMagicType)magicRec.Type != BattleMagicType.Normal) || magicObj?.IsApplyToAll == true;

        var autoDefend = new bool[players.Length];
        if (hitAll)
        {
            for (int i = 0; i < players.Length; i++)
            {
                if (playerHp[i] > 0 && !Unresponsive(i) && random.NextInclusive(0, 2) == 0)
                    autoDefend[i] = true;
            }
        }
        else if (!Unresponsive(singleTarget) && random.NextInclusive(0, 2) == 0)
        {
            autoDefend[singleTarget] = true;
        }

        // fight.c:4761-4770: run magic wScriptOnUse and (if ScriptSuccess) wScriptOnSuccess with target player's roleId.
        int scriptCallerRoleId = players[singleTarget].RoleId;
        var (nextUse, useOk) = InvokeCombatTriggerScript(scriptOnUse, scriptCallerRoleId);
        if (scriptOnUse != 0) writeObjectScriptSlot?.Invoke(magicObjectId, 1, nextUse);
        if (useOk && scriptOnSuccess != 0)
        {
            var (nextSuccess, _) = InvokeCombatTriggerScript(scriptOnSuccess, scriptCallerRoleId);
            writeObjectScriptSlot?.Invoke(magicObjectId, 0, nextSuccess);
        }

        var records = new List<ClassicBattleAction>();
        if (magicRec is not null && (short)magicRec.BaseDamage > 0)
        {
            int start = hitAll ? 0 : singleTarget;
            int end = hitAll ? players.Length : singleTarget + 1;
            for (int i = start; i < end; i++)
            {
                if (playerHp[i] == 0) continue;
                var player = players[i];
                int def = EffectivePanel(player.Defense, boostDefense[i]);
                // fight.c:4792-4799, 4827-4834: player resistances are 100 + resistance, multiplier = 20.
                var elemRes = new int[5];
                for (int x = 0; x < 5; x++)
                    elemRes[x] = 100 + (x < player.ElementalResistance.Count ? player.ElementalResistance[x] : 0);
                int poisonRes = 100 + EffectivePoisonResistance(i);
                int sDamage = CalcMagicDamage(str, def, elemRes, poisonRes, 20, magicRec, boundBattlefieldMagicEffects);
                int divisor = ((defending[i] ? 2 : 1) * (playerStatuses[i][StatusProtect] > 0 ? 2 : 1)) + (autoDefend[i] ? 1 : 0);
                if (divisor > 0) sDamage /= divisor;
                int damage = Math.Clamp(sDamage, 0, playerHp[i]);
                int prevHp = playerHp[i];
                playerHp[i] -= damage;
                if (prevHp > 0 && playerHp[i] == 0)
                    EmitBattleSfx(BattleSfxKind.PlayerDeath, player.DeathSound, actorIndex: enemySlot, targetIndex: i);
                records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Enemy, player.RoleId, damage, false, autoDefend[i])
                { ActorIndex = enemySlot, TargetIndex = i, AttackAll = hitAll, MagicObjectId = magicObjectId });
            }
        }
        else if (scriptOnUse != 0 || scriptOnSuccess != 0)
        {
            // Non-damage enemy magic (buff/debuff/heal/summon/status script): record the cast action.
            records.Add(new ClassicBattleAction(Current.Round, ClassicBattleSide.Enemy, scriptCallerRoleId, 0, false, false)
            { ActorIndex = enemySlot, TargetIndex = singleTarget, AttackAll = hitAll, MagicObjectId = magicObjectId });
        }

        if (records.Count > 0)
        {
            Current = Current with
            {
                LastAction = records[^1],
                LastActionTargets = Array.AsReadOnly(records.ToArray())
            };
        }
        return true;
    }

    private int CalcMagicDamageAgainstEnemy(int slot, int magicStrength, BattleMagicRecord? magicRec,
        IReadOnlyList<int>? battlefieldMagicEffects)
    {
        var enemy = enemies[slot];
        int def = enemy.Defense + (enemy.Level + 6) * 4;
        if (def < 0) def = 0;
        return CalcMagicDamage(magicStrength, def, enemy.ElementalResistance, enemy.PoisonResistance, 1, magicRec, battlefieldMagicEffects);
    }

    private int CalcMagicDamage(
        int magicStrength,
        int defense,
        IReadOnlyList<int> elementalResistance,
        int poisonResistance,
        int resistanceMultiplier,
        BattleMagicRecord? magicRec,
        IReadOnlyList<int>? battlefieldMagicEffects)
    {
        int str = unchecked((ushort)(magicStrength * random.NextInclusive(10f, 11f)));
        str /= 10;
        short sDamage = BaseDamage(str, defense);
        sDamage = (short)(sDamage / 4);
        sDamage = unchecked((short)(sDamage + (magicRec?.BaseDamage ?? 0)));

        int elem = magicRec?.Elemental ?? 0;
        if (elem != 0)
        {
            if (elem > 5)
            {
                sDamage = (short)(sDamage * (10 - ((float)poisonResistance / resistanceMultiplier)));
            }
            else
            {
                int elemRes = elem - 1 < elementalResistance.Count ? elementalResistance[elem - 1] : 0;
                sDamage = (short)(sDamage * (10 - ((float)elemRes / resistanceMultiplier)));
            }
            sDamage = (short)(sDamage / 5);
            if (elem <= 5)
            {
                int bfEffect = battlefieldMagicEffects is not null && elem - 1 < battlefieldMagicEffects.Count
                    ? battlefieldMagicEffects[elem - 1] : 0;
                sDamage = (short)(sDamage * (10 + bfEffect) / 10);
            }
        }
        return sDamage < 0 ? 0 : sDamage;
    }

    /// <summary>script.c 0x0042 / fight.c 5301 PAL_BattleSimulateMagic.</summary>
    public BattleSimulatedMagicEvent SimulateMagic(int targetSlot, int magicObjectId, int baseDamage,
        RuntimeObjectUnionTable? objectTable = null, BattleMagicTable? magicTable = null,
        IReadOnlyList<int>? battlefieldMagicEffects = null)
    {
        MagicObjectInfo? magicObj = objectTable?.GetMagic(magicObjectId);
        int magicNumber = magicObj?.MagicId ?? magicObjectId;
        BattleMagicRecord? magicRec = magicTable is not null && magicTable.TryGet(magicNumber, out var rec) ? rec : null;
        if (magicRec is { SoundId: not 0 })
            EmitBattleSfx(BattleSfxKind.MagicEffect, magicRec.SoundId, targetIndex: targetSlot);

        if (magicObj?.IsApplyToAll == true)
        {
            targetSlot = -1;
        }
        else if (targetSlot == -1)
        {
            for (int i = 0; i < enemyCount; i++)
                if (IsValidEnemySlot(i) && enemyHp[i] > 0) { targetSlot = i; break; }
        }

        var damageBySlot = new Dictionary<int, int>();
        int tableBase = magicRec?.BaseDamage ?? 0;
        int paramBase = unchecked((ushort)baseDamage);
        if (tableBase > 0 || paramBase > 0)
        {
            if (targetSlot == -1)
            {
                for (int i = 0; i < enemyCount; i++)
                {
                    if (!IsValidEnemySlot(i)) continue;
                    int dmg = CalcSimulatedMagicDamage(i, paramBase, magicRec, battlefieldMagicEffects);
                    ApplyEnemyDamage(i, dmg);
                    damageBySlot[i] = dmg;
                }
            }
            else if (IsValidEnemySlot(targetSlot))
            {
                int dmg = CalcSimulatedMagicDamage(targetSlot, paramBase, magicRec, battlefieldMagicEffects);
                ApplyEnemyDamage(targetSlot, dmg);
                damageBySlot[targetSlot] = dmg;
            }
        }

        lastSimulatedMagic = new BattleSimulatedMagicEvent(targetSlot, magicObjectId, paramBase, damageBySlot);
        Publish();
        return lastSimulatedMagic;
    }

    private int CalcSimulatedMagicDamage(int slot, int magicStrength, BattleMagicRecord? magicRec,
        IReadOnlyList<int>? battlefieldMagicEffects)
    {
        var enemy = enemies[slot];
        int def = enemy.Defense + (enemy.Level + 6) * 4;
        if (def < 0) def = 0;

        int str = unchecked((ushort)(magicStrength * random.NextInclusive(10f, 11f)));
        str /= 10;
        short sDamage = BaseDamage(str, def);
        sDamage = (short)(sDamage / 4);
        sDamage = unchecked((short)(sDamage + (magicRec?.BaseDamage ?? 0)));

        int elem = magicRec?.Elemental ?? 0;
        if (elem != 0)
        {
            if (elem > 5)
            {
                sDamage = (short)(sDamage * (10 - (float)enemy.PoisonResistance));
            }
            else
            {
                int elemRes = elem - 1 < enemy.ElementalResistance.Count ? enemy.ElementalResistance[elem - 1] : 0;
                sDamage = (short)(sDamage * (10 - (float)elemRes));
            }
            sDamage = (short)(sDamage / 5);
            if (elem <= 5)
            {
                int bfEffect = battlefieldMagicEffects is not null && elem - 1 < battlefieldMagicEffects.Count
                    ? battlefieldMagicEffects[elem - 1] : 0;
                sDamage = (short)(sDamage * (10 + bfEffect) / 10);
            }
        }
        return sDamage < 0 ? 0 : sDamage;
    }

    /// <summary>script.c 0x0067 enemyUseMagic.</summary>
    public void SetEnemyMagic(int callerSlot, int magicId, int magicRate)
    {
        if (!IsValidEnemySlot(callerSlot)) return;
        enemyMagicIds[callerSlot] = unchecked((ushort)magicId);
        enemyMagicRates[callerSlot] = magicRate == 0 ? 10 : unchecked((ushort)magicRate);
        Publish();
    }

    /// <summary>script.c 0x005C setBattleHidingTime: g_Battle.iHidingTime = -(INT)units.</summary>
    public void SetPendingHidingTime(int units)
    {
        hidingTime = -unchecked((ushort)units);
        Publish();
    }

    /// <summary>fight.c 3511 PAL_BattleCheckHidingEffect (PAL_CLASSIC): activates pending negative hiding time.</summary>
    public void ActivatePendingHiding()
    {
        if (hidingTime < 0)
        {
            hidingTime = -hidingTime;
            Publish();
        }
    }

    /// <summary>script.c 0x0069 / battle.c 1376 PAL_BattleEnemyEscape: terminates battle with result 0.</summary>
    public void EnemyEscape()
    {
        EmitBattleSfx(BattleSfxKind.EnemyEscape, BattleSfxIds.Escape);
        SetScriptBattleResult(0);
    }

    /// <summary>script.c 0x006B blowAwayEnemies: g_Battle.iBlow = (SHORT)strength.</summary>
    public void SetBlowOffset(int strength)
    {
        blowOffset = (short)strength;
        Publish();
    }

    /// <summary>script.c 0x0091 notFirstOfKindJump: true if caller is not the first enemy slot of its wObjectID.</summary>
    public bool IsEnemyNotFirstOfKind(int callerSlot)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        int targetObj = enemyObjectIds[callerSlot];
        int count = 0;
        int selfPos = 0;
        for (int i = 0; i < enemyCount; i++)
        {
            if (enemyObjectIds[i] == targetObj && enemyHp[i] > 0)
            {
                count++;
                if (i == callerSlot) selfPos = count;
            }
        }
        return selfPos > 1;
    }

    /// <summary>script.c 0x009C enemyDivide: splits a lone enemy with HP > 1 into copies+1 parts across 5 slots.</summary>
    public bool TryDivideEnemy(int callerSlot, int copies)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        int living = 0;
        for (int i = 0; i < enemyCount; i++)
            if (enemyObjectIds[i] != 0 && enemyHp[i] > 0) living++;
        if (living != 1 || enemyHp[callerSlot] <= 1) return false;

        int w = copies == 0 ? 1 : unchecked((ushort)copies);
        int x = w + 1;
        int y = w;
        int splitHp = (enemyHp[callerSlot] + y) / x;
        var source = enemies[callerSlot];
        int sourceObjId = enemyObjectIds[callerSlot];
        int sourceMaxHp = enemyMaxHp[callerSlot];

        for (int i = 0; i < MaxEnemies && w > 0; i++)
        {
            if (i == callerSlot) continue;
            if (enemyObjectIds[i] == 0 || enemyHp[i] == 0)
            {
                w--;
                InitEnemySlot(i, source with
                {
                    IsEmpty = false,
                    Hp = splitHp,
                    MaxHealth = sourceMaxHp,
                    ObjectId = sourceObjId,
                    Statuses = [],
                    Poisons = [],
                    TurnStartScript = enemyTurnStartScripts[callerSlot],
                    ReadyScript = enemyReadyScripts[callerSlot],
                    BattleEndScript = enemyBattleEndScripts[callerSlot],
                    MagicId = enemyMagicIds[callerSlot],
                    MagicRate = enemyMagicRates[callerSlot],
                    StealItem = enemyStealItems[callerSlot],
                    StealItemCount = enemyStealCounts[callerSlot],
                });
                if (i + 1 > enemyCount) enemyCount = i + 1;
            }
        }
        enemyHp[callerSlot] = splitHp;
        Publish();
        return true;
    }

    /// <summary>script.c 0x009E enemySummon: summons count monsters into empty/dead slots if not hidden/disabled.</summary>
    public bool TrySummonEnemy(int callerSlot, int objectId, int count, RuntimeObjectUnionTable? objectTable = null,
        BattleEnemyTemplateTable? enemyTemplates = null)
    {
        if (!IsValidEnemySlot(callerSlot)) return false;
        int w = (objectId == 0 || objectId == 0xFFFF) ? enemyObjectIds[callerSlot] : objectId;
        int needed = count <= 0 ? 1 : count;

        int emptySlots = 0;
        for (int i = 0; i < enemyCount; i++)
            if (enemyObjectIds[i] == 0 || enemyHp[i] == 0) emptySlots++;

        if (emptySlots < needed || hidingTime > 0 || IsEnemyUnresponsive(callerSlot))
            return false;

        ClassicBattleEnemy template = ResolveEnemyTemplate(w, callerSlot, objectTable, enemyTemplates);
        for (int i = 0; i < enemyCount && needed > 0; i++)
        {
            if (enemyObjectIds[i] == 0 || enemyHp[i] == 0)
            {
                InitEnemySlot(i, template);
                needed--;
            }
        }
        EmitBattleSfx(BattleSfxKind.EnemySummon, BattleSfxIds.EnemySummon, actorIndex: callerSlot);
        Publish();
        return true;
    }

    /// <summary>script.c 0x009F: change form without reinitializing HP, statuses, poisons or script cursors.</summary>
    public bool TryTransformEnemy(int callerSlot, int objectId, RuntimeObjectUnionTable? objectTable = null,
        BattleEnemyTemplateTable? enemyTemplates = null)
    {
        if (!IsValidEnemySlot(callerSlot) || hidingTime > 0 || IsEnemyUnresponsive(callerSlot))
            return false;
        ApplyEnemyTemplate(callerSlot, ResolveEnemyTemplate(objectId, callerSlot, objectTable, enemyTemplates));
        EmitBattleSfx(BattleSfxKind.EnemyTransform, BattleSfxIds.EnemyTransform, actorIndex: callerSlot);
        Publish();
        return true;
    }

    private ClassicBattleEnemy ResolveEnemyTemplate(int objectId, int fallbackSlot,
        RuntimeObjectUnionTable? objectTable, BattleEnemyTemplateTable? enemyTemplates)
    {
        EnemyObjectInfo? info = objectTable?.GetEnemy(objectId);
        int enemyId = info?.EnemyId ?? objectId;
        int Script(int slot, int fallback) => useSetupObjectScriptEntries
            && boundObjectScriptOverrides is not null
            && boundObjectScriptOverrides.TryGetValue((objectId, slot), out int entry) ? entry : fallback;
        if (enemyTemplates is not null && enemyTemplates.TryGet(enemyId, out var template) && template is not null)
        {
            return template with
            {
                IsEmpty = false,
                ObjectId = objectId,
                TurnStartScript = Script(0, info?.ScriptOnTurnStart ?? template.TurnStartScript),
                BattleEndScript = Script(1, info?.ScriptOnBattleEnd ?? template.BattleEndScript),
                ReadyScript = Script(2, info?.ScriptOnReady ?? template.ReadyScript),
                ResistanceToSorcery = info?.ResistanceToSorcery ?? template.ResistanceToSorcery
            };
        }
        // Fallback when no template table is supplied: clone caller's base template with new ObjectId/Id.
        return enemies[fallbackSlot] with
        {
            IsEmpty = false,
            Id = enemyId > 0 ? enemyId : enemies[fallbackSlot].Id,
            ObjectId = objectId,
            Hp = enemyMaxHp[fallbackSlot],
            MaxHealth = enemyMaxHp[fallbackSlot],
            TurnStartScript = Script(0, info?.ScriptOnTurnStart ?? enemies[fallbackSlot].TurnStartScript),
            BattleEndScript = Script(1, info?.ScriptOnBattleEnd ?? enemies[fallbackSlot].BattleEndScript),
            ReadyScript = Script(2, info?.ScriptOnReady ?? enemies[fallbackSlot].ReadyScript),
            ResistanceToSorcery = info?.ResistanceToSorcery ?? enemies[fallbackSlot].ResistanceToSorcery
        };
    }

    /// <summary>Binds optional party poison state and round-end poison script runners
    /// (fight.c:1620-1662: player poison scripts receive roleId; enemy poison scripts receive enemySlot).</summary>
    public void BindPoisonContext(
        PartyPoisonState? partyPoisons = null,
        Func<int, int, int>? runPlayerPoisonScript = null,
        Func<int, int, int>? runEnemyPoisonScript = null)
    {
        boundPartyPoisons = partyPoisons;
        this.runPlayerPoisonScript = runPlayerPoisonScript;
        this.runEnemyPoisonScript = runEnemyPoisonScript;
        Publish();
    }

    internal void CurePartyPoisonsAfterBattle()
    {
        const int maxLevel = 3;
        if (boundPartyPoisons is not null)
            foreach (int roleId in boundPartyPoisons.PartyRoleIds)
                boundPartyPoisons.CureByLevel(roleId, maxLevel, boundObjectTable);

        // Standalone battles keep local slots for players without a bound party row.
        for (int i = 0; i < players.Length; i++)
        {
            if (boundPartyPoisons?.PartyRoleIds.Contains(players[i].RoleId) == true) continue;
            var row = playerPoisons[i];
            for (int p = 0; p < row.Length; p++)
            {
                int id = row[p].PoisonId;
                if (id != 0 && (boundObjectTable?.GetPoison(id)?.PoisonLevel ?? 0) <= maxLevel)
                    row[p] = new PoisonSlot(0, 0);
            }
        }
        Publish();
    }

    /// <summary>Reads a player's active status turn counter (0 = inactive).</summary>
    public int GetPlayerStatus(int partyIndex, BattleStatus status) =>
        partyIndex >= 0 && partyIndex < players.Length ? playerStatuses[partyIndex][(int)status] : 0;

    /// <summary>Reads an enemy's active status turn counter (0 = inactive).</summary>
    public int GetEnemyStatus(int enemySlot, BattleStatus status) =>
        IsValidEnemySlot(enemySlot) ? enemyStatuses[enemySlot][(int)status] : 0;

    /// <summary>global.c PAL_SetPlayerStatus (PAL_CLASSIC): applies a battle status to a party member.</summary>
    public bool TrySetPlayerStatus(int partyIndex, int status, int rounds)
    {
        if (partyIndex < 0 || partyIndex >= players.Length || status is < 0 or >= BattleEquipmentState.StatusCount)
            return false;
        int word = unchecked((ushort)rounds);
        switch (status)
        {
            case StatusConfused:
            case StatusDisabled:
            case StatusSleep:
            case StatusSilence:
                if (playerStatuses[partyIndex][status] == 0)
                    playerStatuses[partyIndex][status] = word;
                break;
            case StatusPuppet:
                if (playerHp[partyIndex] != 0) return false;
                if (playerStatuses[partyIndex][status] < word)
                    playerStatuses[partyIndex][status] = word;
                break;
            case StatusBravery:
            case StatusProtect:
            case StatusHaste:
            case StatusDualAttack:
                if (playerHp[partyIndex] != 0 && playerStatuses[partyIndex][status] < word)
                    playerStatuses[partyIndex][status] = word;
                break;
            default:
                return false;
        }
        Publish();
        return true;
    }

    /// <summary>Applies a battle status to a party member addressed by roleId.</summary>
    public bool TrySetPlayerStatusByRole(int roleId, int status, int rounds)
    {
        int partyIndex = PartyIndexOfRole(roleId);
        return partyIndex >= 0 && TrySetPlayerStatus(partyIndex, status, rounds);
    }

    /// <summary>global.c PAL_RemovePlayerStatus: clears a timed status (&lt;= 999) while preserving persistent equipment statuses (&gt;= 1000).</summary>
    public void RemovePlayerStatus(int partyIndex, int status)
    {
        if (partyIndex < 0 || partyIndex >= players.Length || status is < 0 or >= BattleEquipmentState.StatusCount)
            return;
        if (playerStatuses[partyIndex][status] >= BattleEquipmentState.PersistentStatusFloor)
            return;
        playerStatuses[partyIndex][status] = 0;
        Publish();
    }

    /// <summary>Clears a timed status on a party member addressed by roleId.</summary>
    public void RemovePlayerStatusByRole(int roleId, int status)
    {
        int partyIndex = PartyIndexOfRole(roleId);
        if (partyIndex >= 0) RemovePlayerStatus(partyIndex, status);
    }

    /// <summary>Clears a status on an enemy slot.</summary>
    public void ClearEnemyStatus(int enemySlot, int status)
    {
        if (!IsValidEnemySlot(enemySlot) || status is < 0 or >= BattleEquipmentState.StatusCount)
            return;
        enemyStatuses[enemySlot][status] = 0;
        Publish();
    }

    /// <summary>Applies poison damage (or general direct damage) to a party member, clamping HP at 0 and emitting death SFX.</summary>
    public void InflictDamageToPlayer(int partyIndex, int damage)
    {
        if (partyIndex < 0 || partyIndex >= players.Length || damage <= 0 || playerHp[partyIndex] == 0)
            return;
        int prevHp = playerHp[partyIndex];
        playerHp[partyIndex] = Math.Max(0, prevHp - damage);
        if (prevHp > 0 && playerHp[partyIndex] == 0)
            EmitBattleSfx(BattleSfxKind.PlayerDeath, players[partyIndex].DeathSound, targetIndex: partyIndex);
        Publish();
    }

    /// <summary>Applies direct/poison damage to a party member addressed by roleId.</summary>
    public void InflictDamageToPlayerByRole(int roleId, int damage)
    {
        int partyIndex = PartyIndexOfRole(roleId);
        if (partyIndex >= 0) InflictDamageToPlayer(partyIndex, damage);
    }

    /// <summary>Adds a poison (objectId + round-end script entry) to a party member.</summary>
    public bool ApplyPoisonToPlayer(int partyIndex, int poisonId, int scriptEntry = 0)
    {
        if (partyIndex < 0 || partyIndex >= players.Length || poisonId is < 1 or > 65535)
            return false;
        int roleId = players[partyIndex].RoleId;
        if (boundPartyPoisons is not null && boundPartyPoisons.PartyRoleIds.Contains(roleId))
        {
            bool added = boundPartyPoisons.TryAddPoison(roleId, poisonId, scriptEntry);
            if (added) Publish();
            return added;
        }
        for (int j = 0; j < MaxPlayerPoisons; j++)
            if (playerPoisons[partyIndex][j].PoisonId == poisonId) return false;
        for (int j = 0; j < MaxPlayerPoisons; j++)
        {
            if (playerPoisons[partyIndex][j].PoisonId == 0)
            {
                playerPoisons[partyIndex][j] = new PoisonSlot(poisonId, unchecked((ushort)scriptEntry));
                Publish();
                return true;
            }
        }
        return false;
    }

    /// <summary>Removes a specific poison object ID from a party member.</summary>
    public void CurePoisonForPlayer(int partyIndex, int poisonId)
    {
        if (partyIndex < 0 || partyIndex >= players.Length) return;
        int roleId = players[partyIndex].RoleId;
        if (boundPartyPoisons is not null && boundPartyPoisons.PartyRoleIds.Contains(roleId))
        {
            boundPartyPoisons.CureByKind(roleId, poisonId);
            Publish();
            return;
        }
        for (int j = 0; j < MaxPlayerPoisons; j++)
            if (playerPoisons[partyIndex][j].PoisonId == poisonId)
                playerPoisons[partyIndex][j] = new PoisonSlot(0, 0);
        Publish();
    }

    /// <summary>Adds a poison (objectId + round-end script entry) directly to an enemy slot (bypassing sorcery resistance roll).</summary>
    public bool AddEnemyPoison(int enemySlot, int poisonId, int scriptEntry = 0)
    {
        if (!IsValidEnemySlot(enemySlot) || poisonId is < 1 or > 65535) return false;
        for (int j = 0; j < MaxEnemyPoisons; j++)
            if (enemyPoisons[enemySlot][j].PoisonId == poisonId) return false;
        for (int j = 0; j < MaxEnemyPoisons; j++)
        {
            if (enemyPoisons[enemySlot][j].PoisonId == 0)
            {
                enemyPoisons[enemySlot][j] = new PoisonSlot(poisonId, unchecked((ushort)scriptEntry));
                Publish();
                return true;
            }
        }
        return false;
    }

    private IReadOnlyList<int> GetPlayerPoisonIds(int partyIndex)
    {
        int roleId = players[partyIndex].RoleId;
        if (boundPartyPoisons is not null && boundPartyPoisons.PartyRoleIds.Contains(roleId))
        {
            var boundSlots = boundPartyPoisons.Slots(roleId);
            return boundSlots.Any(s => s.PoisonId != 0)
                ? (IReadOnlyList<int>)Array.AsReadOnly(boundSlots.Where(s => s.PoisonId != 0).Select(s => s.PoisonId).ToArray())
                : Array.Empty<int>();
        }
        return playerPoisons[partyIndex].Any(s => s.PoisonId != 0)
            ? (IReadOnlyList<int>)Array.AsReadOnly(playerPoisons[partyIndex].Where(s => s.PoisonId != 0).Select(s => s.PoisonId).ToArray())
            : Array.Empty<int>();
    }

    /// <summary>fight.c:3760-3854 kBattleActionAttackMate: confused player attacks a random living ally.</summary>
    private void AttackMate(int partyIndex)
    {
        bool hasOtherAlive = false;
        for (int i = 0; i < players.Length; i++)
        {
            if (i != partyIndex && playerHp[i] > 0)
            {
                hasOtherAlive = true;
                break;
            }
        }
        if (!hasOtherAlive) return;

        int target;
        do { target = random.NextInclusive(0, players.Length - 1); }
        while (target == partyIndex || playerHp[target] == 0);

        int str = EffectivePanel(players[partyIndex].Attack, boostAttack[partyIndex]);
        int def = EffectivePanel(players[target].Defense, boostDefense[target]);
        if (defending[target]) def = unchecked((ushort)(def * 2));

        short damage = BaseDamage(str, def);
        damage = (short)(damage / 2);
        if (playerStatuses[target][StatusProtect] > 0) damage = (short)(damage / 2);
        if (damage <= 0) damage = 1;
        if (damage > playerHp[target]) damage = (short)playerHp[target];

        EmitBattleSfx(BattleSfxKind.PlayerWeapon, players[partyIndex].WeaponSound, actorIndex: partyIndex, targetIndex: target);
        int prevHp = playerHp[target];
        playerHp[target] -= damage;
        if (prevHp > 0 && playerHp[target] == 0)
            EmitBattleSfx(BattleSfxKind.PlayerDeath, players[target].DeathSound, actorIndex: partyIndex, targetIndex: target);

        var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Player, players[target].RoleId, damage, false, false)
        { ActorIndex = partyIndex, TargetIndex = target, FriendlyFire = true };
        Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
    }

    /// <summary>fight.c:4591-4655: confused enemy picks a random living enemy; if different from itself, deals physical damage.</summary>
    private void EnemyAttackConfused(int enemySlot)
    {
        int target;
        do { target = random.NextInclusive(0, enemyCount - 1); }
        while (!IsValidEnemySlot(target) || enemyHp[target] == 0);

        if (target == enemySlot) return;

        int str = enemies[enemySlot].Attack + (enemies[enemySlot].Level + 6) * 6;
        int def = enemies[target].Defense + (enemies[target].Level + 6) * 4;
        short baseDmg = BaseDamage(str, def);
        int physRes = enemies[target].PhysicalResistance;
        short damage = physRes != 0 ? (short)(baseDmg * 2 / physRes) : (short)(baseDmg * 2);
        if (damage <= 0) damage = 1;

        ApplyEnemyDamage(target, damage);
        var record = new ClassicBattleAction(Current.Round, ClassicBattleSide.Enemy, enemies[target].Id, damage, false, false)
        { ActorIndex = enemySlot, TargetIndex = target, FriendlyFire = true };
        Current = Current with { LastAction = record, LastActionTargets = Array.AsReadOnly([record]) };
    }

    // fight.c:1616-1631 shares HP with the interpreter. The last strike hasn't been
    // published yet, and a poison can affect the entire party, not just its caller.
    private int RunRoundEndPlayerPoison(int entry, int roleId)
    {
        if (boundRoleLiveState is null) return runPlayerPoisonScript!(entry, roleId);
        Span<int> before = stackalloc int[players.Length];
        playerHp.AsSpan().CopyTo(before);
        for (int i = 0; i < players.Length; i++)
        {
            int id = players[i].RoleId;
            if (boundRoleLiveState.Roles.TryGetValue(id, out var role) && role.Hp != before[i])
                boundRoleLiveState.SetField(id, 9, before[i]);
        }
        int next = runPlayerPoisonScript!(entry, roleId);
        for (int i = 0; i < players.Length; i++)
            if (boundRoleLiveState.Roles.TryGetValue(players[i].RoleId, out var role) && role.Hp != before[i])
                playerHp[i] = role.Hp;
        return next;
    }

    /// <summary>fight.c:1614-1662: end-of-round player poisons + status decrements, then enemy poisons + status decrements.</summary>
    private void SettleEndOfRoundPoisonsAndStatuses()
    {
        for (int i = 0; i < players.Length; i++)
        {
            int roleId = players[i].RoleId;
            bool useBound = boundPartyPoisons is not null && boundPartyPoisons.PartyRoleIds.Contains(roleId);
            for (int j = 0; j < MaxPlayerPoisons; j++)
            {
                PoisonSlot slot = useBound ? boundPartyPoisons!.Slots(roleId)[j] : playerPoisons[i][j];
                if (slot.PoisonId == 0) continue;
                int scriptAddr = slot.ScriptEntry != 0
                    ? slot.ScriptEntry
                    : (boundObjectTable?.GetScriptSlot(slot.PoisonId, 0) ?? 0);
                if (scriptAddr != 0 && runPlayerPoisonScript is not null)
                {
                    int nextEntry = RunRoundEndPlayerPoison(scriptAddr, roleId);
                    if (useBound) boundPartyPoisons!.TryUpdateScriptEntry(roleId, j, nextEntry);
                    else playerPoisons[i][j] = slot with { ScriptEntry = nextEntry };
                    EmitBattleSfx(BattleSfxKind.PoisonTick, 0, targetIndex: i);
                    SettleScriptOutcome();
                    if (Completion is not null) return;
                }
            }

            // fight.c:1632-1638: decrement timed statuses (1..999); persistent equipment statuses (>= 1000) stay intact.
            for (int s = 0; s < BattleEquipmentState.StatusCount; s++)
            {
                if (playerStatuses[i][s] > 0 && playerStatuses[i][s] < BattleEquipmentState.PersistentStatusFloor)
                    playerStatuses[i][s]--;
            }
        }

        var enemyPoisonRunner = runEnemyPoisonScript ?? runEnemyScript;
        for (int i = 0; i < enemyCount; i++)
        {
            if (!IsValidEnemySlot(i) || enemyHp[i] == 0) continue;
            for (int j = 0; j < MaxEnemyPoisons; j++)
            {
                PoisonSlot slot = enemyPoisons[i][j];
                if (slot.PoisonId == 0) continue;
                int scriptAddr = slot.ScriptEntry != 0
                    ? slot.ScriptEntry
                    : (boundObjectTable?.GetScriptSlot(slot.PoisonId, 2) ?? 0);
                if (scriptAddr != 0 && enemyPoisonRunner is not null)
                {
                    int nextEntry = enemyPoisonRunner(scriptAddr, i);
                    enemyPoisons[i][j] = slot with { ScriptEntry = nextEntry };
                    EmitBattleSfx(BattleSfxKind.PoisonTick, 0, targetIndex: i);
                    SettleScriptOutcome();
                    if (Completion is not null) return;
                    if (enemyHp[i] == 0) break;
                }
            }

            // fight.c:1655-1661: decrement enemy timed statuses.
            if (enemyHp[i] > 0)
            {
                for (int s = 0; s < BattleEquipmentState.StatusCount; s++)
                {
                    if (enemyStatuses[i][s] > 0 && enemyStatuses[i][s] < BattleEquipmentState.PersistentStatusFloor)
                        enemyStatuses[i][s]--;
                }
            }
        }
    }
}
