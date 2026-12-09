#if DEBUG
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Pal.Game.Resources;

namespace Pal.Game;

/// <summary>Only diagnostic files are JSON. All visual bindings remain native resources.</summary>
public sealed record BattlePresentationSelection(string? SetupPath, string? FixedDataPath, string PlanPath,
    string? NativeWorldMetadata = null);

public sealed partial class GameSceneConfiguration
{
    private static GameSceneConfiguration ParseBattlePresentation(string[] arguments)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        var allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "--battle-presentation-setup", "--battle-presentation-data", "--battle-presentation-plan",
            "--battle-presentation-native-template", "--battle-presentation-native-world", "--battle-export-directory",
            "--campaign-data", "--battle-enemy-sprites", "--battle-fighter-sprites", "--battle-fire-sprites",
            "--battle-effect-sprites", "--battle-ui-sprites", "--item-bitmaps", "--story-language",
            "--audio-manifest", "--cutscene-manifest", "--dialogue-directory"
        };
        for (int i = 0; i < arguments.Length; i += 2)
        {
            if (!allowed.Contains(arguments[i]) || options.ContainsKey(arguments[i]))
                throw new InvalidDataException("Battle presentation: duplicate, mixed, or unknown " + arguments[i]);
            if (i + 1 >= arguments.Length || string.IsNullOrWhiteSpace(arguments[i + 1])
                || arguments[i + 1].StartsWith("--", StringComparison.Ordinal))
                throw new InvalidDataException("Battle presentation: missing value for " + arguments[i]);
            options.Add(arguments[i], arguments[i + 1]);
        }
        string Required(string name) => options.TryGetValue(name, out string? value) ? value
            : throw new InvalidDataException("Battle presentation requires " + name);
        string Native(string name, string fallback)
        {
            string value = options.GetValueOrDefault(name, fallback);
            NativeContentDependencies.ValidateUri(value);
            return value;
        }
        string language = options.GetValueOrDefault("--story-language", "zh-Hans");
        if (language is not ("zh-Hans" or "en")) throw new InvalidDataException("Story language must be zh-Hans or en");
        bool native = options.ContainsKey("--battle-presentation-native-template");
        if (native && options.Keys.Any(key => key is "--battle-presentation-setup" or "--battle-presentation-data" or "--battle-presentation-plan")
            || !native && options.ContainsKey("--battle-presentation-native-world"))
            throw new InvalidDataException("Battle presentation setup and native-template inputs are mutually exclusive.");
        return new("", "", false, null, null, language)
        {
            BattlePresentation = native
                ? new(null, null, Required("--battle-presentation-native-template"), Native("--battle-presentation-native-world", DefaultWorldManifestUri))
                : new(Required("--battle-presentation-setup"), Required("--battle-presentation-data"), Required("--battle-presentation-plan")),
            BattleExportDirectory = options.TryGetValue("--battle-export-directory", out string? export)
                ? Battle.BattleSetupExporter.ValidateDirectory(export) : null,
            CampaignData = Native("--campaign-data", DefaultCampaignDataUri),
            BattleEnemySprites = Native("--battle-enemy-sprites", DefaultBattleEnemySpritesUri),
            BattleFighterSprites = Native("--battle-fighter-sprites", DefaultBattleFighterSpritesUri),
            BattleFireSprites = Native("--battle-fire-sprites", DefaultBattleFireSpritesUri),
            BattleEffectSprites = Native("--battle-effect-sprites", DefaultBattleEffectSpritesUri),
            BattleUiSprites = Native("--battle-ui-sprites", DefaultBattleUiSpritesUri),
            ItemBitmaps = Native("--item-bitmaps", DefaultItemBitmapsUri),
            WorldDialogueDirectory = Native("--dialogue-directory", DefaultDialogueDirectoryUri),
            CutsceneManifest = options.TryGetValue("--cutscene-manifest", out string? cutscene) ? Native("--cutscene-manifest", cutscene) : null,
            AudioManifest = options.TryGetValue("--audio-manifest", out string? audio) ? Native("--audio-manifest", audio) : null
        };
    }
}
#endif
