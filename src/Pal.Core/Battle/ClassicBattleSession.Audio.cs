using Pal.Core.Audio;

namespace Pal.Core.Battle;

public sealed partial class ClassicBattleSession
{
    private readonly List<BattleSfxEvent> sfxEvents = new();
    private AudioStateMachine? attachedAudio;

    /// <summary>Queued implicit battle SFX events not yet drained by the host.</summary>
    public IReadOnlyList<BattleSfxEvent> PendingSfxEvents => sfxEvents.AsReadOnly();

    /// <summary>Attaches an <see cref="AudioStateMachine"/> to receive emitted battle SFX events.</summary>
    public void AttachAudio(AudioStateMachine? audio) => attachedAudio = audio;

    /// <summary>Drains all queued implicit battle SFX events in FIFO order.</summary>
    public IReadOnlyList<BattleSfxEvent> DrainSfxEvents()
    {
        if (sfxEvents.Count == 0)
            return [];

        var copy = sfxEvents.ToArray();
        sfxEvents.Clear();
        return copy;
    }

    /// <summary>Projects a battle SFX event into PendingSfxEvents and forwards playable IDs to attached AudioStateMachine.</summary>
    public void EmitBattleSfx(BattleSfxKind kind, int soundId, int actorIndex = -1, int targetIndex = -1)
    {
        int normalized = soundId == int.MinValue ? 0 : Math.Abs(soundId);
        var evt = new BattleSfxEvent(kind, normalized, actorIndex, targetIndex);
        sfxEvents.Add(evt);

        // WIN95 semantics: soundId == 0 is only played explicitly for EnemiesCleared (fight.c:1122);
        // optional table-driven sound fields with 0 are silent in WIN95.
        bool shouldForward = normalized > 0 || kind == BattleSfxKind.EnemiesCleared;
        if (shouldForward)
            attachedAudio?.PlaySound(normalized, AudioSoundSource.Battle, kind.ToString());
    }

    /// <summary>Battle menu cursor movement SFX hook (exploration menu stays silent per original).</summary>
    public void NotifyMenuMove(int soundId = 0) => EmitBattleSfx(BattleSfxKind.MenuMove, soundId);

    /// <summary>uibattle.c:618 player ready chime (sound 78).</summary>
    public void NotifyPlayerReady(int partyIndex) =>
        EmitBattleSfx(BattleSfxKind.BattleUiReady, BattleSfxIds.BattleUiReady, actorIndex: partyIndex);

    /// <summary>fight.c:2377/2392/2501/2671/2713/2929/3114/4351 player magic cast + optional magic effect sound.</summary>
    public void NotifyPlayerMagicCast(int partyIndex, int magicSoundId = 0, int targetIndex = -1)
    {
        int castSound = partyIndex >= 0 && partyIndex < players.Length ? players[partyIndex].MagicSound : 0;
        EmitBattleSfx(BattleSfxKind.PlayerMagicCast, castSound, actorIndex: partyIndex, targetIndex: targetIndex);
        if (magicSoundId != 0)
            EmitBattleSfx(BattleSfxKind.MagicEffect, magicSoundId, actorIndex: partyIndex, targetIndex: targetIndex);
    }

    /// <summary>fight.c:2300 cooperative magic cast (sound 28) + optional magic effect sound.</summary>
    public void NotifyCooperativeMagic(int partyIndex, int magicSoundId = 0)
    {
        EmitBattleSfx(BattleSfxKind.CooperativeMagic, BattleSfxIds.CooperativeMagic, actorIndex: partyIndex);
        if (magicSoundId != 0)
            EmitBattleSfx(BattleSfxKind.MagicEffect, magicSoundId, actorIndex: partyIndex);
    }

    /// <summary>fight.c:4695/4932 enemy magic cast + optional magic effect sound.</summary>
    public void NotifyEnemyMagicCast(int enemySlot, int magicSoundId = 0, int targetIndex = -1)
    {
        int castSound = enemySlot >= 0 && enemySlot < enemyCount ? enemies[enemySlot].MagicSound : 0;
        EmitBattleSfx(BattleSfxKind.EnemyMagicCast, castSound, actorIndex: enemySlot, targetIndex: targetIndex);
        if (magicSoundId != 0)
            EmitBattleSfx(BattleSfxKind.MagicEffect, magicSoundId, actorIndex: enemySlot, targetIndex: targetIndex);
    }

    /// <summary>fight.c:3875 gather / throw power (sound 29).</summary>
    public void NotifyGatherPower(int partyIndex) =>
        EmitBattleSfx(BattleSfxKind.GatherPower, BattleSfxIds.GatherPower, actorIndex: partyIndex);

    /// <summary>Emits a poison-tick / poison-inflicted SFX event.</summary>
    public void NotifyPoisonApplied(int targetIndex, int soundId = 0) =>
        EmitBattleSfx(BattleSfxKind.PoisonTick, soundId, targetIndex: targetIndex);
}
