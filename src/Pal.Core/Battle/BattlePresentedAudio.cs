namespace Pal.Core.Battle;

/// <summary>One battle script audio world effect that a live host actually presented.</summary>
public sealed record BattlePresentedAudioEffect(int WorldEffectSequence, int ScriptAddress, string Op, string CommandJson);

/// <summary>Request-scoped receipt of script audio effects actually presented during one battle.
/// Survives <see cref="BattleSession"/> ACK/choice replay because it identifies each effect by deterministic
/// <see cref="BattleWorldEffect"/> identity rather than transient <see cref="BattleEvent"/> object references.</summary>
public sealed class BattlePresentedAudio
{
    private readonly Dictionary<int, BattlePresentedAudioEffect> effectsBySequence = new();

    public Guid RequestId { get; }

    public IReadOnlyCollection<BattlePresentedAudioEffect> Effects => effectsBySequence.Values;

    public BattlePresentedAudio(Guid requestId)
    {
        if (requestId == Guid.Empty)
            throw new ArgumentException("Battle presented audio receipt requires a non-empty request ID.", nameof(requestId));
        RequestId = requestId;
    }

    /// <summary>Records one script audio effect that the host actually presented from a <see cref="BattleEvent"/>.</summary>
    public bool RecordPresented(BattleEvent battleEvent)
    {
        ArgumentNullException.ThrowIfNull(battleEvent);
        if (battleEvent.Script is not { Audio: not null } script)
            return false;
        // BattleExecution emits SetupInstructionObserved before BattleScriptState.TryExecute appends
        // this command's BattleWorldEffect, so this effect's deterministic 1-based sequence is Count + 1.
        int worldEffectSequence = battleEvent.State.WorldEffects.Count + 1;
        effectsBySequence[worldEffectSequence] = new BattlePresentedAudioEffect(
            worldEffectSequence,
            script.ScriptAddress,
            script.Op,
            script.CommandJson);
        return true;
    }

    /// <summary>True when this receipt matches the exact settled <see cref="BattleWorldEffect"/> for this request.</summary>
    internal bool Matches(Guid requestId, BattleWorldEffect effect) =>
        RequestId == requestId
        && effectsBySequence.TryGetValue(effect.Sequence, out var presented)
        && presented.ScriptAddress == effect.ScriptAddress
        && presented.Op == effect.Op
        && presented.CommandJson == effect.CommandJson;
}
