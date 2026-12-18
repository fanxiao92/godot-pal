#if DEBUG
using System;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Cutscene;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.State;
using Pal.Game.Profiles;
using Pal.Game.Logging;
using Pal.Game.Rendering;
using Pal.Game.Resources;
using Pal.Game.Battle;
using Pal.Game.UI;

namespace Pal.Game;

public partial class Main
{
    private TriggerBattleRequest? presentationRequest;
    private uint presentationTicks;
    private BattlePresentationPlan? presentationPlan;
    private string? presentationExpectedHash;
    private int presentationRoundIndex;
    private int presentationCheckpointIndex;
    private int presentationLastActionSequence;
    private PalWorldManifest? presentationNativeMetadata;
    private PalPalette? presentationPalette;
    public bool IsBattlePresentation => configuration?.BattlePresentation is not null;
    public string? BattlePresentationPendingCheckpoint { get; private set; }
    public uint BattlePresentationTicks => presentationTicks;
    public int BattlePresentationActionSequence => worldBattleCursor?.ActionSequence ?? presentationLastActionSequence;
    public bool BattlePresentationCompleted { get; private set; }
    public int BattlePresentationUpdates { get; private set; }
    public BattleSession? BattlePresentationSession => presentationRequest?.Session;
    public string? BattlePresentationInputSource => presentationPlan?.InputSource;
    public string? BattlePresentationEndCondition => presentationPlan?.EndCondition;
    public int? BattlePresentationMaxUpdates => presentationPlan?.MaxUpdates;
    public int? BattlePresentationMaxReplayTransitions => presentationPlan?.MaxReplayTransitions;
    public int? BattlePresentationStepMilliseconds => presentationPlan?.StepMilliseconds;
    public string? BattlePresentationSetupSource => presentationPlan is null ? null
        : configuration?.BattlePresentation?.NativeWorldMetadata is not null ? "native-template-authored-empty-context"
        : presentationPlan.Template is null ? "setup-json" : "template";
    public BattleDataRepository? BattlePresentationFixedData => presentationRequest?.Data;
    public BattleResult? BattlePresentationResult { get; private set; }

    private void InitializeBattlePresentation(GameSceneConfiguration selected)
    {
        var input = selected.BattlePresentation!;
        var plan = BattlePresentationPlan.Deserialize(ReadPresentationFile(input.PlanPath));
        NativeContentDependencies.ValidateUri(plan.PaletteUri);
        NativeContentDependencies.ValidateUri(plan.BackgroundUri);
        var paletteResource = ResourceLoader.Load<PalPalette>(plan.PaletteUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new InvalidDataException("Battle presentation native palette is missing.");
        if (paletteResource.Rgb.Length != 768 || paletteResource.SelectedLighting is not ("day" or "night"))
            throw new InvalidDataException("Battle presentation native palette is invalid.");
        var palette = Enumerable.Range(0, 256).Select(i => Color.Color8(paletteResource.Rgb[i * 3],
            paletteResource.Rgb[i * 3 + 1], paletteResource.Rgb[i * 3 + 2])).ToArray();
        TriggerEventCollection? events = null;
        if (input.NativeWorldMetadata is { } metadataUri)
        {
            if (plan.NativeContext != "authored-empty" || plan.Template is null)
                throw new InvalidDataException("Native presentation template requires explicit authored-empty context; world-dependent scripts require an exported setup basis.");
            // Read only the archive pointer and identity. No world, map, scene, or trigger is created.
            presentationNativeMetadata = ResourceLoader.Load<PalWorldManifest>(metadataUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
                ?? throw new InvalidDataException("Native presentation metadata is missing.");
            var metadata = presentationNativeMetadata;
            if (metadata.FormatVersion != 1 || metadata.BundleSha256.Length != 64
                || metadata.BundleSha256.Any(letter => !char.IsAsciiHexDigit(letter)))
                throw new InvalidDataException("Native presentation metadata identity is invalid.");
            NativeContentDependencies.ValidateUri(metadata.EventArchiveUri);
            var archive = ResourceLoader.Load<PalEventArchive>(metadata.EventArchiveUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
                ?? throw new InvalidDataException("Native presentation event archive is missing.");
            if (archive.FormatVersion != 1 || archive.SourceIdentity != metadata.BundleSha256
                || string.IsNullOrWhiteSpace(archive.IndexText) || archive.EventFiles.Count == 0)
                throw new InvalidDataException("Native presentation event archive identity is invalid.");
            events = TriggerEventCollection.Parse(archive.IndexText, archive.EventFiles.ToDictionary(pair => pair.Key, pair => pair.Value));
        }
        worldCampaign = NativeCampaignData.Load(selected.CampaignData, selected.Language,
            selected.BattleEnemySprites, selected.BattleFighterSprites, selected.BattleFireSprites,
            selected.BattleEffectSprites, selected.ItemBitmaps, events, selected.BattleUiSprites);
        worldCompositor = new PalOffscreenCompositor();
        worldCompositor.Palette.SetPalette(palette);
        AddChild(worldCompositor);
        worldUiLutContext = new PalUiLutContext(worldCompositor.Palette);
        var language = LoadWorldDialogueResources(selected.WorldDialogueDirectory, selected.Language, palette, worldUiLutContext, out var display);
        Display = display;
        worldUiSpriteSheet = worldCampaign.LoadUiSpriteSheet();
        if (display is not null)
        {
            display.BindResources(worldUiSpriteSheet, worldCompositor.Palette);
            AddChild(display);
        }
        worldConfirmDialogView = new PalConfirmDialogView(worldUiLutContext);
        worldConfirmDialogView.BindResources(worldUiSpriteSheet);
        AddChild(worldConfirmDialogView);
        BattleSetup setup;
        BattleDataRepository data;
        if (presentationNativeMetadata is not null)
        {
            // Campaign and world archives have different export domains; their hashes are not comparable.
            // The accepted repository hashes the exact combined fixed tables, scripts, and language.
            if (worldCampaign.Data.SourceSha256.Length != 64
                || worldCampaign.Data.SourceSha256.Any(letter => !char.IsAsciiHexDigit(letter)))
                throw new InvalidDataException("Native presentation campaign content identity is invalid.");
            data = new(worldCampaign.BattleContent, events, language, worldCampaign.ObjectTable,
                worldCampaign.EnemyTemplates.CaptureRecords(), worldCampaign.GetBattlefieldMagicEffects(plan.Template!.Battlefield),
                worldCampaign.StoreZeroItems);
            setup = data.CreatePresentationBasis(plan.Template!, paletteResource.PaletteId, paletteResource.SelectedLighting == "night");
        }
        else
        {
            setup = BattleSetupJson.Deserialize(ReadPresentationFile(input.SetupPath!));
            data = BattleDataRepository.ImportJson(ReadPresentationFile(input.FixedDataPath!), ActiveLoggerFactory);
        }
        // Authenticate the exact companion DataVersion through the formal entry before any battle view exists.
        var session = BattleSession.StartPresented(setup, data, ActiveLoggerFactory);
        if (plan.Template is { } template)
        {
            (setup, data) = template.Create(setup, data, worldCampaign.GetBattlefieldMagicEffects(template.Battlefield));
            session = BattleSession.StartPresented(setup, data, ActiveLoggerFactory);
        }
        var replay = plan.Validate(setup, data);
        presentationPlan = plan;
        presentationExpectedHash = replay.EventHash;
        string backgroundUri = plan.BackgroundUri;
        var background = ResourceLoader.Load<PalFbpImage>(backgroundUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)
            ?? throw new InvalidDataException("Battle presentation native battlefield is missing.");
        if (background.FbpId != setup.Configuration.Battlefield)
            throw new InvalidDataException("Battle presentation native battlefield does not match setup.");
        var players = session.Current.Players.Select(player => player.RoleId).ToArray();
        if (players.Any(id => !worldCampaign.Data.Roles.Any(role => role.RoleId == id))
            || !worldCampaign.BattleContent.EnemyTeams.TryGetValue(setup.Configuration.EnemyTeamId, out var enemies)
            || !enemies.Select(enemy => (enemy.Id, enemy.IsEmpty)).SequenceEqual(session.Current.Enemies.Select(enemy => (enemy.Id, enemy.IsEmpty))))
            throw new InvalidDataException("Battle presentation native roster does not match accepted setup.");
        var spellIds = replay.Events.SelectMany(item => new int?[]
            { item.Combat.LastAction?.MagicObjectId, item.Combat.LastSimulatedMagic?.MagicObjectId })
            .Where(id => id.HasValue).Select(id => id.GetValueOrDefault()).Distinct();
        var spells = spellIds.Select(id => replay.ProjectMagicVisual(id)).OfType<BattleMagicVisualSpec>().ToArray();
        var visual = worldCampaign.BuildBattleVisualProfile(players, setup.Configuration.EnemyTeamId, palette, background, spells);
        if (visual.Players.Any(player => string.IsNullOrEmpty(player.PlayerSprite.ResourcePath))
            || visual.Teams[setup.Configuration.EnemyTeamId].EnemySlots.Any(enemy => !enemy.IsEmpty
                && string.IsNullOrEmpty(enemy.EnemySprite?.ResourcePath)))
            throw new InvalidDataException("Battle presentation requires native fighter and enemy sprites; fallback visuals are forbidden.");
        visual.RequireReferencePresentation();
        visual.RequireUiSprite();
        var configuration = setup.Configuration;
        presentationRequest = new(Guid.NewGuid(), setup.State.Script.Caller, new("presentation", "L0000", 0),
            configuration.EnemyTeamId, configuration.IsBoss, configuration.NextAddress, configuration.LossAddress,
            configuration.FleeAddress, session.Setup, data, session);
        var audio = new AudioStateMachine(loggerFactory: ActiveLoggerFactory);
        worldPalette = dynamicPalette = palette;
        presentationPalette = paletteResource;
        worldAppliedPaletteId = paletteResource.PaletteId;
        worldAppliedNightPalette = paletteResource.SelectedLighting == "night";
        BeginNativeBattlePresentation(presentationRequest, palette, visual, audio, new IndexedCanvas64K(), 0);
        if (ResourceLoader.Exists(selected.CutsceneManifest)) worldCutsceneManifest = NativeCutsceneManifest.Load(selected.CutsceneManifest);
        InitializeAudioHost(audio, ResourceLoader.Exists(selected.AudioManifest) ? selected.AudioManifest : null);
        if (selected.BattleExportDirectory is not null) ExportAcceptedBattleSetup(presentationRequest);
        SelectedLanguage = selected.Language;
        PresentPrivateBattleScreenEffects(0);
        HoldBattlePresentationCheckpoint();
        MainLog.BattlePresentationStarted(logger, BattlePresentationSetupSource ?? "unknown", data.DataVersion);
        ProtocolOutput.WriteLine("PAL_GAME_READY:Core ready");
    }

    private PaletteRgb[] PresentationPalette(int paletteId, bool night)
    {
        PalPalette? resource = null;
        if (presentationNativeMetadata is { } metadata)
        {
            var bindings = night ? metadata.NightPaletteUris : metadata.PaletteUris;
            if (bindings.TryGetValue(paletteId, out string uri))
            {
                NativeContentDependencies.ValidateUri(uri);
                resource = ResourceLoader.Load<PalPalette>(uri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep);
            }
        }
        else resource = presentationPalette;
        if (resource is null || resource.PaletteId != paletteId || resource.Rgb.Length != 768
            || (resource.SelectedLighting == "night") != night)
            throw new InvalidDataException("Battle presentation script palette is not bound by the selected native input.");
        return Enumerable.Range(0, 256).Select(i => new PaletteRgb(resource.Rgb[i * 3], resource.Rgb[i * 3 + 1], resource.Rgb[i * 3 + 2])).ToArray();
    }

    private static string ReadPresentationFile(string path)
    {
        string full = Path.GetFullPath(path, ProjectSettings.GlobalizePath("res://"));
        if (!full.Replace('\\', '/').Split('/').Contains(".artifacts", StringComparer.Ordinal))
            throw new InvalidDataException("Battle presentation JSON must stay in a local .artifacts directory.");
        try { return File.ReadAllText(full, System.Text.Encoding.UTF8); }
        catch (IOException error) { throw new InvalidDataException("Battle presentation local input file cannot be read.", error); }
        catch (UnauthorizedAccessException error) { throw new InvalidDataException("Battle presentation local input file cannot be read.", error); }
    }

    private void ProcessBattlePresentation()
    {
        if (BattlePresentationCompleted) return;
        var plan = presentationPlan!;
        if (++BattlePresentationUpdates > plan.MaxUpdates)
            throw new InvalidOperationException("Battle presentation exceeded its declared update budget.");
        presentationTicks = unchecked(presentationTicks + (uint)plan.StepMilliseconds);
        var session = presentationRequest!.Session;
        if (WorldBattleMode == StoryBattlePresentation.AttackMenu && session.Current.SelectingPlayerIndex is not null)
        {
            if (presentationRoundIndex == plan.Rounds.Count)
            {
                CompleteBattlePresentationSequence();
                return;
            }
            var round = plan.Rounds[presentationRoundIndex++];
            if (round.Round != session.Current.Round)
                throw new InvalidOperationException("Battle presentation command round diverged from its accepted input.");
            foreach (var command in round.Commands) session.Select(command);
            WorldBattleMode = StoryBattlePresentation.Resolving;
        }
        ProcessWorldBattleIfActive();
    }

    private void CompleteBattlePresentationSequence()
    {
        var session = presentationRequest!.Session;
        if (session.PendingPause is not null || session.EventHash != presentationExpectedHash)
            throw new InvalidOperationException("Battle presentation did not complete every declared action and receipt.");
        if (presentationCheckpointIndex < presentationPlan!.Checkpoints.Count
            && presentationPlan.Checkpoints[presentationCheckpointIndex].Stage != "complete")
            throw new InvalidOperationException("Battle presentation finished before a declared native checkpoint was observed.");
        BattlePresentationCompleted = true;
        MainLog.BattlePresentationCompleted(logger, presentationPlan!.EndCondition, presentationPlan.InputSource);
    }

    private void HoldBattlePresentationCheckpoint()
    {
        if (BattlePresentationPendingCheckpoint is not null || presentationPlan is null
            || presentationCheckpointIndex >= presentationPlan.Checkpoints.Count) return;
        var point = presentationPlan.Checkpoints[presentationCheckpointIndex];
        var spell = worldBattleView?.DrawSnapshot.ActiveSpell;
        bool matched = point.Stage switch
        {
            "ready" => BattlePresentationUpdates == 0,
            "complete" => BattlePresentationCompleted,
            "fire" => spell is { IsCompleted: false, FireEffectId: >= 0 } && spell.Anchors.Count > 0 && spell.FireFrameIndex == point.Frame,
            "summon" => spell is { IsCompleted: false, SummonChunkIndex: >= 0, SummonColorShift: false }
                && spell.SummonFrameIndex == point.Frame,
            _ => false
        };
        // A summoned follow-up has its own visual object; selectors retain the accepted action's identity.
        if (!matched || (point.MagicObjectId is int magic && worldBattleAction?.MagicObjectId != magic)) return;
        if (point.Round is int round && presentationRequest!.Session.Current.Round != round) return;
        if (point.ActionOrdinal is int ordinal && presentationRequest!.Session.Events.Count(item =>
            item.Kind == "action" && item.Sequence <= BattlePresentationActionSequence) != ordinal) return;
        BattlePresentationPendingCheckpoint = point.Name;
    }

    private void HandleBattlePresentationKey(InputEventKey key)
    {
        if (BattlePresentationPendingCheckpoint is not null)
        {
            if (key.Pressed && !key.Echo && IsConfirmKey(key))
            {
                BattlePresentationPendingCheckpoint = null;
                presentationCheckpointIndex++;
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        HandlePrivateBattleAnyKey(key);
    }
}
#endif
