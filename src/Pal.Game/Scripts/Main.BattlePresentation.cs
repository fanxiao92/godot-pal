using System;
using System.Linq;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Profiles;

namespace Pal.Game;

public partial class Main
{
    // Presentation cursors are owned by the request. ACK replay cannot replay an earlier event.
    private sealed class BattlePresentationCursor(Guid requestId, ScriptUpdateClock updateClock, ScreenScriptFacts screen, IndexedCanvas64K canvas)
    {
        public BattlePresentedAudio PresentedAudio { get; } = new(requestId);
        public ScriptUpdateClock Updates { get; } = updateClock;
        public int EventSequence;
        public int PauseSequence;
        public int ActionSequence;
        public int PreviewSequence;
        public bool CancelAutoAttack;
        public ClassicBattleView? ActionBefore;
        public ClassicBattleView? PresentedCombat;
        public bool VictoryMusic;
        public bool DefeatMusic;
        public TriggerDialogueRequest? Display;
        public TriggerTransitionRequest? Transition;
        public uint Deadline;
        public bool AnyKey;
        public WorldTransitionDriver? Driver;
        public StoryBattleMagicCastDriver? Cast;
        public ScreenAnimationState ScreenAnimation = screen.Animation;
        public readonly ScriptUpdateClock WaveUpdates = new(100);
        public bool HasWave = screen.Animation.Wave != 0 || screen.Animation.WaveProgression != 0;
        public bool HasShake = screen.Animation.ShakeTime != 0;
        public int WaveLevel, WavePhase;
        public int WaveSteps, ShakeSteps;
        public int BufferRevision = screen.BufferRevision;
        public bool RestoreOverlay;
        public IndexedCanvas64K Canvas { get; } = canvas.Clone();
        public PalCutscenePlayer? Cutscenes;
        public bool CanvasChanged;
        public bool RngStarted;
        public bool RngSkip;
        public uint RngLastTick;
        public ScreenTransitionSession? FadeToRed;
        public uint RedLastTick;
        public bool PaletteChanged;
        public bool AppliedSetPalette;
        public int ActivePaletteId;
        public bool ActiveNightPalette;
        public bool NeedToFadeIn;
        public ScreenTransitionSpec? LastFadeToRedSpec;
        public bool ChoicePending;
        public bool? ChoiceDecision;
        public ScreenTransitionSpec? ResolvedScreenTransition;
        public bool ScreenTransitionResolved;
    }
    private BattlePresentationCursor? worldBattleCursor;
    private readonly ScriptUpdateClock worldBattleScriptUpdates = new(100);
    private int worldPresentedScreenBufferRevision;

    private uint BattleUpdateTick()
    {
#if DEBUG
        if (presentationRequest is not null) return presentationTicks;
#endif
        return unchecked((uint)Time.GetTicksMsec());
    }

    private static StoryBattleSpellPresentation CreateNativeSpellPresentation(CheckedBattleVisualProfile visual,
        CheckedBattleVisualTeam team, BattleMagicVisualSpec spec, bool casterIsPlayer, int targetSlot,
        ClassicBattleView combat, uint startedAtMs, int? frameCount = null, Func<int, int>? fireFrames = null, int baseScreenWave = 0)
    {
        var players = visual.PlayerOrigins(combat.Players.Count).Select(position => (Vector2)position).ToArray();
        var enemies = new Vector2[combat.Enemies.Count];
        for (int i = 0; i < enemies.Length; i++)
            enemies[i] = i < team.EnemySlots.Count ? team.EnemySlots[i].EnemyPosition
                : team.EnemySlots[0].EnemyPosition + new Vector2(i * 28, (i % 2) * 14);
        int Frames(int effect) => visual.FireEffectSprites.TryGetValue(effect, out var sprite) ? Math.Max(1, sprite.Frames.Count) : 1;
        fireFrames ??= Frames;
        int count = frameCount ?? (spec.Type == BattleMagicType.Summon
            ? visual.SummonSprites.TryGetValue(spec.SummonSpriteChunkIndex, out var summon) ? Math.Max(1, summon.Frames.Count) : 1
            : fireFrames(spec.Effect));
        return new(spec, casterIsPlayer, targetSlot, count, players, enemies, startedAtMs,
            baseScreenWave: baseScreenWave, fireFrameCountResolver: fireFrames);
    }

    private StoryBattleSpellPresentation CreateWorldSpellPresentation(BattleMagicVisualSpec spec,
        bool casterIsPlayer, int targetSlot, ClassicBattleView combat, uint now)
    {
        int FireFrames(int effect)
        {
            var sprite = worldCampaign!.LoadBattleFireSprite(effect);
            // fight.c:2480-2484 / 2642-2646 / 2877-2881: PAL_MKFGetDecompressedSize(iEffectNum, fpFIRE) <= 0 returns
            // immediately with no fire effect animation (e.g. Trance / buff spells whose fire.mkf chunk is empty).
            if (sprite is null) return 0;
            worldBattleView!.RegisterFireEffectSprite(effect, sprite);
            return Math.Max(1, sprite.Frames.Count);
        }
        int? count = null;
        for (BattleMagicVisualSpec? part = spec; part is not null; part = part.FollowUpVisual)
        {
            if (part.Type != BattleMagicType.Summon) { FireFrames(part.Effect); continue; }
            var sprite = worldCampaign!.LoadBattleSummonSprite(part.SummonSpriteChunkIndex)
                ?? throw new System.IO.InvalidDataException($"Native battle summon sprite {part.SummonSpriteChunkIndex} is missing.");
            worldBattleView!.RegisterSummonSprite(part.SummonSpriteChunkIndex, sprite);
            if (ReferenceEquals(part, spec)) count = Math.Max(1, sprite.Frames.Count);
        }
        return CreateNativeSpellPresentation(worldBattleVisual!, worldBattleTeam!, spec,
            casterIsPlayer, targetSlot, combat, now, count, FireFrames, baseScreenWave: worldBattleBaseScreenWave);
    }

    /// <summary>The active battle's native cutscene presentation, separate from exploration playback.</summary>
    public PalCutscenePlayer? ActiveBattleCutscenePlayer => worldBattleRequest is not null ? worldBattleCursor?.Cutscenes : null;

    private PalCutscenePlayer BattleCutscenes(BattlePresentationCursor cursor)
    {
        if (cursor.Cutscenes is not null) return cursor.Cutscenes;
        var compositor = worldBattleView?.Compositor
            ?? throw new InvalidOperationException("Battle RNG playback requires the active native compositor.");
        return cursor.Cutscenes = new PalCutscenePlayer(compositor, worldCutsceneManifest, configuration?.VideoDirectory);
    }

    private PaletteRgb[] BattlePalette(int paletteId, bool nightPalette)
    {
#if DEBUG
        if (IsBattlePresentation) return PresentationPalette(paletteId, nightPalette);
#endif
        return LoadWorldPaletteRgbOrDefault(paletteId, nightPalette);
    }

    private bool StepBattleRng(TriggerBattleRequest request, BattlePresentationCursor cursor, RngPlaybackSpec spec, uint now)
    {
        var player = BattleCutscenes(cursor);
        if (!cursor.RngStarted)
        {
            cursor.RngStarted = true;
            cursor.RngLastTick = now;
            cursor.RngSkip = false;
            cursor.CanvasChanged = true;
            ClearHeldExplorationDirections();
            bool needFade = cursor.NeedToFadeIn;
            bool running = player.StartRngPlayback(spec, cursor.Canvas, needFade,
                needFade ? BattlePalette(cursor.ActivePaletteId, cursor.ActiveNightPalette) : null);
            if (player.IsRngFadingIn)
            {
                cursor.NeedToFadeIn = false;
                cursor.PaletteChanged = true;
                worldAppliedPaletteId = cursor.ActivePaletteId;
                worldAppliedNightPalette = cursor.ActiveNightPalette;
                SyncWorldPaletteColorsFromLut();
            }
            return !running;
        }
        if (cursor.RngSkip)
        {
            player.StopRngPlayback();
            SyncWorldPaletteColorsFromLut();
            cursor.RngSkip = false;
            return true;
        }
        int elapsed = Math.Max(0, unchecked((int)(now - cursor.RngLastTick)));
        cursor.RngLastTick = now;
        bool fading = player.IsRngFadingIn;
        var step = player.AdvanceRngPlayback(elapsed);
        if (fading) SyncWorldPaletteColorsFromLut();
        return step.Completed;
    }

    private bool RestorePrivateBattleBackground()
    {
        var request = worldBattleRequest;
        var cursor = worldBattleCursor;
        var view = worldBattleView;
        if (request is null || view is null || cursor?.Display is null || !ReferenceEquals(Display?.Session, cursor.Display.Display)) return false;
        if (cursor.Display.Context.PlayingRng)
            BattleCutscenes(cursor).PresentCanvas(cursor.Canvas);
        else
            view.Present(request.Session.Current,
                StoryBattlePresentation.HookDialogue, worldBattleEnemyIdle!,
                highlightedEnemySlot: worldBattleTargetSlot);
        return true;
    }

    private void ConsumeBattleVisual(BattlePresentationCursor cursor, BattleVisualIntent intent)
    {
        var compositor = worldBattleView?.Compositor
            ?? throw new InvalidOperationException("Battle screen intent requires the active native compositor.");
        switch (intent.Kind)
        {
            case BattleVisualIntentKind.Shake:
                cursor.ScreenAnimation = ScreenAnimationRules.Shake(cursor.ScreenAnimation, intent.Value, intent.Parameter);
                cursor.HasShake = true; cursor.ShakeSteps = 0;
                shakeClock.Reset();
                break;
            case BattleVisualIntentKind.Wave:
                cursor.ScreenAnimation = ScreenAnimationRules.Wave(cursor.ScreenAnimation, intent.Value, intent.Parameter);
                cursor.HasWave = true; cursor.WaveSteps = 0;
                if (intent.Value == 0 && intent.Parameter == 0) cursor.WaveLevel = cursor.WavePhase = 0;
                break;
            case BattleVisualIntentKind.Backup:
                compositor.BackupScreen();
                cursor.BufferRevision++;
                break;
            case BattleVisualIntentKind.Restore:
                compositor.RestoreScreen();
                cursor.RestoreOverlay = compositor.IsShowingBackup;
                cursor.BufferRevision++;
                break;
            case BattleVisualIntentKind.BackupRng:
                cursor.Canvas.Backup();
                compositor.BackupScreen();
                cursor.CanvasChanged = true;
                cursor.BufferRevision++;
                break;
            case BattleVisualIntentKind.RestoreRng:
                cursor.Canvas.Restore();
                compositor.RestoreScreen();
                cursor.CanvasChanged = true;
                BattleCutscenes(cursor).PresentCanvas(cursor.Canvas);
                cursor.BufferRevision++;
                break;
            case BattleVisualIntentKind.Palette:
                cursor.ActivePaletteId = intent.Value;
                ApplyBattlePalette(cursor, compositor);
                break;
            case BattleVisualIntentKind.DayNight:
                // 0x0053/0x0054 select the lighting for a later fade, not the visible LUT.
                cursor.ActiveNightPalette = intent.NightPalette;
                break;
            case BattleVisualIntentKind.FadeToRed:
                cursor.Canvas.RemapWhiteForRedFade();
                cursor.CanvasChanged = true;
                compositor.SetRedFadeRemap(true);
                var palette = compositor.Palette.CopyActivePalette();
                var redSpec = intent.ScreenTransition ?? ScreenTransitionSpec.FadeToRed(cursor.ActivePaletteId, cursor.ActiveNightPalette);
                cursor.LastFadeToRedSpec = redSpec;
                cursor.FadeToRed = ScreenTransitionSession.Start(redSpec, palette, palette);
                cursor.RedLastTick = worldBattleNow;
                cursor.PaletteChanged = true;
                break;
        }
    }

    private void ApplyBattlePalette(BattlePresentationCursor cursor, Pal.Game.Rendering.PalOffscreenCompositor compositor)
    {
        if (cursor.NeedToFadeIn) return;
        compositor.SetRedFadeRemap(false);
        // 0x008B applies the day half without changing the selected day/night flag.
        compositor.Palette.SetPalette(BattlePalette(cursor.ActivePaletteId, false));
        cursor.AppliedSetPalette = true;
        cursor.PaletteChanged = true;
        worldAppliedPaletteId = cursor.ActivePaletteId;
        worldAppliedNightPalette = false;
        SyncWorldPaletteColorsFromLut();
    }

    // Apply after the view submitted its ordinary battle frame. The view's spell shaders keep
    // their existing ownership unless an actual script has requested these global effects.
    private void PresentPrivateBattleScreenEffects(uint now)
    {
        if (worldBattleRequest is not null && worldBattleCursor is { } worldCursor && worldBattleView?.Compositor is { } worldScreen)
            Present(worldCursor, worldScreen);
        void Present(BattlePresentationCursor cursor, Pal.Game.Rendering.PalOffscreenCompositor compositor)
        {
            if (cursor.FadeToRed is { IsCompleted: false } red)
            {
                int elapsed = Math.Max(0, unchecked((int)(now - cursor.RedLastTick)));
                cursor.RedLastTick = now;
                if (red.Advance(elapsed).PaletteChanged)
                {
                    compositor.Palette.SetPalette(red.CurrentPalette);
                    SyncWorldPaletteColorsFromLut();
                }
            }
            if (cursor.HasShake)
            {
                int due = shakeClock.TakeSteps(now, cursor.ScreenAnimation.ShakeTime);
                cursor.ShakeSteps += due;
                for (int i = 0; i < due; i++)
                    cursor.ScreenAnimation = ScreenAnimationRules.StepShake(cursor.ScreenAnimation).State;
                compositor.SetShakeOffsetY(ScreenAnimationRules.ShakeOffset(
                    cursor.ScreenAnimation.ShakeTime, cursor.ScreenAnimation.ShakeLevel));
                cursor.HasShake = cursor.ScreenAnimation.ShakeTime != 0;
            }
            if (cursor.HasWave)
            {
                if (cursor.WaveUpdates.TakeDue(now))
                {
                    var next = ScreenAnimationRules.StepWave(cursor.ScreenAnimation);
                    cursor.ScreenAnimation = next.State;
                    cursor.WaveLevel = next.Step.Level; cursor.WavePhase = next.Step.Phase;
                    cursor.WaveSteps++;
                }
                compositor.SetWave(cursor.WaveLevel, cursor.WavePhase);
            }
            if (cursor.RestoreOverlay) compositor.SetFadeStep(-2);
            if (cursor.Cutscenes is { IsOverlayVisible: true } cutscenes) cutscenes.PresentCanvas(cursor.Canvas);
        }
    }

    private void ResumePresentedScreenAnimation(DynamicEventWorld world, BattlePresentationCursor cursor)
    {
        appliedShakeRevision = world.ShakeRevision;
        for (int step = 0; step < cursor.ShakeSteps; step++) world.StepScreenShake();
        for (int step = 0; step < cursor.WaveSteps; step++) world.StepScreenWave();
    }

    private bool HandlePrivateBattleAnyKey(InputEventKey key)
    {
        var cursor = WorldBattleMode == StoryBattlePresentation.HookDialogue ? worldBattleCursor : null;
        if (cursor is { ChoicePending: true }) return HandleConfirmDialogInput(key, ref cursor.ChoiceDecision);
        bool rng = cursor?.Transition?.RngPlayback is not null;
        if (cursor?.Transition?.Kind != "waitForAnyKey" && !rng) return false;
        if (key.Pressed)
        {
            if (!key.Echo)
            {
                if (rng) cursor!.RngSkip |= IsConfirmKey(key) || IsCancelKey(key);
                else if (IsConfirmKey(key) || IsCancelKey(key)) cursor!.AnyKey = true;
            }
            GetViewport().SetInputAsHandled();
        }
        else
        {
            for (int i = 0; i < DirectionKeys.Length; i++)
            {
                if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                dynamicSession?.Release((ExplorationKey)i);
                break;
            }
        }
        return true;
    }
    private ClassicBattleView WorldBattleCombat => worldBattleCursor?.PresentedCombat ?? worldBattleRequest!.Session.Current;
    private static BattleEvent? NextBattleAction(BattleSession session, BattlePresentationCursor cursor)
    {
        var action = session.Events.FirstOrDefault(item => item.Kind == "action" && item.Sequence > cursor.ActionSequence);
        if (action is not null || cursor.ActionBefore is null || cursor.PreviewSequence != 0
            || session.PendingPause is not { Category: BattlePauseCategory.Display } pause) return action;
        // Ordinary displays carry Current. A poison display can also supply a frozen
        // strike from this execution, before its canonical action is available.
        var display = session.Events.Last();
        return display.Pause?.Sequence == pause.Sequence && !ReferenceEquals(display.Combat, session.Current)
            ? display : null;
    }

    private static bool HasBattleAction(TriggerBattleRequest request, BattlePresentationCursor cursor) =>
        NextBattleAction(request.Session, cursor) is not null;
    private static bool ResolveBattleAction(TriggerBattleRequest request, BattlePresentationCursor cursor,
        out ClassicBattleView before, out ClassicBattleView previousAction)
    {
        before = previousAction = request.Session.Current;
        if (!HasBattleAction(request, cursor))
        {
            if (request.Session.PendingPause is not null || request.Session.Result is not null) return false;
            cursor.ActionBefore ??= request.Session.Current;
            if (!request.Session.Advance()) return false;
        }
        var action = NextBattleAction(request.Session, cursor);
        if (action is null) return false;
        // ACK replaces the graph. Compare action identities only within this current graph;
        // a passed queue slot retains the preceding strike, including across hook receipts.
        previousAction = request.Session.Events.LastOrDefault(item =>
            item.Kind == "action" && item.Sequence < action.Sequence)?.Combat
            ?? request.Session.Events[0].Combat;
        before = cursor.ActionBefore ?? before;
        cursor.ActionBefore = null;
        if (action.Kind == "action") cursor.ActionSequence = action.Sequence;
        else cursor.PreviewSequence = action.Sequence;
        cursor.PresentedCombat = action.Combat;
        return true;
    }

    private void ConsumeBattleEvents(TriggerBattleRequest request, BattlePresentationCursor cursor, AudioStateMachine? audio)
    {
        var session = request.Session;
        if (cursor.CancelAutoAttack && (session.PendingPause is null or { Category: BattlePauseCategory.RoundBoundary }))
        {
            cursor.CancelAutoAttack = false;
            if (session.Result is null && session.Settlement is null && session.Current.AutoBattle)
                session.DisableAutoBattle();
        }
        foreach (var item in session.Events.Where(item => item.Sequence > cursor.EventSequence))
        {
            // The same Advance can pause repeatedly. Its first subsequent action
            // closes the preview even when intervening receipts rebuilt the graph.
            if (cursor.PreviewSequence != 0 && item.Sequence > cursor.PreviewSequence && item.Kind == "action")
            {
                cursor.ActionSequence = item.Sequence;
                cursor.PreviewSequence = 0;
            }
            foreach (var sound in item.Sounds)
                if (sound.SoundId > 0 || sound.Kind == BattleSfxKind.EnemiesCleared)
                    audio?.PlaySound(sound.SoundId, AudioSoundSource.Battle, sound.Kind.ToString());
            if (item.Script?.Audio is { } intent && audio is not null)
            {
                audio.PresentScript(intent);
                cursor.PresentedAudio.RecordPresented(item);
            }
            if (item.Script?.Visual is { } visual) ConsumeBattleVisual(cursor, visual);
            cursor.EventSequence = item.Sequence;
        }
        if (!cursor.VictoryMusic && request.Session.Settlement is { } victory)
        {
            cursor.VictoryMusic = true;
            audio?.EnterBattleVictory(request.IsBoss, victory.ExperienceGranted > 0);
        }
        if (!cursor.DefeatMusic && request.Session.Result is { Outcome: ClassicBattlePhase.Lost })
        {
            cursor.DefeatMusic = true;
            audio?.EnterBattleDefeat();
        }
    }

    private static ScreenTransitionSpec? ResolveBattleScreenTransition(BattlePresentationCursor cursor, BattleTransitionPresentation transition)
    {
        switch (transition.Kind)
        {
            case "fadeOut":
                cursor.NeedToFadeIn = true;
                return ScreenTransitionSpec.FadeOut(transition.Parameter, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "fadeIn":
                cursor.NeedToFadeIn = false;
                return ScreenTransitionSpec.FadeIn(transition.Parameter, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "sceneFade":
                cursor.NeedToFadeIn = transition.Parameter < 0;
                return ScreenTransitionSpec.SceneFade(transition.Parameter, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "fadeScene":
                return ScreenTransitionSpec.FadeScene(transition.Parameter, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "fadeToScene":
                return ScreenTransitionSpec.FadeToScene(cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "toggleDayNightPalette":
                cursor.ActiveNightPalette = !cursor.ActiveNightPalette;
                return ScreenTransitionSpec.ToggleDayNightPalette(transition.Parameter == 0, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "colorFade":
                cursor.NeedToFadeIn = false;
                return ScreenTransitionSpec.ColorFade(0, transition.Parameter, false, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            case "redraw" when !transition.RestoreRngBackup && cursor.NeedToFadeIn:
                cursor.NeedToFadeIn = false;
                return ScreenTransitionSpec.FadeIn(1, cursor.ActivePaletteId, cursor.ActiveNightPalette);
            default:
                return null;
        }
    }

    // This adapter renders the existing transition model over the current battle frame. It
    // never calls an exploration update or changes the real world's script-owned values.
    private bool StepBattleScreenTransition(TriggerBattleRequest request, BattlePresentationCursor cursor,
        ScreenTransitionSpec spec, uint now)
    {
        var view = worldBattleView!;
        var compositor = view.Compositor
            ?? throw new InvalidOperationException("Battle screen transition requires the active native battle compositor.");
        if (cursor.Driver is null)
        {
            cursor.RestoreOverlay = false;
            var target = BattlePalette(spec.PaletteId, spec.TargetNightPalette);
            if (spec.RequiresBackupBeforeStart && (spec.Kind == ScreenTransitionKind.FadeScene || !compositor.HasBackup))
                compositor.BackupScreen();
            compositor.SetRedFadeRemap(false);
            var model = ScreenTransitionSession.Start(spec, compositor.Palette.CopyActivePalette(), target);
            cursor.Driver = new WorldTransitionDriver(cursor.Transition!.Id, model, now);
            if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene) compositor.SetFadeStep(0);
            else compositor.ClearRestoreOverlay();
            compositor.Palette.SetPalette(model.CurrentPalette);
            cursor.PaletteChanged = true;
            return false;
        }
        int elapsed = Math.Max(0, unchecked((int)(now - cursor.Driver.LastTickMs)));
        cursor.Driver.LastTickMs = now;
        var step = cursor.Driver.Session.Advance(elapsed);
        if (step.PaletteChanged) compositor.Palette.SetPalette(cursor.Driver.Session.CurrentPalette);
        if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene)
            compositor.SetFadeStep(Math.Clamp(cursor.Driver.Session.CurrentStep, 0, 71));
        if (step.SceneUpdatesDue > 0)
            view.Present(request.Session.Current, StoryBattlePresentation.HookDialogue,
                worldBattleEnemyIdle!,
                highlightedEnemySlot: worldBattleTargetSlot);
        if (!step.Completed) return false;
        if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene) compositor.SetFadeStep(-1);
        worldAppliedPaletteId = spec.PaletteId;
        worldAppliedNightPalette = spec.TargetNightPalette;
        SyncWorldPaletteColorsFromLut();
        cursor.Driver = null;
        return true;
    }

    private bool EnterBattleRoundBoundary(TriggerBattleRequest request, BattlePresentationCursor cursor)
    {
        if (request.Session.PendingPause is not { Category: BattlePauseCategory.RoundBoundary } pause) return false;
        cursor.PauseSequence = pause.Sequence;
        WorldBattleMode = StoryBattlePresentation.RoundBoundary;
        if (Display is not null) { Display.ZIndex = 0; Display.SetProcess(false); }
        return true;
    }

    private void ContinueBattleRound(TriggerBattleRequest request, BattlePresentationCursor cursor)
    {
        var session = request.Session;
        if (session.PendingPause is not { Category: BattlePauseCategory.RoundBoundary } pause || pause.Sequence != cursor.PauseSequence
            || !session.Acknowledge(pause.Sequence))
            throw new InvalidOperationException("Battle round-control receipt is stale.");
        ConsumeBattleEvents(request, cursor, worldBattleAudio);
        cursor.PresentedCombat = null;
    }

    private bool StepBattlePause(TriggerBattleRequest request, BattlePresentationCursor cursor, uint now)
    {
        var session = request.Session;
        var audio = worldBattleAudio;
        ConsumeBattleEvents(request, cursor, audio);
        while (session.PendingPause is { } pause)
        {
            if (HasBattleAction(request, cursor)) return false;
            if (EnterBattleRoundBoundary(request, cursor)) return true;
            // These boundaries start the private script only after feedback/settlement finishes.
            if (pause.Category is BattlePauseCategory.RoleHook or BattlePauseCategory.BattleEnd)
            {
                session.Acknowledge(pause.Sequence);
                ConsumeBattleEvents(request, cursor, audio);
                continue;
            }
            if (cursor.PauseSequence != pause.Sequence)
            {
                cursor.PauseSequence = pause.Sequence;
                cursor.Display = null; cursor.Transition = null; cursor.Cast = null;
                cursor.Deadline = 0; cursor.Driver = null; cursor.AnyKey = false; cursor.RngStarted = false;
                cursor.ChoicePending = false; cursor.ChoiceDecision = null;
                cursor.ResolvedScreenTransition = null; cursor.ScreenTransitionResolved = false;
            }
            if (Display is not null) Display.ZIndex = 200;
            if (pause.Choice is not null)
            {
                if (!cursor.ChoicePending)
                {
                    cursor.ChoicePending = true;
                    WorldConfirmSelectionIsYes = false;
                    ClearHeldExplorationDirections();
                    SyncWorldConfirmView();
                }
                worldConfirmDialogView?.UpdateBlinkClock(now);
                if (cursor.ChoiceDecision is not bool decision) return true;
                cursor.ChoicePending = false;
                cursor.ChoiceDecision = null;
                worldConfirmDialogView?.HideDialog();
                if (!session.SelectChoice(pause.Sequence, decision))
                    throw new InvalidOperationException("Battle choice receipt is stale.");
                ConsumeBattleEvents(request, cursor, audio);
                continue;
            }
            if (pause.Dialogue is { } dialogue)
            {
                if (Display is null)
                    throw new InvalidOperationException("Battle dialogue requires the host's loaded dialogue resources.");
                if (cursor.Display is null)
                {
                    var display = new DialogueDisplaySession(dialogue.Content, dialogue.Context.Color, 0,
                        dialogue.Context.DelayMilliseconds, dialogue.Context.Box);
                    cursor.Display = new(Guid.NewGuid(), dialogue.Context,
                        [new(new("battle", "setup", pause.ScriptAddress), 0, 1)], dialogue.Content, display);
                    int portraitId = dialogue.Context.PortraitId;
                    var portrait = portraitId == 0 ? null : ResolveWorldPortrait(portraitId);
                    if (portraitId != 0 && portrait is null)
                        throw new System.IO.InvalidDataException($"Battle script {pause.ScriptAddress}: missing bound dialogue portrait {portraitId}.");
                    Display.Start(cursor.Display, dynamicFont!, portrait, dynamicPrompts!, dynamicPalette!);
                    Display.SetProcess(true);
                }
                // Ordinary dialogue keeps the battle's outer idle updates visible while its
                // producer waits. RNG dialogue owns its canvas and restores it separately.
                if (!dialogue.Context.PlayingRng)
                    RestorePrivateBattleBackground();
                if (cursor.Display.Display.Current.Phase != DialogueDisplayPhase.Completed) return true;
                Display.SetProcess(false);
            }
            else if (pause.MagicCastSegment is { } segment)
            {
                cursor.Cast ??= new StoryBattleMagicCastDriver(Guid.NewGuid(), segment, session.Current.Players.Count, now);
                cursor.Cast.Advance(now);
                worldBattleView!.Present(session.Current, StoryBattlePresentation.HookDialogue,
                    worldBattleEnemyIdle!,
                    highlightedEnemySlot: worldBattleTargetSlot,
                    castSegmentPresentation: cursor.Cast.Current);
                if (!cursor.Cast.IsCompleted) return true;
                WorldBattleCastSegmentCompletions++;
            }
            else if (pause.Transition is { } transition)
            {
                cursor.Transition ??= new(Guid.NewGuid(), new("battle", "setup", pause.ScriptAddress),
                    transition.Kind, transition.Parameter, transition.ScreenTransition, transition.RngPlayback,
                    transition.RestoreRngBackup);
                if (!cursor.ScreenTransitionResolved)
                {
                    cursor.ResolvedScreenTransition = transition.ScreenTransition ?? ResolveBattleScreenTransition(cursor, transition);
                    cursor.ScreenTransitionResolved = true;
                }
                if (transition.Kind == "fadeToRed")
                {
                    // The script's visual intent already started the only red-fade clock.
                    if (cursor.FadeToRed is null)
                        throw new InvalidOperationException("Battle red fade requires its visual intent.");
                    if (!cursor.FadeToRed.IsCompleted) return true;
                }
                else if (transition.Kind == "showCollectedItem")
                {
                    if (!StepCollectedItem(transition.Parameter, now, ref cursor.Deadline)) return true;
                    Display!.SetProcess(false);
                }
                else if (transition.Kind == "waitForAnyKey")
                {
                    if (cursor.Deadline == 0)
                    {
                        cursor.Deadline = 1;
                        cursor.AnyKey = false;
                        return true;
                    }
                    if (!cursor.AnyKey) return true;
                    cursor.AnyKey = false;
                }
                else if (cursor.ResolvedScreenTransition is { } screen)
                {
                    if (!StepBattleScreenTransition(request, cursor, screen, now)) return true;
                }
                else if (transition.RngPlayback is { } rngPlayback)
                {
                    if (!StepBattleRng(request, cursor, rngPlayback, now)) return true;
                }
                // ConsumeBattleEvents already restored the RNG canvas. No map redraw delay applies.
                else if (!transition.RestoreRngBackup)
                {
                    if (cursor.Deadline == 0)
                    {
                        cursor.Deadline = unchecked(now + (uint)Math.Max(60, transition.Parameter));
                        return true;
                    }
                    if (unchecked((int)(now - cursor.Deadline)) < 0) return true;
                }
            }
            else throw new InvalidOperationException($"Battle pause has no presentation payload: {pause.Kind}.");
            if (!session.Acknowledge(pause.Sequence)) throw new InvalidOperationException("Battle presentation receipt is stale.");
            ConsumeBattleEvents(request, cursor, audio);
        }
        if (Display is not null)
        {
            Display.ZIndex = 0;
            Display.SetProcess(false);
        }
        return cursor.FadeToRed is { IsCompleted: false };
    }
}
