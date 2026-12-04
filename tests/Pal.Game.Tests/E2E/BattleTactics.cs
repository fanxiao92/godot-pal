using System;
using System.Collections.Generic;
using System.Linq;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Game.Tests.E2E;

/// <summary>
/// Pure .NET battle tactics shared by GameplayDriver (Godot GPU E2E) and Pal.Core.UnitTests
/// (millisecond offline ClassicBattleSession simulations).
/// </summary>
public static class BattleTactics
{
    public static readonly int[] FallbackReviveMagics = [301, 300]; // 赎魂咒, 还魂咒
    public static readonly int[] FallbackHealMagics = [299, 298, 297, 296]; // 五气朝元, 元灵归心术, 观音咒, 气疗术
    public static readonly int[] FallbackAttackMagics = [345, 316, 312, 321, 327, 332]; // 御剑术, 雷咒, 炎咒, 风咒, 冰咒, 土咒
    public static readonly int[] ReviveItems = [96, 97]; // 还魂香, 赎魂灯
    public static readonly int[] HealItems = [92, 91, 90, 89, 88, 84, 83, 82, 81, 80, 79]; // 灵葫仙丹..止血草
    public static readonly int[] MpItems = [87, 86, 85]; // 龙涎草, 还神丹, 鼠儿果

    public readonly record struct MagicChoiceDecision(int ChoiceIndex, int ObjectId, bool IsRevive, bool IsHeal, bool IsProtect, bool IsPartyScope);

    public static int CountLivingEnemies(IReadOnlyList<ClassicBattleEnemyView>? enemies, int fallbackCount = 1) =>
        enemies is null ? Math.Max(1, fallbackCount) : Math.Max(1, enemies.Count(e => e.Hp > 0));

    public static bool HasProtectStatus(ClassicBattlePlayerView player) =>
        player.Statuses.Count > 6 && player.Statuses[6] >= 2;

    public static bool ShouldCastProtect(
        IReadOnlyList<ClassicBattlePlayerView>? players,
        IReadOnlyList<ClassicBattleEnemyView>? enemies)
    {
        if (players is null || enemies is null) return false;
        int totalEnemyHp = enemies.Sum(e => Math.Max(0, e.Hp));
        if (totalEnemyHp < 350) return false; // Keep Protect active while boss still has significant HP
        return players.Any(p => p.Hp > 0 && !HasProtectStatus(p));
    }

    public static bool ShouldHeal(
        int selectingIndex,
        IReadOnlyList<ClassicBattlePlayerView>? players,
        IReadOnlyList<ClassicBattleEnemyView>? enemies,
        bool healedThisRound)
    {
        if (players is null || players.Count == 0) return false;
        int livingAllies = players.Count(p => p.Hp > 0);
        if (livingAllies == 0) return false;
        int livingEnemies = CountLivingEnemies(enemies);
        int EffectiveThreshold(ClassicBattlePlayerView p, int baseFlat, double maxHpRatio)
        {
            int scaled = p.MaxHp > 0 ? Math.Max(baseFlat, (int)Math.Ceiling(p.MaxHp * maxHpRatio)) : baseFlat;
            return HasProtectStatus(p) ? (int)(scaled * 0.65) : scaled;
        }
        if (livingAllies == 1)
        {
            if (healedThisRound) return false;
            int baseThr = livingEnemies >= 2 ? 120 : 100;
            double ratio = livingEnemies >= 2 ? 0.50 : 0.45;
            return players.Any(p => p.Hp > 0 && p.Hp <= EffectiveThreshold(p, baseThr, ratio));
        }
        bool isPrimaryDps = selectingIndex == 0;
        if (isPrimaryDps)
        {
            int baseThr = livingEnemies >= 2 ? 110 : 85;
            double ratio = livingEnemies >= 2 ? 0.45 : 0.40;
            int injuredCount = players.Count(p => p.Hp > 0 && p.Hp <= EffectiveThreshold(p, baseThr, ratio));
            return injuredCount >= 2;
        }
        if (healedThisRound) return false;
        int supportThr = livingEnemies >= 2 ? 130 : 95;
        double supportRatio = livingEnemies >= 2 ? 0.55 : 0.50;
        return players.Any(p => p.Hp > 0 && p.Hp <= EffectiveThreshold(p, supportThr, supportRatio));
    }

    public static bool ShouldRestoreMp(
        int selectingIndex,
        IReadOnlyList<ClassicBattlePlayerView>? players,
        IReadOnlyList<ClassicBattleEnemyView>? enemies,
        int minSpellMpCost = 15)
    {
        if (players is null || selectingIndex < 0 || selectingIndex >= players.Count) return false;
        var actor = players[selectingIndex];
        if (actor.Hp <= 0 || actor.MaxMp < 60) return false;
        int totalEnemyHp = enemies is null ? 0 : enemies.Sum(e => Math.Max(0, e.Hp));
        if (totalEnemyHp < 250) return false;
        int mpThreshold = Math.Max(minSpellMpCost, (int)Math.Ceiling(actor.MaxMp * 0.15));
        return actor.Mp < mpThreshold;
    }

    public static MagicChoiceDecision SelectMagic(
        IReadOnlyList<int> choices,
        int currentMp,
        bool needRevive,
        bool needHeal,
        int livingEnemyCount,
        IReadOnlySet<int>? unaffordableMagics,
        RuntimeObjectUnionTable? objTable,
        BattleMagicTable? magicTable,
        TriggerEventCollection? events,
        bool needProtect = false)
    {
        if (choices.Count == 0) return new(-1, 0, false, false, false, false);

        bool IsAffordable(int objId, out BattleMagicRecord? rec)
        {
            rec = null;
            if (unaffordableMagics is not null && unaffordableMagics.Contains(objId)) return false;
            if (magicTable is null) return true;
            int magicNum = objTable?.GetMagic(objId)?.MagicId ?? objId;
            if (!magicTable.TryGet(magicNum, out rec) || rec is null) return true;
            return rec.CostMp <= currentMp;
        }

        (int HealAmt, bool IsRevive, bool IsProtect, bool IsParty) InspectSupport(int objId, BattleMagicRecord? rec)
        {
            int scriptOnSuccess = objTable?.GetScriptSlot(objId, 0) ?? 0;
            if (events is not null && scriptOnSuccess > 0)
            {
                var summary = events.SummarizeSupportScript(scriptOnSuccess);
                if (summary.HealAmount > 0 || summary.IsRevive || summary.IsProtectBuff)
                    return summary;
            }
            if (rec is not null)
            {
                var mType = (BattleMagicType)rec.Type;
                int signedDmg = unchecked((short)rec.BaseDamage);
                if (mType is BattleMagicType.ApplyToPlayer or BattleMagicType.ApplyToParty && signedDmg > 0)
                    return (signedDmg, false, false, mType == BattleMagicType.ApplyToParty);
            }
            return (0, false, false, false);
        }

        if (needRevive)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                int objId = choices[i];
                if (!IsAffordable(objId, out var rec)) continue;
                var (_, isRevive, _, isParty) = InspectSupport(objId, rec);
                if (isRevive) return new(i, objId, true, false, false, isParty);
            }
            if (events is null)
            {
                foreach (int rm in FallbackReviveMagics)
                {
                    if (!IsAffordable(rm, out _)) continue;
                    for (int i = 0; i < choices.Count; i++)
                        if (choices[i] == rm) return new(i, rm, true, false, false, false);
                }
            }
        }

        if (needHeal)
        {
            int bestIdx = -1;
            int bestObjId = 0;
            int bestScore = 0;
            bool bestParty = false;
            for (int i = 0; i < choices.Count; i++)
            {
                int objId = choices[i];
                if (!IsAffordable(objId, out var rec)) continue;
                var (healAmt, _, _, isParty) = InspectSupport(objId, rec);
                if (healAmt <= 0) continue;
                int score = healAmt + (isParty ? 200 : 0);
                if (score > bestScore)
                {
                    bestScore = score;
                    bestIdx = i;
                    bestObjId = objId;
                    bestParty = isParty;
                }
            }
            if (bestIdx >= 0) return new(bestIdx, bestObjId, false, true, false, bestParty);

            if (events is null)
            {
                foreach (int hm in FallbackHealMagics)
                {
                    if (!IsAffordable(hm, out _)) continue;
                    for (int i = 0; i < choices.Count; i++)
                        if (choices[i] == hm) return new(i, hm, false, true, false, hm == 299);
                }
            }
        }

        if (needProtect)
        {
            for (int i = 0; i < choices.Count; i++)
            {
                int objId = choices[i];
                if (!IsAffordable(objId, out var rec)) continue;
                var (_, _, isProtect, isParty) = InspectSupport(objId, rec);
                if (isProtect) return new(i, objId, false, false, true, isParty);
            }
        }

        if (magicTable is not null)
        {
            int bestAtkIdx = -1;
            int bestAtkObjId = 0;
            int bestAtkScore = 0;
            for (int i = 0; i < choices.Count; i++)
            {
                int objId = choices[i];
                if (!IsAffordable(objId, out var rec) || rec is null) continue;
                var mType = (BattleMagicType)rec.Type;
                int signedDmg = unchecked((short)rec.BaseDamage);
                if (mType is BattleMagicType.Normal or BattleMagicType.AttackAll && signedDmg > 0)
                {
                    int score = mType == BattleMagicType.AttackAll
                        ? signedDmg * Math.Max(1, livingEnemyCount)
                        : signedDmg;
                    if (score > bestAtkScore)
                    {
                        bestAtkScore = score;
                        bestAtkIdx = i;
                        bestAtkObjId = objId;
                    }
                }
            }
            if (bestAtkIdx >= 0) return new(bestAtkIdx, bestAtkObjId, false, false, false, false);
        }

        foreach (int am in FallbackAttackMagics)
        {
            if (!IsAffordable(am, out _)) continue;
            for (int i = 0; i < choices.Count; i++)
                if (choices[i] == am) return new(i, am, false, false, false, false);
        }
        return new(-1, 0, false, false, false, false);
    }

    public static int SelectLowestHpLivingEnemy(IReadOnlyList<ClassicBattleEnemyView>? enemies, int defaultSlot = 0)
    {
        if (enemies is null || enemies.Count == 0) return defaultSlot;
        int bestSlot = defaultSlot;
        int lowestHp = int.MaxValue;
        for (int i = 0; i < enemies.Count; i++)
        {
            if (enemies[i].Hp <= 0) continue;
            if (enemies[i].Hp < lowestHp)
            {
                lowestHp = enemies[i].Hp;
                bestSlot = i;
            }
        }
        return bestSlot;
    }

    public static int SelectAllyTarget(IReadOnlyList<ClassicBattlePlayerView>? players, bool forRevive, bool forProtect = false)
    {
        if (players is null || players.Count == 0) return 0;
        if (forRevive)
        {
            for (int i = 0; i < players.Count; i++)
                if (players[i].Hp <= 0) return i;
            return 0;
        }
        if (forProtect)
        {
            int best = 0;
            int lowestUnprotectedHp = int.MaxValue;
            for (int i = 0; i < players.Count; i++)
            {
                if (players[i].Hp <= 0 || HasProtectStatus(players[i])) continue;
                if (players[i].Hp < lowestUnprotectedHp) { lowestUnprotectedHp = players[i].Hp; best = i; }
            }
            return best;
        }
        int targetAlly = 0;
        int lowestHp = int.MaxValue;
        for (int i = 0; i < players.Count; i++)
        {
            if (players[i].Hp <= 0) continue;
            if (players[i].Hp < lowestHp)
            {
                lowestHp = players[i].Hp;
                targetAlly = i;
            }
        }
        return targetAlly;
    }
}
