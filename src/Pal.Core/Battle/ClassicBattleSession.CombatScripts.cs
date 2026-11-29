using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

public sealed partial class ClassicBattleSession
{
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

    private void InitEnemySlot(int slot, ClassicBattleEnemy enemy)
    {
        enemies[slot] = enemy;
        enemyHp[slot] = enemy.Hp;
        enemyMaxHp[slot] = enemy.MaxHealth > 0 ? enemy.MaxHealth : enemy.Hp;
        enemyObjectIds[slot] = enemy.IsEmpty ? 0 : (enemy.ObjectId != 0 ? enemy.ObjectId : enemy.Id);
        Array.Clear(enemyStatuses[slot]);
        if (enemy.Statuses.Count > 0)
            for (int s = 0; s < Math.Min(BattleEquipmentState.StatusCount, enemy.Statuses.Count); s++)
                enemyStatuses[slot][s] = enemy.Statuses[s];
        for (int p = 0; p < MaxEnemyPoisons; p++)
            enemyPoisons[slot][p] = p < enemy.Poisons.Count && enemy.Poisons[p] != 0
                ? new PoisonSlot(enemy.Poisons[p], 0)
                : new PoisonSlot(0, 0);
        enemyMagicIds[slot] = enemy.MagicId;
        enemyMagicRates[slot] = enemy.MagicRate;
        enemyStealItems[slot] = enemy.StealItem;
        enemyStealCounts[slot] = enemy.StealItemCount;
        enemyTurnStartScripts[slot] = enemy.TurnStartScript;
        enemyReadyScripts[slot] = enemy.ReadyScript;
        enemyBattleEndScripts[slot] = enemy.BattleEndScript;
    }

    private bool IsValidEnemySlot(int slot) => slot >= 0 && slot < enemyCount && !enemies[slot].IsEmpty && enemyObjectIds[slot] != 0;

    private bool IsEnemyUnresponsive(int slot) =>
        enemyStatuses[slot][StatusSleep] != 0 || enemyStatuses[slot][StatusDisabled] != 0 || enemyStatuses[slot][StatusConfused] != 0;

    private void ApplyEnemyDamage(int slot, int damage)
    {
        if (slot < 0 || slot >= enemyCount || enemies[slot].IsEmpty || enemyObjectIds[slot] == 0) return;
        int previousHp = enemyHp[slot];
        enemyHp[slot] = Math.Max(0, previousHp - Math.Max(0, damage));
        if (previousHp > 0 && enemyHp[slot] == 0)
        {
            experienceGained += enemies[slot].Experience;
            cashGained += enemies[slot].Cash;
            EmitBattleSfx(BattleSfxKind.EnemyDeath, enemies[slot].DeathSound, targetIndex: slot);
        }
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
        if (statField is not (17 or 18 or 19 or 20 or 21)) return false;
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
        Finish(ClassicBattlePhase.Escaped);
        Publish();
        return true;
    }

    /// <summary>script.c 0x008A enableAutoBattle.</summary>
    public void EnableAutoBattle()
    {
        autoBattle = true;
        Publish();
    }

    /// <summary>script.c 0x0089 setBattleResult: stores raw BATTLERESULT word and settles terminal outcomes.</summary>
    public void SetScriptBattleResult(int resultWord)
    {
        int word = unchecked((ushort)resultWord);
        scriptBattleResult = word;
        switch (word)
        {
            case 0: // kBattleResultTerminated
            case 3: // kBattleResultWon
                Finish(ClassicBattlePhase.Won);
                break;
            case 1: // kBattleResultLost
                Finish(ClassicBattlePhase.Lost);
                break;
            case 0xFFFF: // kBattleResultFleed
                Finish(ClassicBattlePhase.Escaped);
                break;
        }
        Publish();
    }

    /// <summary>script.c 0x0021 inflictDamageToEnemy.</summary>
    public void InflictDamageToEnemy(int scope, int callerSlot, int damage)
    {
        int dmg = unchecked((ushort)damage);
        if (scope != 0)
        {
            for (int i = 0; i < enemyCount; i++)
                if (IsValidEnemySlot(i))
                    ApplyEnemyDamage(i, dmg);
        }
        else if (IsValidEnemySlot(callerSlot))
        {
            ApplyEnemyDamage(callerSlot, dmg);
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
            maxHp = template.MaxHealth > 0 ? template.MaxHealth : template.Hp;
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
        DynamicEventWorld? world = null, Func<int, int, int>? runEnemyPoisonScript = null)
    {
        if (scope != 0)
        {
            for (int i = 0; i < enemyCount; i++)
                if (IsValidEnemySlot(i))
                    TryPoisonOneEnemy(i, callerSlot, poisonId, objectTable, world, runEnemyPoisonScript);
        }
        else if (IsValidEnemySlot(callerSlot))
        {
            TryPoisonOneEnemy(callerSlot, callerSlot, poisonId, objectTable, world, runEnemyPoisonScript);
        }
        Publish();
    }

    private void TryPoisonOneEnemy(int slot, int scriptCaller, int poisonId, RuntimeObjectUnionTable? objectTable,
        DynamicEventWorld? world, Func<int, int, int>? runEnemyPoisonScript)
    {
        int res = ResolveEnemySorceryResistance(slot, objectTable);
        if (random.NextInclusive(0, 9) < res) return;
        for (int j = 0; j < MaxEnemyPoisons; j++)
            if (enemyPoisons[slot][j].PoisonId == poisonId) return;
        for (int j = 0; j < MaxEnemyPoisons; j++)
        {
            if (enemyPoisons[slot][j].PoisonId == 0)
            {
                int enemyScript = objectTable?.GetScriptSlot(poisonId, 2, world?.ObjectScripts) ?? 0;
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
        scriptBattleResult = 0;
        Finish(ClassicBattlePhase.Won);
        Publish();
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

    /// <summary>script.c 0x009F enemyTransform: replaces caller's enemy template while keeping its current HP.</summary>
    public bool TryTransformEnemy(int callerSlot, int objectId, RuntimeObjectUnionTable? objectTable = null,
        BattleEnemyTemplateTable? enemyTemplates = null)
    {
        if (!IsValidEnemySlot(callerSlot) || hidingTime > 0 || IsEnemyUnresponsive(callerSlot))
            return false;
        int preservedHp = enemyHp[callerSlot];
        ClassicBattleEnemy template = ResolveEnemyTemplate(objectId, callerSlot, objectTable, enemyTemplates);
        InitEnemySlot(callerSlot, template);
        enemyHp[callerSlot] = preservedHp;
        EmitBattleSfx(BattleSfxKind.EnemyTransform, BattleSfxIds.EnemyTransform, actorIndex: callerSlot);
        Publish();
        return true;
    }

    private ClassicBattleEnemy ResolveEnemyTemplate(int objectId, int fallbackSlot,
        RuntimeObjectUnionTable? objectTable, BattleEnemyTemplateTable? enemyTemplates)
    {
        EnemyObjectInfo? info = objectTable?.GetEnemy(objectId);
        int enemyId = info?.EnemyId ?? objectId;
        if (enemyTemplates is not null && enemyTemplates.TryGet(enemyId, out var template) && template is not null)
        {
            return template with
            {
                IsEmpty = false,
                ObjectId = objectId,
                TurnStartScript = info?.ScriptOnTurnStart ?? template.TurnStartScript,
                BattleEndScript = info?.ScriptOnBattleEnd ?? template.BattleEndScript,
                ReadyScript = info?.ScriptOnReady ?? template.ReadyScript,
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
            TurnStartScript = info?.ScriptOnTurnStart ?? enemies[fallbackSlot].TurnStartScript,
            BattleEndScript = info?.ScriptOnBattleEnd ?? enemies[fallbackSlot].BattleEndScript,
            ReadyScript = info?.ScriptOnReady ?? enemies[fallbackSlot].ReadyScript,
            ResistanceToSorcery = info?.ResistanceToSorcery ?? enemies[fallbackSlot].ResistanceToSorcery
        };
    }
}
