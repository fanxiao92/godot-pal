using Pal.Core.Audio;
using Pal.Core.Events;
using Pal.Core.Save;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class AudioStateMachineTests
{
    [Fact]
    public void SetMusic_mode0_loops_immediately_and_mode1_plays_once_until_finished()
    {
        var audio = new AudioStateMachine();

        audio.ApplySetMusic(musicId: 12, mode: 0);
        var s1 = audio.GetSnapshot();
        Assert.Equal(12, s1.MusicId);
        Assert.True(s1.Loop);
        Assert.Equal(AudioFadePhase.Idle, s1.FadePhase);
        Assert.Equal(1.0, s1.CurrentGain, precision: 6);
        Assert.True(s1.IsPlaying);
        Assert.Equal(12, s1.PersistedMusicId);
        Assert.Equal(0, s1.PersistedMusicMode);

        // Same track with no pending switch updates loop flag without fading.
        audio.ApplySetMusic(musicId: 12, mode: 1);
        var s2 = audio.GetSnapshot();
        Assert.Equal(12, s2.MusicId);
        Assert.False(s2.Loop);
        Assert.Equal(AudioFadePhase.Idle, s2.FadePhase);
        Assert.Equal(1, s2.PersistedMusicMode);

        // Non-looping track finishes cleanly when notified.
        audio.NotifyTrackFinished();
        var s3 = audio.GetSnapshot();
        Assert.Equal(0, s3.MusicId);
        Assert.False(s3.IsPlaying);
        Assert.Equal(0.0, s3.CurrentGain, precision: 6);
    }

    [Fact]
    public void Non_looping_track_finishing_during_fade_out_starts_pending_track_with_its_fade_in()
    {
        var audio = new AudioStateMachine();
        audio.ApplySetMusic(12, 1);
        audio.ApplySetMusic(25, 3);
        audio.Advance(0.5);

        audio.NotifyTrackFinished();

        Assert.Equal(25, audio.MusicId);
        Assert.Null(audio.PendingMusicId);
        Assert.True(audio.Loop);
        Assert.Equal(AudioFadePhase.FadingIn, audio.FadePhase);
        audio.Advance(0.75);
        Assert.Equal(0.5, audio.EffectiveGain, precision: 6);
        audio.Advance(0.75);
        Assert.Equal(1.0, audio.EffectiveGain, precision: 6);
    }

    [Fact]
    public void SetMusic_mode3_fades_out_then_in_serially_over_3s_except_track9()
    {
        var audio = new AudioStateMachine();
        audio.ApplySetMusic(10, 0);

        // mode 3 & musicId != 9 -> 3.0s total (1.5s fade-out + 1.5s fade-in).
        audio.ApplySetMusic(25, 3);
        var start = audio.GetSnapshot();
        Assert.Equal(10, start.MusicId);
        Assert.Equal(25, start.PendingMusicId);
        Assert.Equal(AudioFadePhase.FadingOut, start.FadePhase);
        Assert.Equal(1.0, start.CurrentGain, precision: 6);

        // Halfway through fade-out (0.75s of 1.5s): still track 10 at gain 0.5.
        audio.Advance(0.75);
        var midOut = audio.GetSnapshot();
        Assert.Equal(10, midOut.MusicId);
        Assert.Equal(AudioFadePhase.FadingOut, midOut.FadePhase);
        Assert.Equal(0.5, midOut.CurrentGain, precision: 6);

        // Complete fade-out (another 0.75s -> 1.5s total): switches to track 25, enters FadingIn at gain 0.0.
        audio.Advance(0.75);
        var switchPoint = audio.GetSnapshot();
        Assert.Equal(25, switchPoint.MusicId);
        Assert.Null(switchPoint.PendingMusicId);
        Assert.True(switchPoint.Loop);
        Assert.Equal(AudioFadePhase.FadingIn, switchPoint.FadePhase);
        Assert.Equal(0.0, switchPoint.CurrentGain, precision: 6);

        // Halfway through fade-in (0.75s of 1.5s): track 25 at gain 0.5.
        audio.Advance(0.75);
        var midIn = audio.GetSnapshot();
        Assert.Equal(25, midIn.MusicId);
        Assert.Equal(AudioFadePhase.FadingIn, midIn.FadePhase);
        Assert.Equal(0.5, midIn.CurrentGain, precision: 6);

        // Complete fade-in (another 0.75s): Idle at gain 1.0.
        audio.Advance(0.75);
        var done = audio.GetSnapshot();
        Assert.Equal(25, done.MusicId);
        Assert.Equal(AudioFadePhase.Idle, done.FadePhase);
        Assert.Equal(1.0, done.CurrentGain, precision: 6);

        // Special case script.c:1647: mode == 3 && musicId == 9 cuts immediately with 0s fade.
        audio.ApplySetMusic(9, 3);
        var track9 = audio.GetSnapshot();
        Assert.Equal(9, track9.MusicId);
        Assert.Equal(AudioFadePhase.Idle, track9.FadePhase);
        Assert.Equal(1.0, track9.CurrentGain, precision: 6);
    }

    [Fact]
    public void Zero_second_switch_during_fade_out_replaces_target_without_cutting_the_current_track()
    {
        var audio = new AudioStateMachine();
        audio.ApplySetMusic(10, 0);
        audio.ApplySetMusic(25, 3);
        audio.Advance(0.75);

        audio.ApplySetMusic(12, 1);

        Assert.Equal(10, audio.MusicId);
        Assert.Equal(12, audio.PendingMusicId);
        Assert.Equal(AudioFadePhase.FadingOut, audio.FadePhase);
        Assert.Equal(0.5, audio.EffectiveGain, precision: 6);
        audio.Advance(0.75);
        Assert.Equal(12, audio.MusicId);
        Assert.Null(audio.PendingMusicId);
        Assert.False(audio.Loop);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);
        Assert.Equal(1.0, audio.EffectiveGain, precision: 6);
    }

    [Fact]
    public void StopMusic_fades_out_in_half_of_fade_seconds_and_clears_persisted_music()
    {
        var audio = new AudioStateMachine();
        audio.ApplySetMusic(14, 0);

        // fadeUnits == 0 -> flFadeTime = 2.0s -> fade-out half = 1.0s.
        audio.ApplyStopMusic(fadeUnits: 0);
        Assert.Equal(0, audio.PersistedMusic?.MusicId);
        Assert.Equal(AudioFadePhase.FadingOut, audio.FadePhase);

        audio.Advance(0.5);
        Assert.Equal(14, audio.MusicId);
        Assert.Equal(0.5, audio.CurrentGain, precision: 6);

        audio.Advance(0.5);
        Assert.Equal(0, audio.MusicId);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);
        Assert.Equal(0.0, audio.CurrentGain, precision: 6);

        // fadeUnits == 2 -> flFadeTime = 6.0s -> fade-out half = 3.0s.
        audio.ApplySetMusic(18, 0);
        audio.ApplyStopMusic(fadeUnits: 2);
        audio.Advance(1.5);
        Assert.Equal(18, audio.MusicId);
        Assert.Equal(0.5, audio.CurrentGain, precision: 6);
        audio.Advance(1.5);
        Assert.Equal(0, audio.MusicId);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0xFFFF)]
    public void PlayCdMusic_keep_current_word_preserves_active_track_or_uses_fallback(int word)
    {
        var audio = new AudioStateMachine(cdAvailable: true);
        audio.ApplyPlayCdMusic(word, fallbackMusicId: 22);
        Assert.Null(audio.CdTrack);
        Assert.Equal(22, audio.MusicId);

        audio.ApplyPlayCdMusic(4, fallbackMusicId: 22);
        audio.ApplyPlayCdMusic(word, fallbackMusicId: 19);
        Assert.Equal(4, audio.CdTrack);
        Assert.Equal(0, audio.MusicId);
        Assert.Equal(19, audio.PersistedMusic?.MusicId);
    }

    [Fact]
    public void PlayCdMusic_falls_back_to_rix_by_default_and_uses_cd_when_available()
    {
        var audio = new AudioStateMachine(); // CdAvailable defaults to false (98 柔情版)
        audio.ApplyPlayCdMusic(track: 4, fallbackMusicId: 22);

        var fallback = audio.GetSnapshot();
        Assert.Null(fallback.CdTrack);
        Assert.Equal(22, fallback.MusicId);
        Assert.True(fallback.Loop);
        Assert.Equal(22, fallback.PersistedMusicId);

        var cdAudio = new AudioStateMachine(cdAvailable: true);
        cdAudio.ApplyPlayCdMusic(track: 4, fallbackMusicId: 22);
        var cdSnap = cdAudio.GetSnapshot();
        Assert.Equal(4, cdSnap.CdTrack);
        Assert.Equal(0, cdSnap.MusicId);
        Assert.Equal(22, cdSnap.PersistedMusicId);
        Assert.True(cdSnap.IsPlaying);

        // Track 0 fails CD and falls back to RIX even when CD drive is available.
        cdAudio.ApplyPlayCdMusic(track: 0, fallbackMusicId: 19);
        var cdFallback = cdAudio.GetSnapshot();
        Assert.Null(cdFallback.CdTrack);
        Assert.Equal(19, cdFallback.MusicId);
    }

    [Fact]
    public void BattleMusic_sound_queue_and_mute_controls_behave_independently()
    {
        var audio = new AudioStateMachine();
        audio.ApplySetMusic(7, 0);
        audio.ApplySetBattleMusic(35);

        Assert.Equal(35, audio.BattleMusicId);
        Assert.Equal(7, audio.MusicId); // Does not interrupt world BGM.

        // Negative sound IDs normalize via abs(id).
        audio.PlaySound(-45, AudioSoundSource.Battle, "escape");
        audio.PlaySound(128, AudioSoundSource.Script, "0x0047");
        Assert.Equal(2, audio.PendingSounds.Count);

        var drained = audio.DrainSounds();
        Assert.Equal(2, drained.Count);
        Assert.Equal(45, drained[0].SoundId);
        Assert.Equal(AudioSoundSource.Battle, drained[0].Source);
        Assert.Equal(128, drained[1].SoundId);
        Assert.Empty(audio.PendingSounds);

        // Muting music zeros effective gain while retaining logical track; muting SFX suppresses enqueue.
        audio.SetMusicEnabled(false);
        Assert.Equal(0.0, audio.EffectiveGain, precision: 6);
        Assert.Equal(7, audio.MusicId);
        audio.SetMusicEnabled(true);
        Assert.Equal(1.0, audio.EffectiveGain, precision: 6);

        audio.SetSoundEnabled(false);
        audio.PlaySound(50, AudioSoundSource.Script);
        Assert.Empty(audio.PendingSounds);
    }

    [Fact]
    public void RestoreFromSave_loops_scene_music_without_rewriting_the_saved_one_shot_mode()
    {
        var audio = new AudioStateMachine();
        audio.RestoreFromSave(new PlayerSaveMusic(15, 1), battleMusicId: 33);
        audio.Advance(0.5);
        audio.NotifyTrackFinished();

        Assert.Equal(15, audio.MusicId);
        Assert.True(audio.Loop);
        Assert.Equal(1, audio.PersistedMusic?.Mode);
        Assert.Equal(33, audio.BattleMusicId);
    }

    [Fact]
    public void Lifecycle_bgm_contracts_cover_title_newgame_save_restore_scene_and_battle()
    {
        var audio = new AudioStateMachine();

        // Title splash (track 5, 2s fade -> 1s fade-in from silence) & title menu (track 4, 1s fade).
        audio.EnterTitleSplash();
        Assert.Equal(AudioStateMachine.TitleSplashMusicId, audio.MusicId);
        Assert.Equal(AudioFadePhase.FadingIn, audio.FadePhase);
        audio.Advance(1.0);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);

        audio.EnterTitleMenu();
        audio.Advance(1.0);
        Assert.Equal(AudioStateMachine.OpeningMenuMusicId, audio.MusicId);
        Assert.True(audio.Loop);

        audio.ExitTitleMenu();
        audio.Advance(0.5);
        Assert.Equal(0, audio.MusicId);

        // New game resets persisted music & battle music.
        audio.StartNewGame();
        Assert.Equal(0, audio.MusicId);
        Assert.Equal(0, audio.BattleMusicId);

        // Save-load restore restores world music & battle music (res.c:223 fade 1s).
        audio.RestoreFromSave(new PlayerSaveMusic(15, 0), battleMusicId: 33);
        Assert.Equal(33, audio.BattleMusicId);
        Assert.Equal(15, audio.PersistedMusic?.MusicId);
        audio.Advance(0.5);
        Assert.Equal(15, audio.MusicId);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);

        // Scene transition preserves world BGM seamlessly.
        audio.OnSceneTransition();
        Assert.Equal(15, audio.MusicId);
        Assert.Equal(AudioFadePhase.Idle, audio.FadePhase);

        // Battle enter -> victory (boss=2, normal=3) -> exit restores persisted world BGM 15.
        audio.BeginBattleFadeOut();
        audio.Advance(0.5);
        Assert.Equal(0, audio.MusicId);

        audio.EnterBattle();
        Assert.Equal(33, audio.MusicId);
        Assert.True(audio.Loop);
        Assert.Equal(15, audio.PersistedMusic?.MusicId);

        audio.EnterBattleVictory(isBoss: false, expGained: true);
        Assert.Equal(AudioStateMachine.NormalBattleWinMusicId, audio.MusicId);
        Assert.False(audio.Loop);

        audio.EnterBattleVictory(isBoss: true, expGained: true);
        Assert.Equal(AudioStateMachine.BossBattleWinMusicId, audio.MusicId);
        Assert.False(audio.Loop);

        audio.ExitBattle();
        audio.Advance(1.0);
        Assert.Equal(15, audio.MusicId);
        Assert.True(audio.Loop);

        // Battle defeat fades out battle music.
        audio.EnterBattle();
        Assert.Equal(33, audio.MusicId);
        audio.EnterBattleDefeat();
        audio.Advance(0.5);
        Assert.Equal(0, audio.MusicId);
    }
}
