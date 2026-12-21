using Pal.Core.Battle;
using Pal.Core.State;

namespace Pal.Core.Events;

public sealed partial class DynamicEventWorld
{
    public ScreenScriptFacts CaptureBattleScreen() => new()
    {
        Animation = CaptureScreenAnimation(), AnimationRevision = ScreenAnimationRevision, HasBackup = HasScreenBackup,
        BackupRevision = ScreenBackupRevision, RestoreRevision = ScreenRestoreRevision,
        RefreshRevision = ScreenRefreshRevision, ClearRevision = ScreenClearRevision,
        BufferRevision = screenBufferRevision, BufferOperations = Array.AsReadOnly(screenBufferOperations.ToArray()),
        LastFadeToRed = LastFadeToRedSpec
    };

    private ScreenAnimationState CaptureScreenAnimation() => new(ShakeTime, ShakeLevel,
        ScreenWave, ScreenWaveProgression, ScreenWavePhase);

    private void RestoreScreenAnimation(ScreenAnimationState state)
    {
        ShakeTime = state.ShakeTime; ShakeLevel = state.ShakeLevel;
        ScreenWave = state.Wave; ScreenWaveProgression = state.WaveProgression; ScreenWavePhase = state.WavePhase;
    }

    // Only the trigger owning the real session result calls this commit; no script executes here.
    internal void ApplyBattleResult(BattleResult result, TriggerEventCollection scripts, bool notify,
        bool replayRngPixels = true, BattlePresentedAudio? presentedAudio = null, Guid battleRequestId = default)
    {
        bool previous = applyingBattleResult;
        applyingBattleResult = true;
        try { ApplyBattleResultValues(result, scripts, replayRngPixels, presentedAudio, battleRequestId); }
        finally { applyingBattleResult = previous; }
        EventsLog.BattleResultApplied(_logger, result.Outcome, SceneId, result.State.WorldEffects.Count);
        if (notify) PublishWorldChanged();
    }

    private void ApplyBattleResultValues(BattleResult result, TriggerEventCollection scripts, bool replayRngPixels,
        BattlePresentedAudio? presentedAudio, Guid battleRequestId)
    {
        var state = result.State;
        var snapshot = state.Script;

        // Upsert only battle-exported object scripts so unrelated world object scripts are preserved.
        foreach (var row in state.ObjectScripts)
            objectScripts[(row.ObjectId, row.SlotIndex)] = row.Entry;

        CollectValue = snapshot.CollectValue;
        AutoBattle = snapshot.AutoBattle;
        Battlefield = snapshot.Battlefield;
        PartyRoles = Array.AsReadOnly(state.PartyRoleIds.ToArray());

        if (state.ExternalConditions?.TriggerIdleCounts is { Count: > 0 } counters)
        {
            foreach (var counter in counters)
            {
                if (!objectById.TryGetValue(counter.ObjectId, out var obj))
                    throw new InvalidDataException($"Battle result references unknown event object {counter.ObjectId}.");
                obj.TriggerIdleCount = counter.Count;
            }
        }

        // Always commit the ordered buffer operations. A native handoff already includes
        // the results of private RNG backups/restores, unlike a Core-only execution.
        // Redraw is not one-shot. Each invocation already recorded its own dialogue mode,
        // including any PAL_EndDialog at a nested return, in the ordered script effects.
        using var redraws = state.ScriptEffects.Where(e => e.Op == "redraw").GetEnumerator();
        foreach (var effect in state.WorldEffects)
            ReplayWorldEffect(effect, scripts, redraws, replayRngPixels, presentedAudio, battleRequestId);
    }

    private void ReplayWorldEffect(BattleWorldEffect effect, TriggerEventCollection scripts,
        IEnumerator<BattleScriptEffect> redraws, bool replayRngPixels,
        BattlePresentedAudio? presentedAudio, Guid battleRequestId)
    {
        if (effect.ScriptAddress < 0 || effect.ScriptAddress >= scripts.InstructionCount)
            throw new InvalidDataException($"Battle world effect references out-of-range script address {effect.ScriptAddress}.");
        var cmd = scripts.CommandAt(effect.ScriptAddress);
        int caller = effect.Caller;
        int id = cmd.EventObjectId is 0 or 65535 ? caller : cmd.EventObjectId;
        switch (effect.Op)
        {
            case "setState":
                if (cmd.EventObjectId != 0) SetObjectState(id, cmd.State, cmd.Position);
                break;
            case "setStateRange":
                SetStateRange(cmd.EventObjectId, cmd.ToEventObjectId, cmd.State, cmd.Position);
                break;
            case "hide":
                HideObject(caller, cmd.Frames == 0 ? 800 : cmd.Frames);
                break;
            case "nullifyObject":
                NullifyObject(caller, cmd.Position);
                break;
            case "setAutoEntry":
                if (cmd.EventObjectId != 0) SetObjectEntry(id, cmd.Value, false, cmd.Position);
                break;
            case "setTriggerEntry":
                if (cmd.EventObjectId != 0) SetObjectEntry(id, cmd.Value, true, cmd.Position);
                break;
            case "setTriggerMode":
                if (cmd.EventObjectId != 0) SetTriggerMode(id, cmd.TriggerModeWord, cmd.Position);
                break;
            case "syncState":
                SyncState(caller, id, cmd.State, cmd.Position);
                break;
            case "setObjectPosition":
                SetObjectPosition(id, cmd.TileX, cmd.TileY, cmd.Position);
                break;
            case "setObjectPositionRelativeToParty":
                SetObjectPositionRelativeToParty(id, cmd.OffsetX, cmd.OffsetY, cmd.Position);
                break;
            case "setObjectGesture":
                SetGesture(caller, cmd.Frame);
                break;
            case "setObjectFacing":
                if (cmd.EventObjectId != 0) SetObjectFacing(id, cmd.Direction, cmd.Frame, cmd.Position);
                break;
            case "setObjectLayer":
                SetObjectLayer(id, cmd.State, cmd.Position);
                break;
            case "moveObject":
                MoveObject(id, cmd.OffsetX, cmd.OffsetY, cmd.Position);
                break;
            case "walkStep":
                WalkOneStep(caller, cmd.Direction, 2);
                break;
            case "face":
                SetFacing(caller, cmd.Direction, cmd.Frame);
                break;
            case "walkNpcStep":
                WalkNpcStep(id, cmd.OffsetX, cmd.OffsetY, cmd.Position);
                break;
            case "animateObject":
                AnimateObject(id);
                break;
            case "setParty":
                SetParty(cmd.Role0, cmd.Role1, cmd.Role2);
                break;
            case "setPartyPos":
                SetPartyPosition(cmd.TileX, cmd.TileY, cmd.Layer);
                break;
            case "setPartyFacing":
                SetPartyFacing(cmd.Direction, cmd.Frame, cmd.MemberIndex);
                break;
            case "moveParty":
                MoveParty(cmd.OffsetX, cmd.OffsetY, cmd.Layer);
                break;
            case "gatherParty":
                GatherParty();
                break;
            case "setFollower":
                SetFollowers(cmd.Role0, cmd.Role1);
                break;
            case "setPlayerSprite":
                SetPlayerSprite(cmd.Role0, cmd.Value, cmd.RunTriggers != 0);
                break;
            case "setSceneScripts":
                SetSceneScripts(cmd.SceneId, cmd.OnEnter, cmd.OnTeleport);
                break;
            case "changeScene":
                RequestSceneChange(cmd.SceneId);
                break;
            case "changeSceneMap":
                ChangeSceneMap(cmd.SceneId, cmd.Value);
                break;
            case "moveViewport":
                MoveViewport(cmd.OffsetX, cmd.OffsetY, cmd.Frames);
                break;
            case "pauseEnemyChasing":
                SetChaseSpeedChange(cmd.Frames, 0);
                break;
            case "speedUpEnemyChasing":
                SetChaseSpeedChange(cmd.Frames, 3);
                break;
            case "setObjectScript":
                // Final settled object-script values are already persisted in BattleStateSnapshot.ObjectScripts.
                break;
            case "setBattlefield":
                SetBattlefield(cmd.Frames);
                break;
            case "setMusic":
                if (presentedAudio?.Matches(battleRequestId, effect) == true)
                    Audio.RestoreScriptState(new(new TriggerMusicState(Math.Max(0, cmd.MusicId), cmd.MusicMode), Audio.BattleMusicId));
                else
                    Audio.ApplySetMusic(cmd.MusicId, cmd.MusicMode);
                break;
            case "setBattleMusic":
                SetBattleMusic(cmd.MusicId);
                break;
            case "playSound":
                RecordSound(cmd.Position, cmd.Value, dispatch: presentedAudio?.Matches(battleRequestId, effect) != true);
                break;
            case "stopMusic":
                RecordStopMusic(cmd.Position, cmd.Frames == 0 ? 2 : cmd.Frames * 3, cmd.Frames,
                    dispatch: presentedAudio?.Matches(battleRequestId, effect) != true);
                break;
            case "playCdMusic":
                RecordCdMusic(cmd.Position, cmd.Amount, cmd.MusicId,
                    dispatch: presentedAudio?.Matches(battleRequestId, effect) != true);
                break;
            case "shakeScreen":
                SetScreenShake(cmd.Frames, cmd.Value);
                break;
            case "waveScreen":
                SetScreenWave(cmd.Value, cmd.Amount);
                break;
            case "fadeToRed":
                RecordFadeToRed(remapCanvas: replayRngPixels);
                break;
            case "useDayPalette":
                SetNightPalette(false);
                break;
            case "useNightPalette":
                SetNightPalette(true);
                break;
            case "setPalette":
                SetPalette(cmd.Value);
                break;
            case "toggleDayNightPalette":
                SetNightPalette(!NightPalette);
                break;
            case "fadeOut":
                NeedToFadeIn = true;
                break;
            case "fadeIn":
            case "fadeScene":
            case "fadeToScene":
            case "colorFade":
                NeedToFadeIn = false;
                break;
            case "sceneFade":
                NeedToFadeIn = cmd.Amount < 0;
                break;
            case "redraw":
                if (!redraws.MoveNext() || redraws.Current.ScriptAddress != effect.ScriptAddress)
                    throw new InvalidDataException($"Missing battle redraw intent at {effect.ScriptAddress}.");
                if (redraws.Current.Visual?.Kind == BattleVisualIntentKind.RestoreRng)
                {
                    if (replayRngPixels) CutsceneCanvas.Restore();
                    RequestScreenRestore();
                }
                else if (NeedToFadeIn) NeedToFadeIn = false;
                break;
            case "setPlayingRng":
                CurrentPlayingRng = cmd.Value;
                break;
            case "playRng":
                NeedToFadeIn = false;
                break;
            case "backupScreen":
                RequestScreenBackup();
                break;
            case "restoreScreen":
                RequestScreenRestore();
                break;
            case "showFbp":
                RequestClearScreen();
                break;
            case "setDialog":
                if (cmd.StartsRngDialog)
                {
                    if (replayRngPixels) CutsceneCanvas.Backup();
                    RequestScreenBackup();
                }
                break;
            // Exploration-only multi-tick/chase opcodes: no-op on replay if emitted from battle.
            case "waitUpdate":
            case "walkTo":
            case "walkToSlow":
            case "walkToFast":
            case "walkToFastest":
            case "partyWalkToSlow":
            case "partyWalkTo":
            case "partyWalkToFast":
            case "rideEventObjectSlow":
            case "rideEventObject":
            case "rideEventObjectFast":
            case "chasePlayer":
                break;
            default:
                throw new InvalidDataException($"Unsupported battle world effect '{effect.Op}'.");
        }
    }
}
