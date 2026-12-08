using Pal.Core.Battle;
using Pal.Core.State;

namespace Pal.Core.Events;

public sealed partial class DynamicEventWorld
{
    internal BattlePaletteState CaptureBattlePalette() => new(PaletteId, NightPalette, NeedToFadeIn,
        paletteApplyRevision, PendingPaletteApply);
    internal ScreenScriptFacts CaptureBattleScreen() => new()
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
    private void RestoreBattleScreen(ScreenScriptFacts facts)
    {
        RestoreScreenAnimation(facts.Animation);
        ScreenAnimationRevision = facts.AnimationRevision;
        HasScreenBackup = facts.HasBackup; ScreenBackupRevision = facts.BackupRevision;
        ScreenRestoreRevision = facts.RestoreRevision; ScreenRefreshRevision = facts.RefreshRevision;
        ScreenClearRevision = facts.ClearRevision; screenBufferRevision = facts.BufferRevision;
        screenBufferOperations.Clear(); screenBufferOperations.AddRange(facts.BufferOperations);
        LastFadeToRedSpec = facts.LastFadeToRed;
    }
    // Only the trigger owning the real session result calls this commit; no script executes here.
    internal void ApplyBattleResult(BattleResult result, TriggerEventCollection scripts, bool notify)
    {
        bool previous = applyingBattleResult;
        applyingBattleResult = true;
        try { ApplyBattleResultValues(result, scripts); }
        finally { applyingBattleResult = previous; }
        if (notify) PublishWorldChanged();
    }

    private void ApplyBattleResultValues(BattleResult result, TriggerEventCollection scripts)
    {
        var state = result.State;
        var snapshot = state.Script;
        if (snapshot.Objects.Any(row => !objectById.ContainsKey(row.Id))
            || snapshot.PartyTrail.Count != partyTrail.Length
            || snapshot.SceneMaps.Count != scenes.Count || snapshot.SceneMaps.Any(row => !scenes.ContainsKey(row.SceneId))
            || snapshot.ActiveObjectIds.Any(id => !objectById.ContainsKey(id)))
            throw new InvalidDataException("Battle result does not match the captured world objects or party trail.");
        foreach (var row in snapshot.Objects)
        {
            var target = objectById[row.Id];
            target.X = row.X; target.Y = row.Y; target.Layer = row.Layer; target.Direction = row.Direction;
            target.CurrentFrame = row.CurrentFrame; target.State = row.State; target.VanishTime = row.VanishTime;
            target.TriggerMode = row.TriggerMode; target.TriggerEntry = row.TriggerEntry; target.AutoEntry = row.AutoEntry;
            target.AutoIdleCount = row.AutoIdleCount; target.TriggerIdleCount = row.TriggerIdleCount;
        }
        foreach (var row in snapshot.SceneScripts)
        {
            sceneScripts[row.SceneId] = Tuple.Create(row.OnEnter, row.OnTeleport);
            if (scenes.TryGetValue(row.SceneId, out var scene)) { scene.OnEnter = row.OnEnter; scene.OnTeleport = row.OnTeleport; }
        }
        foreach (var row in snapshot.SceneMaps) scenes[row.SceneId].MapId = row.MapId;
        SceneId = snapshot.LoadedSceneId;
        PendingSceneChange = snapshot.SceneChange;
        PendingMapReload = snapshot.MapReload;
        EnteringScene = snapshot.EnteringScene;
        activeObjects = Array.AsReadOnly(snapshot.ActiveObjectIds.Select(id => objectById[id]).ToArray());
        playerSpriteNumbers.Clear();
        foreach (var row in snapshot.PlayerSprites) playerSpriteNumbers[row.RoleId] = row.SpriteNum;
        PendingPlayerSpriteReload = snapshot.PendingPlayerSpriteReload;
        PartyCompositionVersion = snapshot.PartyCompositionVersion;
        Audio.RestoreScriptState(snapshot.Audio);
        LastStopMusicRequest = snapshot.LastStopMusic;
        LastCdMusicRequest = snapshot.LastCdMusic;
        soundRequests.Clear();
        soundRequests.AddRange(snapshot.SoundRequests);
        PaletteId = snapshot.Palette.PaletteId;
        NightPalette = snapshot.Palette.NightPalette;
        NeedToFadeIn = snapshot.Palette.NeedToFadeIn;
        paletteApplyRevision = snapshot.Palette.ApplyRevision;
        PendingPaletteApply = snapshot.Palette.PendingApply;
        RestoreBattleScreen(snapshot.Screen);
        objectScripts.Clear();
        foreach (var row in state.ObjectScripts) objectScripts.Add((row.ObjectId, row.SlotIndex), row.Entry);
        CollectValue = snapshot.CollectValue; AutoBattle = snapshot.AutoBattle;
        Battlefield = snapshot.Battlefield; CurrentPlayingRng = snapshot.CurrentPlayingRng;
        FrameNumber = snapshot.FrameNumber;
        ChaseRange = snapshot.ChaseRange; ChaseSpeedChangeCycles = snapshot.ChaseSpeedChangeCycles;
        PartyRoles = Array.AsReadOnly(state.PartyRoleIds.ToArray());
        Leader = Leader with { X = unchecked((short)snapshot.LeaderX), Y = unchecked((short)snapshot.LeaderY), Direction = snapshot.LeaderDirection,
            Layer = unchecked((ushort)snapshot.LeaderLayer), StepPhase = snapshot.LeaderStepPhase };
        PartyOffsetX = snapshot.PartyOffsetX; PartyOffsetY = snapshot.PartyOffsetY;
        for (int i = 0; i < partyTrail.Length; i++) partyTrail[i] = snapshot.PartyTrail[i];
        Followers = Array.AsReadOnly(snapshot.Followers.ToArray());
        partyMemberPoses.Clear();
        partyMemberPoses.AddRange(snapshot.PartyMemberPoses);
        IsPartyWalking = snapshot.IsPartyWalking;
    }
}
