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
    private sealed class BattlePresentationCursor(ScriptUpdateClock updateClock, ScreenScriptFacts screen, IndexedCanvas64K canvas)
    {
        public ScriptUpdateClock Updates { get; } = updateClock;
        public int EventSequence;
        public int PauseSequence;
        public int ActionSequence;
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
        public int WaveLevel, WavePhase, ShakeOffset;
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
        public int PaletteApplyRevision = -1;
        public int ActivePaletteId;
        public bool ActiveNightPalette;
        public bool NeedToFadeIn;
        public int InitialScreenAnimationRevision = screen.AnimationRevision;
        public ScreenTransitionSpec? LastFadeToRedSpec;
        public bool ChoicePending;
        public bool? ChoiceDecision;
        public ScreenTransitionSpec? ResolvedScreenTransition;
        public bool ScreenTransitionResolved;
    }
    private BattlePresentationCursor? storyBattleCursor;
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
            if (sprite is not null) { worldBattleView!.RegisterFireEffectSprite(effect, sprite); return Math.Max(1, sprite.Frames.Count); }
            if (worldCampaign.FireSpritesDirectory is not null) throw new System.IO.InvalidDataException("Native battle fire sprite is missing.");
            return 1;
        }
        int? count = null;
        for (BattleMagicVisualSpec? part = spec; part is not null; part = part.FollowUpVisual)
        {
            if (part.Type != BattleMagicType.Summon) { FireFrames(part.Effect); continue; }
            var sprite = worldCampaign!.LoadBattleSummonSprite(part.SummonSpriteChunkIndex);
            if (sprite is not null)
            {
                worldBattleView!.RegisterSummonSprite(part.SummonSpriteChunkIndex, sprite);
                if (ReferenceEquals(part, spec)) count = Math.Max(1, sprite.Frames.Count);
            }
            else if (worldCampaign.FighterSpritesDirectory is not null)
                throw new System.IO.InvalidDataException("Native battle summon sprite is missing.");
        }
        return CreateNativeSpellPresentation(worldBattleVisual!, worldBattleTeam!, spec,
            casterIsPlayer, targetSlot, combat, now, count, FireFrames, baseScreenWave: worldBattleBaseScreenWave);
    }

    /// <summary>The active battle's native cutscene presentation, separate from exploration playback.</summary>
    public PalCutscenePlayer? ActiveBattleCutscenePlayer => storyRequest is not null
        ? storyBattleCursor?.Cutscenes : worldBattleRequest is not null ? worldBattleCursor?.Cutscenes : null;

    private PalCutscenePlayer BattleCutscenes(BattlePresentationCursor cursor, bool isStory)
    {
        if (cursor.Cutscenes is not null) return cursor.Cutscenes;
        var compositor = (isStory ? storyView : worldBattleView)?.Compositor
            ?? throw new InvalidOperationException("Battle RNG playback requires the active native compositor.");
        var manifest = isStory
            ? configuration?.CutsceneManifest is { } uri ? NativeCutsceneManifest.Load(uri) : null
            : worldCutsceneManifest;
        return cursor.Cutscenes = new PalCutscenePlayer(compositor, manifest, configuration?.VideoDirectory);
    }

    private PaletteRgb[] BattlePalette(bool isStory, int paletteId, bool nightPalette)
    {
#if DEBUG
        if (IsBattlePresentation) return PresentationPalette(paletteId, nightPalette);
#endif
        if (!isStory) return LoadWorldPaletteRgbOrDefault(paletteId, nightPalette);
        if (story!.PaletteId != paletteId || story.PaletteNight is not bool night || night != nightPalette)
            throw new System.IO.InvalidDataException($"Story battle screen palette {paletteId}/{(nightPalette ? "night" : "day")} is not bound by the native story profile.");
        return story.ScreenPalette.ToArray();
    }

    private bool StepBattleRng(TriggerBattleRequest request, BattlePresentationCursor cursor, bool isStory, RngPlaybackSpec spec, uint now)
    {
        var player = BattleCutscenes(cursor, isStory);
        if (isStory && player.Manifest is null)
            throw new System.IO.InvalidDataException("Story battle RNG playback requires a bound native cutscene manifest.");
        if (!cursor.RngStarted)
        {
            cursor.RngStarted = true;
            cursor.RngLastTick = now;
            cursor.RngSkip = false;
            cursor.CanvasChanged = true;
            ClearHeldExplorationDirections();
            bool needFade = cursor.NeedToFadeIn;
            bool running = player.StartRngPlayback(spec, cursor.Canvas, needFade);
            if (needFade)
            {
                cursor.NeedToFadeIn = false;
                (isStory ? storyView! : worldBattleView!).Compositor!.Palette.SetPalette(
                    BattlePalette(isStory, cursor.ActivePaletteId, cursor.ActiveNightPalette));
                if (!isStory)
                {
                    worldAppliedPaletteId = cursor.ActivePaletteId;
                    worldAppliedNightPalette = cursor.ActiveNightPalette;
                    SyncWorldPaletteColorsFromLut();
                }
            }
            return !running;
        }
        if (cursor.RngSkip)
        {
            player.StopRngPlayback();
            cursor.RngSkip = false;
            return true;
        }
        int elapsed = Math.Max(0, unchecked((int)(now - cursor.RngLastTick)));
        cursor.RngLastTick = now;
        return player.AdvanceRngPlayback(elapsed).Completed;
    }

    private bool RestorePrivateBattleBackground(bool isStory)
    {
        var request = isStory ? storyRequest : worldBattleRequest;
        var cursor = isStory ? storyBattleCursor : worldBattleCursor;
        var view = isStory ? storyView : worldBattleView;
        if (request is null || view is null || cursor?.Display is null || !ReferenceEquals(Display?.Session, cursor.Display.Display)) return false;
        if (cursor.Display.Context.PlayingRng)
            BattleCutscenes(cursor, isStory).PresentCanvas(cursor.Canvas);
        else
            view.Present(request.Session.Current,
                StoryBattlePresentation.HookDialogue, isStory ? enemyIdle! : worldBattleEnemyIdle!,
                highlightedEnemySlot: isStory ? storyTargetSlot : worldBattleTargetSlot);
        return true;
    }

    private void ConsumeBattleVisual(BattlePresentationCursor cursor, BattleVisualIntent intent, bool isStory)
    {
        var compositor = (isStory ? storyView : worldBattleView)?.Compositor
            ?? throw new InvalidOperationException("Battle screen intent requires the active native compositor.");
        switch (intent.Kind)
        {
            case BattleVisualIntentKind.Shake:
                cursor.ScreenAnimation = ScreenAnimationRules.Shake(cursor.ScreenAnimation, intent.Value, intent.Parameter);
                cursor.HasShake = true; cursor.ShakeSteps = 0;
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
                BattleCutscenes(cursor, isStory).PresentCanvas(cursor.Canvas);
                cursor.BufferRevision++;
                break;
            case BattleVisualIntentKind.Palette:
                cursor.ActivePaletteId = intent.Value;
                ApplyBattlePalette(cursor, compositor, isStory);
                break;
            case BattleVisualIntentKind.DayNight:
                cursor.ActiveNightPalette = intent.NightPalette;
                ApplyBattlePalette(cursor, compositor, isStory);
                break;
            case BattleVisualIntentKind.FadeToRed:
                var palette = compositor.Palette.CopyActivePalette();
                var redSpec = intent.ScreenTransition ?? ScreenTransitionSpec.FadeToRed(cursor.ActivePaletteId, cursor.ActiveNightPalette);
                cursor.LastFadeToRedSpec = redSpec;
                cursor.FadeToRed = ScreenTransitionSession.Start(redSpec, palette, palette);
                cursor.RedLastTick = isStory ? unchecked((uint)Time.GetTicksMsec()) : worldBattleNow;
                cursor.PaletteChanged = true;
                break;
        }
    }

    private void ApplyBattlePalette(BattlePresentationCursor cursor, Pal.Game.Rendering.PalOffscreenCompositor compositor, bool isStory)
    {
        if (cursor.NeedToFadeIn) return;
        compositor.Palette.SetPalette(BattlePalette(isStory, cursor.ActivePaletteId, cursor.ActiveNightPalette));
        cursor.PaletteChanged = true;
        if (!isStory)
        {
            worldAppliedPaletteId = cursor.ActivePaletteId;
            worldAppliedNightPalette = cursor.ActiveNightPalette;
            SyncWorldPaletteColorsFromLut();
        }
    }

    // Apply after the view submitted its ordinary battle frame. The view's spell shaders keep
    // their existing ownership unless an actual script has requested these global effects.
    private void PresentPrivateBattleScreenEffects(uint now)
    {
        if (storyRequest is not null && storyBattleCursor is { } storyCursor && storyView?.Compositor is { } storyCompositor)
            Present(storyCursor, storyCompositor, true);
        if (worldBattleRequest is not null && worldBattleCursor is { } worldCursor && worldBattleView?.Compositor is { } worldScreen)
            Present(worldCursor, worldScreen, false);
        void Present(BattlePresentationCursor cursor, Pal.Game.Rendering.PalOffscreenCompositor compositor, bool isStory)
        {
            if (cursor.FadeToRed is { IsCompleted: false } red)
            {
                int elapsed = Math.Max(0, unchecked((int)(now - cursor.RedLastTick)));
                cursor.RedLastTick = now;
                if (red.Advance(elapsed).PaletteChanged)
                {
                    compositor.Palette.SetPalette(red.CurrentPalette);
                    if (!isStory) SyncWorldPaletteColorsFromLut();
                }
            }
            if (cursor.HasShake)
            {
                var next = ScreenAnimationRules.StepShake(cursor.ScreenAnimation);
                cursor.ScreenAnimation = next.State;
                cursor.ShakeOffset = next.Step.OffsetY;
                if (next.Step.Active) cursor.ShakeSteps++;
                compositor.SetShakeOffsetY(cursor.ShakeOffset);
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

    private static void ResumePresentedScreenAnimation(DynamicEventWorld world, BattleResult result, BattlePresentationCursor cursor)
    {
        if (world.ScreenAnimationRevision == cursor.InitialScreenAnimationRevision && !cursor.HasShake && !cursor.HasWave) return;
        for (int step = 0; step < cursor.ShakeSteps; step++) world.StepScreenShake();
        for (int step = 0; step < cursor.WaveSteps; step++) world.StepScreenWave();
    }
    /// <summary>The private story battle's currently presented screen transition, when active.</summary>
    public Pal.Core.State.ScreenTransitionSession? ActiveStoryBattleTransition =>
        storyRequest is null ? null : storyBattleCursor?.Driver?.Session ?? storyBattleCursor?.FadeToRed;
    private bool HandlePrivateBattleAnyKey(InputEventKey key)
    {
        var cursor = StoryBattleMode == StoryBattlePresentation.HookDialogue ? storyBattleCursor
            : WorldBattleMode == StoryBattlePresentation.HookDialogue ? worldBattleCursor : null;
        bool choice = cursor?.ChoicePending == true;
        bool rng = cursor?.Transition?.RngPlayback is not null;
        if (!choice && cursor?.Transition?.Kind != "waitForAnyKey" && !rng) return false;
        if (key.Pressed)
        {
            if (!key.Echo)
            {
                if (choice)
                {
                    if (IsConfirmKey(key)) cursor!.ChoiceDecision = true;
                    else if (IsCancelKey(key)) cursor!.ChoiceDecision = false;
                }
                else if (rng) cursor!.RngSkip |= IsConfirmKey(key) || IsCancelKey(key);
                else cursor!.AnyKey = true;
            }
            GetViewport().SetInputAsHandled();
        }
        else
        {
            for (int i = 0; i < DirectionKeys.Length; i++)
            {
                if (key.Keycode != DirectionKeys[i] || !key.IsAction(DirectionActions[i / 2])) continue;
                if (dynamicSession is { } dynamicRelease) dynamicRelease.Release((ExplorationKey)i);
                else if (battle is { } battleRelease) battleRelease.Release((ExplorationKey)i);
                else if (Interaction is { } interactionRelease) interactionRelease.Release((ExplorationKey)i);
                else input?.Release((ExplorationKey)i);
                break;
            }
        }
        return true;
    }
    private ClassicBattleView StoryBattleCombat => storyBattleCursor?.PresentedCombat ?? storyRequest!.Session.Current;
    private ClassicBattleView WorldBattleCombat => worldBattleCursor?.PresentedCombat ?? worldBattleRequest!.Session.Current;
    private static bool HasBattleAction(TriggerBattleRequest request, BattlePresentationCursor cursor) =>
        request.Session.Events.Any(item => item.Kind == "action" && item.Sequence > cursor.ActionSequence);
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
        var action = request.Session.Events.FirstOrDefault(item => item.Kind == "action" && item.Sequence > cursor.ActionSequence);
        if (action is null) return false;
        // ACK replaces the graph. Compare action identities only within this current graph;
        // a passed queue slot retains the preceding strike, including across hook receipts.
        previousAction = request.Session.Events.LastOrDefault(item =>
            item.Kind == "action" && item.Sequence < action.Sequence)?.Combat
            ?? request.Session.Events[0].Combat;
        before = cursor.ActionBefore ?? before;
        cursor.ActionBefore = null;
        cursor.ActionSequence = action.Sequence;
        cursor.PresentedCombat = action.Combat;
        return true;
    }

    private void ConsumeBattleEvents(TriggerBattleRequest request, BattlePresentationCursor cursor, AudioStateMachine? audio)
    {
        foreach (var item in request.Session.Events.Where(item => item.Sequence > cursor.EventSequence))
        {
            foreach (var sound in item.Sounds)
                if (sound.SoundId > 0 || sound.Kind == BattleSfxKind.EnemiesCleared)
                    audio?.PlaySound(sound.SoundId, AudioSoundSource.Battle, sound.Kind.ToString());
            if (item.Script?.Audio is { } intent) audio?.PresentScript(intent);
            if (item.Script?.Visual is { } visual)
            {
                ConsumeBattleVisual(cursor, visual, ReferenceEquals(request, storyRequest));
                if (visual.Kind is BattleVisualIntentKind.Palette or BattleVisualIntentKind.DayNight)
                    cursor.PaletteApplyRevision = Math.Max(0, cursor.PaletteApplyRevision) + 1;
            }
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
        bool isStory, ScreenTransitionSpec spec, uint now)
    {
        var view = isStory ? storyView! : worldBattleView!;
        var compositor = view.Compositor
            ?? throw new InvalidOperationException("Battle screen transition requires the active native battle compositor.");
        if (cursor.Driver is null)
        {
            cursor.RestoreOverlay = false;
            var target = BattlePalette(isStory, spec.PaletteId, spec.TargetNightPalette);
            if (spec.RequiresBackupBeforeStart && (spec.Kind == ScreenTransitionKind.FadeScene || !compositor.HasBackup))
                compositor.BackupScreen();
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
                isStory ? enemyIdle! : worldBattleEnemyIdle!,
                highlightedEnemySlot: isStory ? storyTargetSlot : worldBattleTargetSlot);
        if (!step.Completed) return false;
        if (spec.Kind is ScreenTransitionKind.FadeScene or ScreenTransitionKind.FadeToScene) compositor.SetFadeStep(-1);
        if (!isStory)
        {
            worldAppliedPaletteId = spec.PaletteId;
            worldAppliedNightPalette = spec.TargetNightPalette;
            SyncWorldPaletteColorsFromLut();
        }
        cursor.Driver = null;
        return true;
    }

    private bool EnterBattleRoundBoundary(TriggerBattleRequest request, BattlePresentationCursor cursor, bool isStory)
    {
        if (request.Session.PendingPause is not { Category: BattlePauseCategory.RoundBoundary } pause) return false;
        cursor.PauseSequence = pause.Sequence;
        if (isStory) StoryBattleMode = StoryBattlePresentation.RoundBoundary;
        else WorldBattleMode = StoryBattlePresentation.RoundBoundary;
        if (Display is not null) { Display.ZIndex = 0; Display.SetProcess(false); }
        return true;
    }

    private void ContinueBattleRound(TriggerBattleRequest request, BattlePresentationCursor cursor, bool isStory)
    {
        var session = request.Session;
        if (session.PendingPause is not { Category: BattlePauseCategory.RoundBoundary } pause || pause.Sequence != cursor.PauseSequence
            || !session.Acknowledge(pause.Sequence))
            throw new InvalidOperationException("Battle round-control receipt is stale.");
        ConsumeBattleEvents(request, cursor, isStory ? (storyWorld ?? firstBattleWorld)?.Audio : worldBattleAudio);
        cursor.PresentedCombat = null;
    }

    private bool StepBattlePause(TriggerBattleRequest request, BattlePresentationCursor cursor, bool isStory, uint now)
    {
        var session = request.Session;
        var audio = isStory ? (storyWorld ?? firstBattleWorld)?.Audio : worldBattleAudio;
        ConsumeBattleEvents(request, cursor, audio);
        while (session.PendingPause is { } pause)
        {
            if (EnterBattleRoundBoundary(request, cursor, isStory)) return true;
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
                cursor.ChoicePending = true;
                if (cursor.ChoiceDecision is not bool decision) return true;
                cursor.ChoicePending = false;
                cursor.ChoiceDecision = null;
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
                        dialogue.Context.DelayMilliseconds);
                    cursor.Display = new(Guid.NewGuid(), dialogue.Context,
                        [new(new("battle", "setup", pause.ScriptAddress), 0, 1)], dialogue.Content, display);
                    if (isStory)
                    {
                        var portrait = dialogue.Context.PortraitId == 0 ? null : story!.Portraits[dialogue.Context.PortraitId];
                        var activePalette = storyView!.Compositor!.Palette.CopyActivePalette()
                            .Select(color => Color.Color8(color.R, color.G, color.B)).ToArray();
                        Display.Start(cursor.Display, story!.Font, portrait, story.Prompts.ToArray(), activePalette);
                    }
                    else
                    {
                        var portrait = dialogue.Context.PortraitId == 0 ? null : dynamicPortraits![dialogue.Context.PortraitId];
                        Display.Start(cursor.Display, dynamicFont!, portrait, dynamicPrompts!, dynamicPalette!);
                    }
                    Display.SetProcess(true);
                }
                // Ordinary dialogue keeps the battle's outer idle updates visible while its
                // producer waits. RNG dialogue owns its canvas and restores it separately.
                if (!dialogue.Context.PlayingRng)
                    RestorePrivateBattleBackground(isStory);
                if (cursor.Display.Display.Current.Phase != DialogueDisplayPhase.Completed) return true;
                Display.SetProcess(false);
            }
            else if (pause.MagicCastSegment is { } segment)
            {
                cursor.Cast ??= new StoryBattleMagicCastDriver(Guid.NewGuid(), segment, session.Current.Players.Count, now);
                cursor.Cast.Advance(now);
                var view = isStory ? storyView! : worldBattleView!;
                view.Present(session.Current, StoryBattlePresentation.HookDialogue,
                    isStory ? enemyIdle! : worldBattleEnemyIdle!,
                    highlightedEnemySlot: isStory ? storyTargetSlot : worldBattleTargetSlot,
                    castSegmentPresentation: cursor.Cast.Current);
                if (isStory) storyCastSegmentDriver = cursor.Cast;
                if (!cursor.Cast.IsCompleted) return true;
                if (isStory) { StoryBattleCastSegmentCompletions++; storyCastSegmentDriver = null; }
                else { WorldBattleCastSegmentCompletions++; }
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
                if (transition.Kind == "waitForAnyKey")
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
                    if (!StepBattleScreenTransition(request, cursor, isStory, screen, now)) return true;
                }
                else if (transition.RngPlayback is { } rngPlayback)
                {
                    if (!StepBattleRng(request, cursor, isStory, rngPlayback, now)) return true;
                }
                else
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
