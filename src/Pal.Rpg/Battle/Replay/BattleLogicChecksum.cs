using System.Buffers;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Pal.Gameplay.GAS;
using Pal.Rpg.Battle.Rules;

namespace Pal.Rpg.Battle.Replay;

/// <summary>
/// Canonical, little-endian, culture-independent SHA-256 logic checksum calculator for
/// <see cref="BattleSession"/> round-end and terminal battle boundaries. Strictly excludes all
/// pure audiovisual <see cref="BattlePresentationEvent"/> payloads and runtime-only handles so
/// <see cref="BattleEventMode.Full"/>, <see cref="BattleEventMode.LogicOnly"/>, and
/// <see cref="BattleReplayPlayer"/> produce 100% byte-identical 64-character lowercase hex digests.
/// </summary>
public static class BattleLogicChecksum
{
    public const string FormatVersion = "PAL.BATTLE.CHECKSUM.V1";

    private const int NullStringSentinel = -1;

    /// <summary>
    /// Computes the canonical SHA-256 logic checksum for the current authoritative state of
    /// <paramref name="session"/> plus the slice of <see cref="BattleLogicEvent"/> records starting
    /// at <paramref name="logicEventStartIndex"/>.
    /// </summary>
    public static BattleRoundChecksum Compute(
        BattleSession session,
        BattleChecksumBoundaryKind boundaryKind,
        int logicEventStartIndex = 0)
    {
        ArgumentNullException.ThrowIfNull(session);
        if (!Enum.IsDefined(boundaryKind))
        {
            throw new ArgumentOutOfRangeException(nameof(boundaryKind), boundaryKind, "Invalid BattleChecksumBoundaryKind.");
        }

        IReadOnlyList<BattleLogicEvent> allLogicEvents = session.LogicEvents;
        if (logicEventStartIndex < 0 || logicEventStartIndex > allLogicEvents.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(logicEventStartIndex),
                logicEventStartIndex,
                $"logicEventStartIndex must be in [0, {allLogicEvents.Count}].");
        }

        var buffer = new ArrayBufferWriter<byte>(4096);
        var writer = new CanonicalBinaryWriter(buffer);

        // 1. Canonical header & session scalar state
        writer.WriteString(FormatVersion);
        writer.WriteInt32((int)boundaryKind);
        writer.WriteInt32(session.CurrentRound);
        writer.WriteInt32(session.CurrentWaveIndex);
        writer.WriteInt32((int)session.Phase);
        writer.WriteInt32((int)session.Outcome);
        writer.WriteString(session.Setup.Encounter?.EncounterId);
        writer.WriteUInt64(session.Setup.BattleSeed);
        writer.WriteUInt64(session.RandomState);

        // 2. Battlefield rule tags (Ordinal ascending)
        string[] ruleTags = session.BattlefieldRuleTags.Count == 0
            ? []
            : session.BattlefieldRuleTags.ToArray();
        Array.Sort(ruleTags, StringComparer.Ordinal);
        writer.WriteStringList(ruleTags);

        // 3. All combatants (alive + defeated, party + enemy) sorted strictly by UnitId Ordinal ascending
        IReadOnlyList<BattleUnitSnapshot> rawUnits = session.GetAllUnits();
        var sortedUnits = new BattleUnitSnapshot[rawUnits.Count];
        for (int i = 0; i < rawUnits.Count; i++)
        {
            sortedUnits[i] = rawUnits[i];
        }

        Array.Sort(sortedUnits, static (left, right) => StringComparer.Ordinal.Compare(left.UnitId, right.UnitId));
        writer.WriteInt32(sortedUnits.Length);
        for (int i = 0; i < sortedUnits.Length; i++)
        {
            WriteUnit(ref writer, sortedUnits[i]);
        }

        // 4. Battle item remaining stocks (sorted by ItemId Ordinal ascending)
        IReadOnlyList<BattleItemStockState> rawItems = session.GetItemStockStates();
        var sortedItems = new BattleItemStockState[rawItems.Count];
        for (int i = 0; i < rawItems.Count; i++)
        {
            sortedItems[i] = rawItems[i];
        }

        Array.Sort(sortedItems, static (left, right) => StringComparer.Ordinal.Compare(left.ItemId, right.ItemId));
        writer.WriteInt32(sortedItems.Length);
        for (int i = 0; i < sortedItems.Length; i++)
        {
            BattleItemStockState item = sortedItems[i];
            writer.WriteString(item.ItemId);
            writer.WriteInt32(item.RemainingCount);
            writer.WriteBool(item.IsBattleUsable);
            writer.WriteString(item.UseEffectId);
        }

        // 5. Consumed EncounterDirector Once rule IDs (already Ordinal sorted)
        IReadOnlyList<string> consumedOnce = session.ConsumedDirectorOnceRuleIds;
        writer.WriteStringList(consumedOnce);

        // 6. Active bonus loot pool & director bonus item grants
        writer.WriteString(session.ActiveBonusLootPool?.LootPoolId);
        IReadOnlyDictionary<string, int> bonusItems = session.BonusItemsGranted;
        if (bonusItems.Count == 0)
        {
            writer.WriteInt32(0);
        }
        else
        {
            string[] bonusKeys = new string[bonusItems.Count];
            int idx = 0;
            foreach (string key in bonusItems.Keys)
            {
                bonusKeys[idx++] = key;
            }

            Array.Sort(bonusKeys, StringComparer.Ordinal);
            writer.WriteInt32(bonusKeys.Length);
            for (int i = 0; i < bonusKeys.Length; i++)
            {
                writer.WriteString(bonusKeys[i]);
                writer.WriteInt32(bonusItems[bonusKeys[i]]);
            }
        }

        // 7. Settled OutcomeSnapshot at BattleEnd boundary
        BattleOutcomeSnapshot? outcomeSnapshot = boundaryKind == BattleChecksumBoundaryKind.BattleEnd
            ? session.OutcomeSnapshot
            : null;
        writer.WriteBool(outcomeSnapshot is not null);
        if (outcomeSnapshot is not null)
        {
            writer.WriteInt32((int)outcomeSnapshot.Outcome);
            writer.WriteInt32(outcomeSnapshot.TotalRounds);
            writer.WriteInt32(outcomeSnapshot.FinalWaveIndex);
            writer.WriteUInt64(outcomeSnapshot.FinalRandomState);
            writer.WriteInt32(outcomeSnapshot.ExpReward);
            writer.WriteInt32(outcomeSnapshot.GoldReward);
            writer.WriteString(outcomeSnapshot.TerminationReason);
            writer.WriteInt32(outcomeSnapshot.LootDrops.Count);
            for (int i = 0; i < outcomeSnapshot.LootDrops.Count; i++)
            {
                writer.WriteString(outcomeSnapshot.LootDrops[i].ItemId);
                writer.WriteInt32(outcomeSnapshot.LootDrops[i].Quantity);
            }
        }

        // 8. Authoritative BattleLogicEvents for this round / terminal segment (strictly excluding presentation events)
        int eventCount = allLogicEvents.Count - logicEventStartIndex;
        writer.WriteInt32(eventCount);
        for (int i = logicEventStartIndex; i < allLogicEvents.Count; i++)
        {
            WriteLogicEvent(ref writer, allLogicEvents[i]);
        }

        byte[] digest = SHA256.HashData(buffer.WrittenSpan);
        string hex = Convert.ToHexStringLower(digest);
        return new BattleRoundChecksum(
            session.CurrentRound,
            boundaryKind,
            session.CurrentWaveIndex,
            eventCount,
            hex);
    }

    private static void WriteUnit(ref CanonicalBinaryWriter writer, BattleUnitSnapshot unit)
    {
        writer.WriteString(unit.UnitId);
        writer.WriteInt32((int)unit.Team);
        writer.WriteInt32(unit.FormationSlot);
        writer.WriteString(unit.EnemyId);
        writer.WriteInt32(unit.EffectiveLevel);
        writer.WriteString(unit.ActiveAiPolicyId);
        writer.WriteBool(unit.IsAlive);

        // 15 canonical battle attributes in fixed order
        writer.WriteInt32(unit.CurrentHp);
        writer.WriteInt32(unit.MaxHp);
        writer.WriteInt32(unit.CurrentMp);
        writer.WriteInt32(unit.MaxMp);
        writer.WriteInt32(unit.Atk);
        writer.WriteInt32(unit.Mag);
        writer.WriteInt32(unit.Def);
        writer.WriteInt32(unit.Spd);
        writer.WriteInt32(unit.Flee);
        writer.WriteInt32(unit.ResWind);
        writer.WriteInt32(unit.ResThunder);
        writer.WriteInt32(unit.ResWater);
        writer.WriteInt32(unit.ResFire);
        writer.WriteInt32(unit.ResEarth);
        writer.WriteInt32(unit.ResPoison);

        // Active tags (already Ordinal sorted on BattleUnitSnapshot, re-sorted defensively if needed)
        writer.WriteStringList(unit.ActiveTags);

        // Active GAS effects sorted by deterministic semantic fields (strictly independent of memory GrantHandle)
        IReadOnlyList<ActiveEffectInstance> rawEffects = unit.ActiveEffects;
        if (rawEffects.Count == 0)
        {
            writer.WriteInt32(0);
            return;
        }

        var sortedEffects = new ActiveEffectInstance[rawEffects.Count];
        for (int i = 0; i < rawEffects.Count; i++)
        {
            sortedEffects[i] = rawEffects[i];
        }

        Array.Sort(sortedEffects, CompareActiveEffects);
        writer.WriteInt32(sortedEffects.Length);
        for (int i = 0; i < sortedEffects.Length; i++)
        {
            ActiveEffectInstance eff = sortedEffects[i];
            writer.WriteString(eff.EffectId);
            writer.WriteString(eff.Source.Category);
            writer.WriteString(eff.Source.Id);
            writer.WriteBool(eff.IsEffective);
            writer.WriteBool(eff.IsInfinite);
            writer.WriteNullableInt32(eff.RemainingSteps);
            writer.WriteNullableInt32(eff.PeriodSteps);
            writer.WriteInt32(eff.PeriodElapsedSteps);

            writer.WriteInt32(eff.ResolvedModifiers.Count);
            for (int m = 0; m < eff.ResolvedModifiers.Count; m++)
            {
                AttributeModifier mod = eff.ResolvedModifiers[m];
                writer.WriteString(mod.AttributeId);
                writer.WriteInt32((int)mod.Operation);
                writer.WriteCanonicalDouble(mod.Magnitude);
                writer.WriteInt32(mod.Priority);
            }

            writer.WriteInt32(eff.ResolvedPeriodicChanges.Count);
            for (int p = 0; p < eff.ResolvedPeriodicChanges.Count; p++)
            {
                ResolvedBaseValueChange change = eff.ResolvedPeriodicChanges[p];
                writer.WriteString(change.AttributeId);
                writer.WriteInt32((int)change.Operation);
                writer.WriteCanonicalDouble(change.Magnitude);
            }
        }
    }

    internal static int CompareActiveEffects(ActiveEffectInstance left, ActiveEffectInstance right)
    {
        int cmp = StringComparer.Ordinal.Compare(left.EffectId, right.EffectId);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = StringComparer.Ordinal.Compare(left.Source.Category, right.Source.Category);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = StringComparer.Ordinal.Compare(left.Source.Id, right.Source.Id);
        if (cmp != 0)
        {
            return cmp;
        }

        // Effective instances before suppressed instances
        cmp = right.IsEffective.CompareTo(left.IsEffective);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = left.IsInfinite.CompareTo(right.IsInfinite);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = (left.RemainingSteps ?? -1).CompareTo(right.RemainingSteps ?? -1);
        if (cmp != 0)
        {
            return cmp;
        }

        cmp = (left.PeriodSteps ?? -1).CompareTo(right.PeriodSteps ?? -1);
        if (cmp != 0)
        {
            return cmp;
        }

        return left.PeriodElapsedSteps.CompareTo(right.PeriodElapsedSteps);
    }

    private static void WriteLogicEvent(ref CanonicalBinaryWriter writer, BattleLogicEvent evt)
    {
        writer.WriteInt32(evt.SequenceNumber);
        writer.WriteInt32(evt.RoundNumber);
        writer.WriteInt32(evt.WaveIndex);

        switch (evt)
        {
            case BattleStartedEvent e:
                writer.WriteInt32(1);
                writer.WriteUInt64(e.BattleSeed);
                writer.WriteString(e.EncounterId);
                break;

            case WaveSpawnedEvent e:
                writer.WriteInt32(2);
                writer.WriteStringList(e.SpawnedUnitIds);
                break;

            case RoundStartedEvent:
                writer.WriteInt32(3);
                break;

            case ActionStartedEvent e:
                writer.WriteInt32(4);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                WriteCommand(ref writer, e.Command);
                writer.WriteBool(e.IsExtraAction);
                writer.WriteString(e.SourceReason);
                break;

            case ActionSkippedEvent e:
                writer.WriteInt32(5);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.Reason);
                WriteCommand(ref writer, e.Command);
                break;

            case ActionCompletedEvent e:
                writer.WriteInt32(6);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                WriteCommand(ref writer, e.Command);
                break;

            case TargetRetargetedEvent e:
                writer.WriteInt32(7);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteStringList(e.OriginalTargetUnitIds);
                writer.WriteStringList(e.ResolvedTargetUnitIds);
                writer.WriteBool(e.WasExternalDecision);
                break;

            case WaitingForExternalDecisionEvent e:
                writer.WriteInt32(8);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                WriteCommand(ref writer, e.OriginalCommand);
                writer.WriteStringList(e.ValidTargetUnitIds);
                break;

            case DamageResolvedEvent e:
                writer.WriteInt32(9);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.TargetUnitId);
                writer.WriteString(e.SourceId);
                WriteDamageBreakdown(ref writer, e.Breakdown);
                writer.WriteInt32(e.TargetHpBefore);
                writer.WriteInt32(e.TargetHpAfter);
                break;

            case HealResolvedEvent e:
                writer.WriteInt32(10);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.TargetUnitId);
                writer.WriteString(e.SourceId);
                writer.WriteInt32(e.RawHealAmount);
                writer.WriteInt32(e.ActualHealAmount);
                writer.WriteInt32(e.TargetHpBefore);
                writer.WriteInt32(e.TargetHpAfter);
                break;

            case ItemConsumedEvent e:
                writer.WriteInt32(11);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.ItemId);
                writer.WriteString(e.TargetUnitId);
                writer.WriteInt32(e.RemainingCount);
                break;

            case DefendAppliedEvent e:
                writer.WriteInt32(12);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.EffectId);
                writer.WriteInt32(e.DurationSteps);
                break;

            case EscapeAttemptedEvent e:
                writer.WriteInt32(13);
                writer.WriteInt32(e.SlotId);
                writer.WriteString(e.ActorUnitId);
                writer.WriteBool(e.Succeeded);
                writer.WriteInt32(e.ChanceBps);
                writer.WriteInt32(e.RollBps);
                writer.WriteString(e.FailureReason);
                break;

            case ExtraActionScheduledEvent e:
                writer.WriteInt32(14);
                writer.WriteInt32(e.InsertedSlotId);
                writer.WriteString(e.ActorUnitId);
                WriteCommand(ref writer, e.Command);
                writer.WriteString(e.SourceReason);
                writer.WriteInt32(e.ActorExtraActionCountInRound);
                break;

            case ActionCapReachedEvent e:
                writer.WriteInt32(15);
                writer.WriteString(e.ActorUnitId);
                writer.WriteString(e.CapKind);
                writer.WriteInt32(e.Limit);
                writer.WriteString(e.SourceReason);
                break;

            case UnitDefeatedEvent e:
                writer.WriteInt32(16);
                writer.WriteString(e.UnitId);
                writer.WriteInt32((int)e.Team);
                writer.WriteString(e.DefeatedByUnitId);
                writer.WriteInt32(e.CancelledPendingSlotCount);
                break;

            case GasSteppedEvent e:
                writer.WriteInt32(17);
                writer.WriteInt32(e.StepsAdvanced);
                writer.WriteInt32(e.UnitsStepped);
                writer.WriteInt32(e.TotalPeriodicExecutions);
                writer.WriteInt32(e.TotalExpiredEffects);
                break;

            case RoundCompletedEvent:
                writer.WriteInt32(18);
                break;

            case BattleEndedEvent e:
                writer.WriteInt32(19);
                writer.WriteInt32((int)e.Outcome);
                writer.WriteInt32(e.TotalRounds);
                writer.WriteString(e.Reason);
                break;

            case DirectorRuleTriggeredEvent e:
                writer.WriteInt32(20);
                writer.WriteString(e.RuleId);
                writer.WriteString(e.HookName);
                writer.WriteBool(e.WasOnce);
                break;

            case DirectorDiagnosticEvent e:
                writer.WriteInt32(21);
                writer.WriteString(e.Code);
                writer.WriteString(e.Detail);
                break;

            case ReinforcementSpawnedEvent e:
                writer.WriteInt32(22);
                writer.WriteString(e.RuleId);
                writer.WriteString(e.UnitId);
                writer.WriteString(e.EnemyId);
                writer.WriteInt32(e.PreferredFormationSlot);
                writer.WriteInt32(e.ResolvedFormationSlot);
                break;

            default:
                throw new NotSupportedException(
                    $"Unhandled BattleLogicEvent subtype '{evt.GetType().FullName}' in BattleLogicChecksum.");
        }
    }

    private static void WriteCommand(ref CanonicalBinaryWriter writer, BattleCommand? command)
    {
        writer.WriteBool(command is not null);
        if (command is null)
        {
            return;
        }

        writer.WriteString(command.ActorUnitId);
        writer.WriteInt32((int)command.Kind);
        writer.WriteString(command.AbilityId);
        writer.WriteString(command.ItemId);
        writer.WriteStringList(command.TargetUnitIds);
    }

    private static void WriteDamageBreakdown(ref CanonicalBinaryWriter writer, DamageBreakdown b)
    {
        writer.WriteInt32((int)b.DamageKind);
        writer.WriteInt32((int)b.Element);
        writer.WriteInt32(b.AttackerPower);
        writer.WriteInt32(b.SkillBasePower);
        writer.WriteInt32(b.DefenderDefense);
        writer.WriteInt32(b.BaseDamage);
        writer.WriteInt32(b.HitChanceBps);
        writer.WriteInt32(b.HitRollBps);
        writer.WriteBool(b.IsHit);
        writer.WriteInt32(b.CritChanceBps);
        writer.WriteInt32(b.CritRollBps);
        writer.WriteBool(b.IsCritical);
        writer.WriteInt32(b.CritMultiplierBps);
        writer.WriteInt32(b.VarianceBps);
        writer.WriteInt32(b.AttributeResistancePercent);
        writer.WriteInt32(b.AttributeResistanceMultiplierBps);
        writer.WriteInt32(b.TagElementOverrideBps);
        writer.WriteInt32(b.CombinedElementMultiplierBps);
        writer.WriteBool(b.IsImmune);
        writer.WriteBool(b.TargetWasDefending);
        writer.WriteInt32(b.DefendMultiplierBps);
        writer.WriteInt32(b.FinalDamage);
    }

    private ref struct CanonicalBinaryWriter
    {
        private readonly ArrayBufferWriter<byte> _buffer;

        public CanonicalBinaryWriter(ArrayBufferWriter<byte> buffer)
        {
            _buffer = buffer;
        }

        public void WriteBool(bool value)
        {
            Span<byte> span = _buffer.GetSpan(1);
            span[0] = value ? (byte)1 : (byte)0;
            _buffer.Advance(1);
        }

        public void WriteInt32(int value)
        {
            Span<byte> span = _buffer.GetSpan(4);
            BinaryPrimitives.WriteInt32LittleEndian(span, value);
            _buffer.Advance(4);
        }

        public void WriteNullableInt32(int? value)
        {
            WriteBool(value.HasValue);
            if (value.HasValue)
            {
                WriteInt32(value.Value);
            }
        }

        public void WriteInt64(long value)
        {
            Span<byte> span = _buffer.GetSpan(8);
            BinaryPrimitives.WriteInt64LittleEndian(span, value);
            _buffer.Advance(8);
        }

        public void WriteUInt64(ulong value)
        {
            Span<byte> span = _buffer.GetSpan(8);
            BinaryPrimitives.WriteUInt64LittleEndian(span, value);
            _buffer.Advance(8);
        }

        public void WriteCanonicalDouble(double value)
        {
            // Normalize -0.0 to +0.0 and NaN to a single canonical bit pattern for bitwise determinism.
            long bits = double.IsNaN(value)
                ? BitConverter.DoubleToInt64Bits(double.NaN)
                : value == 0.0
                    ? 0L
                    : BitConverter.DoubleToInt64Bits(value);
            WriteInt64(bits);
        }

        public void WriteString(string? value)
        {
            if (value is null)
            {
                WriteInt32(NullStringSentinel);
                return;
            }

            int byteCount = Encoding.UTF8.GetByteCount(value);
            WriteInt32(byteCount);
            if (byteCount == 0)
            {
                return;
            }

            Span<byte> span = _buffer.GetSpan(byteCount);
            Encoding.UTF8.GetBytes(value, span);
            _buffer.Advance(byteCount);
        }

        public void WriteStringList(IReadOnlyList<string> values)
        {
            WriteInt32(values.Count);
            for (int i = 0; i < values.Count; i++)
            {
                WriteString(values[i]);
            }
        }
    }
}
