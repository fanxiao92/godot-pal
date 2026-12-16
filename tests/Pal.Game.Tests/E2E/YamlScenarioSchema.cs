using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using YamlDotNet.RepresentationModel;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Pal.Game.Tests.E2E;

public sealed class YamlScenarioDocument
{
    public string Name { get; set; } = "";
    public string Version { get; set; } = "1";
    public string Description { get; set; } = "";
    public int TimeoutSeconds { get; set; } = 90;
    /// <summary>Explicit default capacity for each phase, shared by all its sessions.</summary>
    public int? BattleCapacity { get; set; }
    public double TolerancePercent { get; set; } = 1.0;
    /// <summary>When false, capture steps run L3 pixel inspection and write Diagnostic Bundle without failing on missing golden images (for pre-L4 review runs).</summary>
    public bool RequireGolden { get; set; } = true;
    /// <summary>Explicit Layer C consumed-asset domain contracts covered by this scenario (any non-empty combination of title, menu, battle).</summary>
    public List<string> ConsumedAssetsProfiles { get; set; } = new();
    /// <summary>When true, YamlE2ERunner executes each session via ScriptedYamlPolicy + GameplayDriver.</summary>
    public bool UsePolicyDriver { get; set; } = false;
    /// <summary>Optional checkpoint directory override for segment checkpoint relay.</summary>
    public string? CheckpointDir { get; set; }

    /// <summary>
    /// Optional multi-process phases. When non-empty, Pal.Build invokes one separate
    /// dotnet test process per phase (passing PAL_E2E_PHASE_INDEX=0, 1, ...).
    /// When empty, Sessions (or top-level Args/Steps) run in a single process.
    /// </summary>
    public List<YamlScenarioPhase> Phases { get; set; } = new();

    /// <summary>Optional multi-session list inside a single process (e.g. zh-Hans then en).</summary>
    public List<YamlScenarioSession> Sessions { get; set; } = new();

    /// <summary>Single-session structured runtime configuration fields.</summary>
    public string? AssetRootUri { get; set; }
    public bool TitleMenu { get; set; }
    public string? Language { get; set; }
    public string? SaveDirectory { get; set; }
    public string? SettingsPath { get; set; }
    public ulong? BattleSeed { get; set; }

    public string? SaveNamespace { get; set; }
    public bool CleanupSaveBefore { get; set; }
    public bool CleanupSaveAfter { get; set; }
    public List<YamlScenarioStep> Steps { get; set; } = new();

    public static YamlScenarioDocument Parse(string yamlText)
    {
        var stream = new YamlStream();
        using (var reader = new StringReader(yamlText)) stream.Load(reader);
        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode document)
            throw new InvalidDataException("An E2E scenario must contain one YAML mapping document.");
        ValidateBudgetScalar(document, "timeoutSeconds", 1);
        ValidateBudgetScalar(document, "battleCapacity", 0);
        if (document.Children.TryGetValue(new YamlScalarNode("phases"), out var phases))
        {
            if (phases is not YamlSequenceNode sequence) throw new InvalidDataException("phases must be a YAML sequence.");
            foreach (var node in sequence.Children)
            {
                if (node is not YamlMappingNode phase) throw new InvalidDataException("Each E2E phase must be a YAML mapping.");
                ValidateBudgetScalar(phase, "battleCapacity", 0);
            }
        }
        var deserializer = new DeserializerBuilder()
            .WithNamingConvention(CamelCaseNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();
        var parsed = deserializer.Deserialize<YamlScenarioDocument>(yamlText)
            ?? throw new System.IO.InvalidDataException("YAML scenario deserialized to null.");
        ValidateStepContracts(parsed);
        if (parsed.ConsumedAssetsProfiles is { Count: > 0 })
        {
            foreach (string profile in parsed.ConsumedAssetsProfiles)
            {
                if (profile is null || !(string.Equals(profile, "title", System.StringComparison.OrdinalIgnoreCase)
                    || string.Equals(profile, "menu", System.StringComparison.OrdinalIgnoreCase)
                    || string.Equals(profile, "battle", System.StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidDataException($"Unsupported consumedAssetsProfiles entry '{profile}'. Expected one of: title, menu, battle.");
                }
            }
        }
        return parsed;
    }

    private static readonly Regex LastOutcomeWonRegex = new(
        @"\b(?:worldBattle|battle)\.lastOutcome\s*==\s*Won\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex WalkToBattleActiveRegex = new(
        @"\b(?:worldBattle|battle)\.active\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static void ValidateStepContracts(YamlScenarioDocument doc)
    {
        IEnumerable<YamlScenarioStep> AllSteps()
        {
            foreach (var s in doc.Steps) yield return s;
            foreach (var session in doc.Sessions)
                foreach (var s in session.Steps) yield return s;
            foreach (var phase in doc.Phases)
            {
                foreach (var s in phase.Steps) yield return s;
                foreach (var session in phase.Sessions)
                    foreach (var s in session.Steps) yield return s;
            }
        }

        int index = 0;
        foreach (var step in AllSteps())
        {
            index++;
            string action = step.Action?.Trim() ?? "";
            if ((string.Equals(action, "world_battle_rounds", StringComparison.OrdinalIgnoreCase)
                 || string.Equals(action, "battle_attack_rounds", StringComparison.OrdinalIgnoreCase))
                && !string.IsNullOrWhiteSpace(step.Condition)
                && LastOutcomeWonRegex.IsMatch(step.Condition)
                && !string.Equals(step.BattleGoal?.Trim(), "win", StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    $"Scenario '{doc.Name}' step #{index} ('{action}') requires 'lastOutcome == Won' in condition " +
                    $"but declares battleGoal='{step.BattleGoal ?? "<default>"}'. Set 'battleGoal: win' explicitly " +
                    "so battles with a loss branch cannot settle as Lost.");
            }

            if (string.Equals(action, "walk_to", StringComparison.OrdinalIgnoreCase)
                && step.AutoBattleOnEncounter
                && string.IsNullOrWhiteSpace(step.BattleGoal))
            {
                throw new InvalidDataException(
                    $"Scenario '{doc.Name}' step #{index} ('walk_to') enables 'autoBattleOnEncounter: true' " +
                    "without an explicit 'battleGoal'. Set 'battleGoal: win-or-escape' (or 'win') explicitly.");
            }

            if (string.Equals(action, "walk_to", StringComparison.OrdinalIgnoreCase)
                && step.AutoBattleOnEncounter
                && !string.IsNullOrWhiteSpace(step.Condition)
                && WalkToBattleActiveRegex.IsMatch(step.Condition))
            {
                throw new InvalidDataException(
                    $"Scenario '{doc.Name}' step #{index} ('walk_to') enables 'autoBattleOnEncounter: true' " +
                    "while referencing 'worldBattle.active' or 'battle.active' in condition, which skips auto-battle " +
                    "solving and deadlocks. Remove the battle.active token from walk_to.condition or disable autoBattleOnEncounter.");
            }
        }
    }

    private static void ValidateBudgetScalar(YamlMappingNode mapping, string key, int minimum)
    {
        if (!mapping.Children.TryGetValue(new YamlScalarNode(key), out var node)) return;
        if (node is not YamlScalarNode scalar || !int.TryParse(scalar.Value, NumberStyles.Integer,
            CultureInfo.InvariantCulture, out int value) || value < minimum)
            throw new InvalidDataException($"{key} must be a decimal integer in the supported nonnegative milliseconds scope.");
    }

    public List<YamlScenarioSession> ResolveSessionsForPhase(int phaseIndex)
    {
        if (Phases.Count > 0)
        {
            if (phaseIndex < 0 || phaseIndex >= Phases.Count)
                throw new System.ArgumentOutOfRangeException(nameof(phaseIndex), $"Phase index {phaseIndex} out of range (0..{Phases.Count - 1}).");
            var phase = Phases[phaseIndex];
            if (phase.Sessions.Count > 0) return phase.Sessions;
            return new List<YamlScenarioSession>
            {
                new()
                {
                    Name = string.IsNullOrWhiteSpace(phase.Name) ? $"phase-{phaseIndex}" : phase.Name,
                    AssetRootUri = phase.AssetRootUri ?? AssetRootUri,
                    TitleMenu = phase.TitleMenu ?? TitleMenu,
                    Language = phase.Language ?? Language,
                    SaveDirectory = phase.SaveDirectory ?? SaveDirectory,
                    SettingsPath = phase.SettingsPath ?? SettingsPath,
                    BattleSeed = phase.BattleSeed ?? BattleSeed,
                    SaveNamespace = phase.SaveNamespace,
                    CleanupSaveBefore = phase.CleanupSaveBefore,
                    CleanupSaveAfter = phase.CleanupSaveAfter,
                    Steps = phase.Steps
                }
            };
        }

        if (Sessions.Count > 0) return Sessions;
        return new List<YamlScenarioSession>
        {
            new()
            {
                Name = Name,
                AssetRootUri = AssetRootUri,
                TitleMenu = TitleMenu,
                Language = Language,
                SaveDirectory = SaveDirectory,
                SettingsPath = SettingsPath,
                BattleSeed = BattleSeed,
                SaveNamespace = SaveNamespace,
                CleanupSaveBefore = CleanupSaveBefore,
                CleanupSaveAfter = CleanupSaveAfter,
                Steps = Steps
            }
        };
    }

    public PlaytestRunBudget CreateRunBudget(int phaseIndex, ulong startedAt)
    {
        _ = ResolveSessionsForPhase(phaseIndex);
        int? capacity = Phases.Count > 0 ? Phases[phaseIndex].BattleCapacity ?? BattleCapacity : BattleCapacity;
        if (capacity is null || capacity < 0)
            throw new System.IO.InvalidDataException($"Scenario '{Name}' phase {phaseIndex} requires an explicit nonnegative battleCapacity.");
        try
        {
            var budget = new PlaytestRunBudget(startedAt, checked(System.Math.Max(10, TimeoutSeconds) * 1000), capacity.Value);
            _ = budget.RequiredSessionTimeoutMilliseconds;
            return budget;
        }
        catch (System.OverflowException error)
        {
            throw new System.IO.InvalidDataException("The declared phase budget exceeds the supported VSTest milliseconds range.", error);
        }
    }
}

public sealed class YamlScenarioPhase
{
    public string Name { get; set; } = "";
    public int? BattleCapacity { get; set; }
    public List<YamlScenarioSession> Sessions { get; set; } = new();
    public string? AssetRootUri { get; set; }
    public bool? TitleMenu { get; set; }
    public string? Language { get; set; }
    public string? SaveDirectory { get; set; }
    public string? SettingsPath { get; set; }
    public ulong? BattleSeed { get; set; }
    public string? SaveNamespace { get; set; }
    public bool CleanupSaveBefore { get; set; }
    public bool CleanupSaveAfter { get; set; }
    public List<YamlScenarioStep> Steps { get; set; } = new();
}

public sealed class YamlScenarioSession
{
    public string Name { get; set; } = "";
    public string? AssetRootUri { get; set; }
    public bool TitleMenu { get; set; }
    public string? Language { get; set; }
    public string? SaveDirectory { get; set; }
    public string? SettingsPath { get; set; }
    public ulong? BattleSeed { get; set; }
    public string? SaveNamespace { get; set; }
    public bool CleanupSaveBefore { get; set; }
    public bool CleanupSaveAfter { get; set; }
    public List<YamlScenarioStep> Steps { get; set; } = new();
}

public sealed class YamlScenarioStep
{
    /// <summary>
    /// Supported actions: wait, key_tap, key_hold, advance_dialogue,
    /// battle_attack_rounds, assert, capture, probe_dump, seed_save,
    /// set_wave, set_shake, set_night_palette, apply_color_fade,
    /// backup_screen, restore_screen, set_fade_step,
    /// audio_play_bgm, audio_play_sfx, audio_stop_bgm,
    /// play_rng, rng_dialog_backup, rng_restore_and_clear,
    /// trigger_ending, advance_ending.
    /// </summary>
    public string Action { get; set; } = "";
    public string? Name { get; set; }
    public string? Key { get; set; }
    public string? Condition { get; set; }
    public List<string> Assertions { get; set; } = new();
    public int TimeoutMs { get; set; } = 15000;
    public int HoldUpdates { get; set; } = 0;
    public int? SourceStepIndex { get; set; }
    public int HoldMs { get; set; } = 0;
    public int Repeat { get; set; } = 1;
    public int MaxRounds { get; set; } = 250;
    public int BattleTimeoutMs { get; set; } = 3_600_000;
    public string? BattleGoal { get; set; }
    public int SettleFrames { get; set; } = 2;
    public double? TolerancePercent { get; set; }
    public int Level { get; set; } = 0;
    public int Progression { get; set; } = 0;
    public int OffsetY { get; set; } = 0;
    public bool Night { get; set; } = false;
    public int ColorIndex { get; set; } = 0;
    public int Step { get; set; } = -1;
    public int BgmId { get; set; } = 0;
    public int SfxId { get; set; } = 0;
    public bool Loop { get; set; } = true;
    public double FadeSeconds { get; set; } = 0.0;
    // M9-B (#316) cutscene / ending / battle spell VFX step parameters:
    public int RngId { get; set; } = 0;
    public int StartFrame { get; set; } = 0;
    public int EndFrame { get; set; } = 4;
    public int SpeedFps { get; set; } = 16;
    public int StepMs { get; set; } = 250;
    public int EffectId { get; set; } = 0;
    public int SummonChunk { get; set; } = 0;
    public string? MagicType { get; set; }
    public bool CasterIsPlayer { get; set; } = true;
    public int TargetSlot { get; set; } = 0;
    public int Shake { get; set; } = 0;
    public int Wave { get; set; } = 0;
    public bool KeepEffect { get; set; } = false;
    public int LayerOffset { get; set; } = 0;
    public string? FireEffectUri { get; set; }
    public string? SummonSpriteUri { get; set; }
    public string? EffectSpriteUri { get; set; }
    // M10-B1 (#342) seed_save step parameters:
    public string? Template { get; set; }
    public int Slot { get; set; } = 1;
    public string? ContentIdentity { get; set; }
    public string? SaveNamespace { get; set; }
    // M12-2 (#376) L3 pixel inspection & Diagnostic Bundle metadata:
    public bool AllowBlackFrame { get; set; } = false;
    public bool? RequireGolden { get; set; }
    public string? ExpectedGoal { get; set; }
    public string? SegmentName { get; set; }
    // M12-3 (#377) C1 high-level primitives & Segment Checkpoint relay parameters:
    public bool ConfirmYes { get; set; } = true;
    public string? ShopAction { get; set; }
    public int ItemIndex { get; set; } = 0;
    public int TargetX { get; set; } = 0;
    public int TargetY { get; set; } = 0;
    public bool InteractOnArrival { get; set; } = false;
    public bool AutoBattleOnEncounter { get; set; } = false;
    public string? CheckpointName { get; set; }
    public string? CheckpointDir { get; set; }
    public int? ObjectId { get; set; }
}
