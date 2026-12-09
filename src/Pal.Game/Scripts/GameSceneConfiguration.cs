using Pal.Game.Map;
using System;
using System.IO;
using System.Linq;
using System.Globalization;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Core.Events;

namespace Pal.Game;

/// <summary>Validated, immutable selection shared by the process entry and embedded scenes.</summary>
public sealed partial class GameSceneConfiguration
{
#if DEBUG
    /// <summary>Explicit local diagnostic export, restricted to a repository .artifacts directory.</summary>
    public string? BattleExportDirectory { get; private set; }
    /// <summary>Local setup-only presentation selection. Absent from Release/ExportRelease.</summary>
    public BattlePresentationSelection? BattlePresentation { get; private init; }
#endif
    private GameSceneConfiguration(string root, string profile, bool staticAcceptance, string? dialogueProfile,
        string? battleProfile, string language)
    {
        Root = root; Profile = profile; StaticAcceptance = staticAcceptance;
        DialogueProfile = dialogueProfile; BattleProfile = battleProfile; Language = language;
    }

    /// <summary>Default prepared 98柔情版 native asset URIs produced by <c>./pal.ps1 assets prepare --scope full</c>.</summary>
    public const string DefaultWorldManifestUri = "res://Assets/T3Real/World/WorldManifest.tres";
    public const string DefaultDialogueDirectoryUri = "res://Assets/T3Real/Dialogue/Dialogue";
    public const string DefaultAudioManifestUri = "res://Assets/T3Real/Audio/PalAudioManifest.tres";
    public const string DefaultCutsceneManifestUri = "res://Assets/T3Real/Cutscenes/PalCutsceneManifest.tres";
    public const string DefaultVideoDirectoryUri = "res://Assets/T3Real/CutsceneVideos";
    public const string DefaultCampaignDataUri = "res://Assets/T3Real/CampaignData/PalCampaignData.tres";
    public const string DefaultBattleEnemySpritesUri = "res://Assets/T3Real/EnemySprites";
    public const string DefaultBattleFighterSpritesUri = "res://Assets/T3Real/FighterSprites";
    public const string DefaultBattleFireSpritesUri = "res://Assets/T3Real/FireEffects";
    public const string DefaultBattleEffectSpritesUri = "res://Assets/T3Real/EffectSprite";
    public const string DefaultBattleUiSpritesUri = "res://Assets/T3Real/UiSprite";
    public const string DefaultItemBitmapsUri = "res://Assets/T3Real/ItemBitmaps";

    /// <summary>True when selected via zero-argument default launch (M10-A10 #338) targeting the formal 98柔情版 title menu.</summary>
    public bool IsDefaultLaunch { get; private init; }
    internal string? StoryProfile { get; private init; }
    internal string? VisualProfile { get; private init; }
    /// <summary>The #52 no-combat dynamic-scene selection: a checked story profile run through
    /// DynamicEventSession instead of the battle story flow.</summary>
    internal string? DynamicProfile { get; private init; }
    /// <summary>The #291 M8 multi-scene runtime selection: a prepared PalWorldManifest.tres
    /// loaded directly with zero MKF and zero offline JSON.</summary>
    public string? WorldManifest { get; private init; }
    /// <summary>Optional native dialogue package directory (e.g. res://Assets/T3Real/Dialogue/Dialogue)
    /// for rendering bilingual dialogue in --world-manifest mode.</summary>
    public string? WorldDialogueDirectory { get; private init; }
    /// <summary>Optional native PalAudioManifest.tres URI (M9-5 #310) for runtime BGM/SFX playback
    /// with zero MKF and zero offline JSON.</summary>
    public string? AudioManifest { get; private init; }
    /// <summary>Optional native PalCutsceneManifest.tres URI (M9-9 #314) for runtime RNG/FBP/MGO cutscenes,
    /// title menu, and ending playback with zero MKF and zero offline JSON.</summary>
    public string? CutsceneManifest { get; private init; }
    /// <summary>Optional local res://Assets/... directory containing transcoded 1..6.ogv videos (M9-9 #314).</summary>
    public string? VideoDirectory { get; private init; }
    /// <summary>When true in --world-manifest mode, starts at the WIN95 intro sequence and Title Main Menu
    /// instead of jumping directly into New Game Scene 1 (preserving --world-manifest automation direct entry by default).</summary>
    public bool TitleMenu { get; private init; }
    /// <summary>Optional native PalCampaignData.tres URI (M10-A1/A4 #329/#332) for runtime battle,
    /// shop, growth, alchemy, and vocabulary tables in --world-manifest mode (zero JSON/MKF).</summary>
    public string? CampaignData { get; private init; }
    /// <summary>Optional native ABC.MKF enemy battle sprites directory (M10-A2/A4 #330/#332) containing Sprites/&lt;id&gt;.tres.</summary>
    public string? BattleEnemySprites { get; private init; }
    /// <summary>Optional native F.MKF fighter &amp; summon battle sprites directory (M10-A2/A4 #330/#332) containing Sprites/&lt;id&gt;.tres.</summary>
    public string? BattleFighterSprites { get; private init; }
    /// <summary>Optional native FIRE.MKF spell effect sprites directory containing Sprites/&lt;id&gt;.tres.</summary>
    public string? BattleFireSprites { get; private init; }
    /// <summary>Optional native DATA.MKF chunk 10 effect sprite directory containing Sprites/10.res.</summary>
    public string? BattleEffectSprites { get; private init; }
    /// <summary>Optional native DATA.MKF chunk 9 UI sprite directory containing Sprites/9.res.</summary>
    public string? BattleUiSprites { get; private init; }
    /// <summary>Optional native BALL.MKF item bitmaps directory (M10-A2/A4 #330/#332) containing Sprites/&lt;id&gt;.tres.</summary>
    public string? ItemBitmaps { get; private init; }
    internal ulong? BattleSeed { get; private init; }
    /// <summary>#224: the controlled user:// namespace the formal save chain writes its five
    /// manual slots into (default <c>user://saves</c>). A host-level directory selection like
    /// the battle seed — save content still never chooses a path; the slot number alone picks
    /// the file inside this one app-controlled namespace (#148 Story 53/Decision 21).</summary>
    internal string SaveDirectory { get; private init; } = "user://saves";
    /// <summary>M10-A11 (#339): controlled user://*.json file path for atomic desktop settings
    /// (default <c>user://settings.json</c>), completely decoupled from <see cref="SaveDirectory"/>.</summary>
    public string SettingsPath { get; private init; } = DesktopSettingsStorage.DefaultPath;
    internal string Root { get; }
    internal string Profile { get; }
    internal bool StaticAcceptance { get; }
    internal string? DialogueProfile { get; }
    public string? BattleProfile { get; }
    public string Language { get; }

    public static GameSceneConfiguration FromArguments(params string[] arguments)
    {
#if DEBUG
        if (arguments.Any(a => a.StartsWith("--battle-presentation-", StringComparison.Ordinal)))
            return ParseBattlePresentation(arguments);
        int exportIndex = Array.IndexOf(arguments, "--battle-export-directory");
        if (exportIndex >= 0)
        {
            if (arguments.Count(a => a == "--battle-export-directory") != 1 || exportIndex + 1 >= arguments.Length
                || arguments[exportIndex + 1].StartsWith("--", StringComparison.Ordinal))
                throw new InvalidDataException("Battle export requires exactly one directory value.");
            string directory = Battle.BattleSetupExporter.ValidateDirectory(arguments[exportIndex + 1]);
            var exportSelection = FromArguments(arguments.Where((_, i) => i != exportIndex && i != exportIndex + 1).ToArray());
            bool nativeWorldBattle = exportSelection.WorldManifest is not null && exportSelection.CampaignData is not null;
            if (!nativeWorldBattle && exportSelection.StoryProfile is null && exportSelection.BattleProfile is null)
                throw new InvalidDataException("Battle export requires native world campaign, story, or first-mandatory battle selection.");
            exportSelection.BattleExportDirectory = directory;
            return exportSelection;
        }
#endif
        if (arguments.Length == 0)
            return CreateDefault98TitleLaunch();

        if (arguments.Any(a => a.StartsWith("--world-", StringComparison.Ordinal) || a == "--title-menu"))
        {
            string? worldManifest = null, dialogueDirectory = null, audioManifest = null, cutsceneManifest = null, videoDirectory = null, language = null, saveDirectory = null, settingsPath = null, seedText = null;
            string? campaignData = null, battleEnemySprites = null, battleFighterSprites = null, battleFireSprites = null, battleEffectSprites = null, battleUiSprites = null, itemBitmaps = null;
            bool titleMenu = false;
            for (int i = 0; i < arguments.Length; )
            {
                if (arguments[i] == "--title-menu")
                {
                    if (titleMenu) throw new InvalidDataException("World runtime: duplicate --title-menu");
                    titleMenu = true;
                    i += 1;
                    continue;
                }
                if (i + 1 == arguments.Length || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new InvalidDataException("World runtime: missing value for " + arguments[i]);
                switch (arguments[i])
                {
                    case "--world-manifest" when worldManifest is null: worldManifest = arguments[i + 1]; break;
                    case "--dialogue-directory" when dialogueDirectory is null: dialogueDirectory = arguments[i + 1]; break;
                    case "--audio-manifest" when audioManifest is null: audioManifest = arguments[i + 1]; break;
                    case "--cutscene-manifest" when cutsceneManifest is null: cutsceneManifest = arguments[i + 1]; break;
                    case "--video-directory" when videoDirectory is null: videoDirectory = arguments[i + 1]; break;
                    case "--campaign-data" when campaignData is null: campaignData = arguments[i + 1]; break;
                    case "--battle-enemy-sprites" when battleEnemySprites is null: battleEnemySprites = arguments[i + 1]; break;
                    case "--battle-fighter-sprites" when battleFighterSprites is null: battleFighterSprites = arguments[i + 1]; break;
                    case "--battle-fire-sprites" when battleFireSprites is null: battleFireSprites = arguments[i + 1]; break;
                    case "--battle-effect-sprites" when battleEffectSprites is null: battleEffectSprites = arguments[i + 1]; break;
                    case "--battle-ui-sprites" when battleUiSprites is null: battleUiSprites = arguments[i + 1]; break;
                    case "--item-bitmaps" when itemBitmaps is null: itemBitmaps = arguments[i + 1]; break;
                    case "--story-language" when language is null: language = arguments[i + 1]; break;
                    case "--save-directory" when saveDirectory is null: saveDirectory = arguments[i + 1]; break;
                    case "--settings-path" when settingsPath is null: settingsPath = arguments[i + 1]; break;
                    case "--battle-seed" when seedText is null: seedText = arguments[i + 1]; break;
                    default: throw new InvalidDataException("World runtime: duplicate, mixed, or unknown " + arguments[i]);
                }
                i += 2;
            }
            if (worldManifest is null) throw new InvalidDataException("World runtime requires --world-manifest");
            NativeContentDependencies.ValidateUri(worldManifest);
            if (dialogueDirectory is not null) NativeContentDependencies.ValidateUri(dialogueDirectory);
            if (audioManifest is not null) NativeContentDependencies.ValidateUri(audioManifest);
            if (cutsceneManifest is not null) NativeContentDependencies.ValidateUri(cutsceneManifest);
            if (videoDirectory is not null) NativeContentDependencies.ValidateUri(videoDirectory);
            if (campaignData is not null) NativeContentDependencies.ValidateUri(campaignData);
            if (battleEnemySprites is not null) NativeContentDependencies.ValidateUri(battleEnemySprites);
            if (battleFighterSprites is not null) NativeContentDependencies.ValidateUri(battleFighterSprites);
            if (battleFireSprites is not null) NativeContentDependencies.ValidateUri(battleFireSprites);
            if (battleEffectSprites is not null) NativeContentDependencies.ValidateUri(battleEffectSprites);
            if (battleUiSprites is not null) NativeContentDependencies.ValidateUri(battleUiSprites);
            if (itemBitmaps is not null) NativeContentDependencies.ValidateUri(itemBitmaps);
            if (language is not (null or "zh-Hans" or "en")) throw new InvalidDataException("Story language must be zh-Hans or en");
            if (saveDirectory is not null && !PlayerSaveStorage.IsValidNamespace(saveDirectory))
                throw new InvalidDataException("Save directory must be a controlled relative user:// namespace");
            if (settingsPath is not null && !DesktopSettingsStorage.IsValidSettingsPath(settingsPath))
                throw new InvalidDataException("Settings path must be a controlled relative user://*.json file");
            ulong? seed = null;
            if (seedText is not null)
            {
                if (!ulong.TryParse(seedText, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                    throw new InvalidDataException("Battle seed must be an unsigned decimal ulong");
                seed = value;
            }
            return new("", "", false, null, null, language ?? "zh-Hans")
            {
                WorldManifest = worldManifest,
                WorldDialogueDirectory = dialogueDirectory,
                AudioManifest = audioManifest,
                CutsceneManifest = cutsceneManifest,
                VideoDirectory = videoDirectory,
                CampaignData = campaignData,
                BattleEnemySprites = battleEnemySprites,
                BattleFighterSprites = battleFighterSprites,
                BattleFireSprites = battleFireSprites,
                BattleEffectSprites = battleEffectSprites,
                BattleUiSprites = battleUiSprites,
                ItemBitmaps = itemBitmaps,
                TitleMenu = titleMenu,
                BattleSeed = seed,
                SaveDirectory = saveDirectory ?? "user://saves",
                SettingsPath = settingsPath ?? DesktopSettingsStorage.DefaultPath
            };
        }
        if (arguments.Any(a => a.StartsWith("--dynamic-", StringComparison.Ordinal)))
        {
            string? dynamicProfile = null, audioManifest = null, language = null;
            for (int i = 0; i < arguments.Length; i += 2)
            {
                if (i + 1 == arguments.Length || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new InvalidDataException("Dynamic scene: missing value for " + arguments[i]);
                switch (arguments[i])
                {
                    case "--dynamic-profile" when dynamicProfile is null: dynamicProfile = arguments[i + 1]; break;
                    case "--audio-manifest" when audioManifest is null: audioManifest = arguments[i + 1]; break;
                    case "--story-language" when language is null: language = arguments[i + 1]; break;
                    default: throw new InvalidDataException("Dynamic scene: duplicate, mixed, or unknown " + arguments[i]);
                }
            }
            if (dynamicProfile is null) throw new InvalidDataException("Dynamic scene requires --dynamic-profile");
            NativeContentDependencies.ValidateUri(dynamicProfile);
            if (audioManifest is not null) NativeContentDependencies.ValidateUri(audioManifest);
            if (language is not (null or "zh-Hans" or "en")) throw new InvalidDataException("Story language must be zh-Hans or en");
            return new("", "", false, null, null, language ?? "zh-Hans") { DynamicProfile = dynamicProfile, AudioManifest = audioManifest };
        }
        if (arguments.Any(a => a.StartsWith("--story-", StringComparison.Ordinal) || a.StartsWith("--battle-", StringComparison.Ordinal)))
        {
            string? story = null, visual = null, audioManifest = null, battleUiSprites = null, language = null, seedText = null, saveDirectory = null;
            for (int i = 0; i < arguments.Length; i += 2)
            {
                if (i + 1 == arguments.Length || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                    throw new InvalidDataException("Story: missing value for " + arguments[i]);
                switch (arguments[i])
                {
                    case "--story-profile" when story is null: story = arguments[i + 1]; break;
                    case "--battle-visual-profile" when visual is null: visual = arguments[i + 1]; break;
                    case "--audio-manifest" when audioManifest is null: audioManifest = arguments[i + 1]; break;
                    case "--battle-ui-sprites" when battleUiSprites is null: battleUiSprites = arguments[i + 1]; break;
                    case "--story-language" when language is null: language = arguments[i + 1]; break;
                    case "--battle-seed" when seedText is null: seedText = arguments[i + 1]; break;
                    case "--save-directory" when saveDirectory is null: saveDirectory = arguments[i + 1]; break;
                    default: throw new InvalidDataException("Story: duplicate, mixed, or unknown " + arguments[i]);
                }
            }
            if (story is null || visual is null) throw new InvalidDataException("Story requires both --story-profile and --battle-visual-profile");
            NativeContentDependencies.ValidateUri(story); NativeContentDependencies.ValidateUri(visual);
            if (audioManifest is not null) NativeContentDependencies.ValidateUri(audioManifest);
            if (battleUiSprites is not null) NativeContentDependencies.ValidateUri(battleUiSprites);
            if (language is not (null or "zh-Hans" or "en")) throw new InvalidDataException("Story language must be zh-Hans or en");
            if (saveDirectory is not null && !PlayerSaveStorage.IsValidNamespace(saveDirectory))
                throw new InvalidDataException("Save directory must be a controlled relative user:// namespace");
            ulong? seed = null;
            if (seedText is not null)
            {
                if (!ulong.TryParse(seedText, NumberStyles.None, CultureInfo.InvariantCulture, out ulong value))
                    throw new InvalidDataException("Battle seed must be an unsigned decimal ulong");
                seed = value;
            }
            return new("", "", false, null, null, language ?? "zh-Hans")
            { StoryProfile = story, VisualProfile = visual, AudioManifest = audioManifest, BattleUiSprites = battleUiSprites, BattleSeed = seed, SaveDirectory = saveDirectory ?? "user://saves" };
        }
        var selected = NativeSceneLoader.Arguments(arguments);
        return new(selected.Root, selected.Profile, selected.StaticAcceptance, selected.DialogueProfile, selected.BattleProfile, selected.Language);
    }

    /// <summary>Creates the formal no-argument 98柔情版 Intro &amp; Title Menu campaign configuration (M10-A10 #338).</summary>
    public static GameSceneConfiguration CreateDefault98TitleLaunch(
        string? worldManifest = null,
        string? dialogueDirectory = null,
        string? audioManifest = null,
        string? cutsceneManifest = null,
        string? videoDirectory = null,
        string? campaignData = null,
        string? battleEnemySprites = null,
        string? battleFighterSprites = null,
        string? battleFireSprites = null,
        string? battleEffectSprites = null,
        string? itemBitmaps = null,
        string language = "zh-Hans",
        string saveDirectory = "user://saves",
        string settingsPath = DesktopSettingsStorage.DefaultPath,
        string? battleUiSprites = null)
    {
        string resolvedWorld = worldManifest ?? DefaultWorldManifestUri;
        string resolvedDialogue = dialogueDirectory ?? DefaultDialogueDirectoryUri;
        string resolvedAudio = audioManifest ?? DefaultAudioManifestUri;
        string resolvedCutscene = cutsceneManifest ?? DefaultCutsceneManifestUri;
        string resolvedVideo = videoDirectory ?? DefaultVideoDirectoryUri;
        string resolvedCampaign = campaignData ?? DefaultCampaignDataUri;
        string resolvedEnemySprites = battleEnemySprites ?? DefaultBattleEnemySpritesUri;
        string resolvedFighterSprites = battleFighterSprites ?? DefaultBattleFighterSpritesUri;
        string resolvedFireSprites = battleFireSprites ?? DefaultBattleFireSpritesUri;
        string resolvedEffectSprites = battleEffectSprites ?? DefaultBattleEffectSpritesUri;
        string resolvedUiSprites = battleUiSprites ?? DefaultBattleUiSpritesUri;
        string resolvedItemBitmaps = itemBitmaps ?? DefaultItemBitmapsUri;

        NativeContentDependencies.ValidateUri(resolvedWorld);
        NativeContentDependencies.ValidateUri(resolvedDialogue);
        NativeContentDependencies.ValidateUri(resolvedAudio);
        NativeContentDependencies.ValidateUri(resolvedCutscene);
        NativeContentDependencies.ValidateUri(resolvedVideo);
        NativeContentDependencies.ValidateUri(resolvedCampaign);
        NativeContentDependencies.ValidateUri(resolvedEnemySprites);
        NativeContentDependencies.ValidateUri(resolvedFighterSprites);
        NativeContentDependencies.ValidateUri(resolvedFireSprites);
        NativeContentDependencies.ValidateUri(resolvedEffectSprites);
        NativeContentDependencies.ValidateUri(resolvedUiSprites);
        NativeContentDependencies.ValidateUri(resolvedItemBitmaps);
        if (language is not ("zh-Hans" or "en"))
            throw new InvalidDataException("Story language must be zh-Hans or en");
        if (!PlayerSaveStorage.IsValidNamespace(saveDirectory))
            throw new InvalidDataException("Save directory must be a controlled relative user:// namespace");
        if (!DesktopSettingsStorage.IsValidSettingsPath(settingsPath))
            throw new InvalidDataException("Settings path must be a controlled relative user://*.json file");

        return new("", "", false, null, null, language)
        {
            IsDefaultLaunch = true,
            WorldManifest = resolvedWorld,
            WorldDialogueDirectory = resolvedDialogue,
            AudioManifest = resolvedAudio,
            CutsceneManifest = resolvedCutscene,
            VideoDirectory = resolvedVideo,
            CampaignData = resolvedCampaign,
            BattleEnemySprites = resolvedEnemySprites,
            BattleFighterSprites = resolvedFighterSprites,
            BattleFireSprites = resolvedFireSprites,
            BattleEffectSprites = resolvedEffectSprites,
            BattleUiSprites = resolvedUiSprites,
            ItemBitmaps = resolvedItemBitmaps,
            TitleMenu = true,
            BattleSeed = null,
            SaveDirectory = saveDirectory,
            SettingsPath = settingsPath
        };
    }
}
