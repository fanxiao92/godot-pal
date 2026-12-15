using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

internal static class BattleResultAssertions
{
    /// <summary>Asserts full BattleResult equivalence while reporting only the first differing field/event
    /// instead of dumping hundreds of kilobytes of serialized JSON into test logs.</summary>
    internal static void AssertEquivalent(BattleResult? actual, BattleResult? expected, string? failureMessage = null)
    {
        string prefix = string.IsNullOrWhiteSpace(failureMessage) ? "" : failureMessage + " ";
        AssertThat(actual is not null).OverrideFailureMessage($"{prefix}Actual BattleResult is null.").IsTrue();
        AssertThat(expected is not null).OverrideFailureMessage($"{prefix}Expected BattleResult is null.").IsTrue();
        AssertThat(actual!.Outcome).OverrideFailureMessage($"{prefix}Outcome differs.").IsEqual(expected!.Outcome);
        AssertThat(actual.ScriptResultWord).OverrideFailureMessage($"{prefix}ScriptResultWord differs.").IsEqual(expected.ScriptResultWord);
        AssertThat(actual.BranchAddress).OverrideFailureMessage($"{prefix}BranchAddress differs.").IsEqual(expected.BranchAddress);
        AssertThat(actual.RandomState).OverrideFailureMessage($"{prefix}RandomState differs.").IsEqual(expected.RandomState);
        AssertThat(actual.ExperienceGranted).OverrideFailureMessage($"{prefix}ExperienceGranted differs.").IsEqual(expected.ExperienceGranted);
        AssertThat(actual.CashGranted).OverrideFailureMessage($"{prefix}CashGranted differs.").IsEqual(expected.CashGranted);
        AssertThat(actual.EventHash).OverrideFailureMessage($"{prefix}EventHash differs.").IsEqual(expected.EventHash);
        AssertThat(JsonSerializer.Serialize(actual.State))
            .OverrideFailureMessage($"{prefix}Final BattleStateSnapshot differs.")
            .IsEqual(JsonSerializer.Serialize(expected.State));
        AssertThat(JsonSerializer.Serialize(actual.Growth))
            .OverrideFailureMessage($"{prefix}VictorySettlement Growth differs.")
            .IsEqual(JsonSerializer.Serialize(expected.Growth));
        AssertThat(JsonSerializer.Serialize(actual.ScriptOutcomes))
            .OverrideFailureMessage($"{prefix}ScriptOutcomes differ.")
            .IsEqual(JsonSerializer.Serialize(expected.ScriptOutcomes));
        int count = Math.Min(actual.Events.Count, expected.Events.Count);
        for (int i = 0; i < count; i++)
        {
            string actualJson = JsonSerializer.Serialize(actual.Events[i]);
            string expectedJson = JsonSerializer.Serialize(expected.Events[i]);
            if (!string.Equals(actualJson, expectedJson, StringComparison.Ordinal))
            {
                AssertThat(actualJson)
                    .OverrideFailureMessage($"{prefix}First differing BattleEvent at index {i} (actual.Count={actual.Events.Count}, expected.Count={expected.Events.Count}).")
                    .IsEqual(expectedJson);
            }
        }
        AssertThat(actual.Events.Count)
            .OverrideFailureMessage($"{prefix}Events.Count differs after matching prefix.")
            .IsEqual(expected.Events.Count);
    }
}

#if DEBUG
internal static class AcceptedBattleExportAssertions
{
    internal sealed record Export(string SetupJson, string FixedJson, string SetupPath);

    internal static Export Read(Main main, TriggerBattleRequest request, string exportDirectory, int battleCount = 1)
    {
        var receipt = main.LastBattleSetupExport;
        AssertThat(receipt is not null).OverrideFailureMessage(
            "The first published accepted battle update must already have exported its actual Setup and Data.").IsTrue();
        AssertThat(ReferenceEquals(main.LastBattleSetup, request.Setup)).IsTrue();
        AssertThat(Path.IsPathRooted(receipt!.SetupPath)).IsFalse();
        AssertThat(Path.IsPathRooted(receipt.FixedDataPath)).IsFalse();
        AssertThat(receipt.SetupPath.StartsWith(exportDirectory + "/", StringComparison.Ordinal)).IsTrue();
        AssertThat(receipt.FixedDataPath.StartsWith(exportDirectory + "/", StringComparison.Ordinal)).IsTrue();
        var root = new DirectoryInfo(ProjectSettings.GlobalizePath("res://"));
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "GodotPal.sln"))) root = root.Parent;
        AssertThat(root is not null).IsTrue();
        string setupJson = File.ReadAllText(Path.Combine(root!.FullName, receipt.SetupPath));
        string fixedJson = File.ReadAllText(Path.Combine(root.FullName, receipt.FixedDataPath));
        AssertThat(Directory.GetFiles(Path.Combine(root.FullName, exportDirectory), "battle-*.json").Length).IsEqual(battleCount);
        AssertThat(BattleSetupJson.Serialize(BattleSetupJson.Deserialize(setupJson))).IsEqual(BattleSetupJson.Serialize(request.Setup));
        AssertThat(BattleSetupJson.Serialize(request.Session.Setup)).IsEqual(BattleSetupJson.Serialize(request.Setup));
        AssertThat(fixedJson).IsEqual(request.Data.ExportJson());
        AssertThat(BattleDataRepository.ImportJson(fixedJson).DataVersion).IsEqual(request.Setup.DataVersion);
        AssertThat(receipt.DataVersion).IsEqual(request.Setup.DataVersion);
        return new(setupJson, fixedJson, receipt.SetupPath);
    }

    // This mirrors the concrete first-closure test's Enter-only attack/first-alive target trace.
    // Battle events are observations, not an input recording.
    internal static void AssertFirstConfirmedAttacks(Export exported, BattleResult actual)
    {
        var offline = BattleSession.FromJsonPresented(exported.SetupJson, exported.FixedJson);
        for (int input = 0; input < 3000 && offline.Result is null; input++)
        {
            if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
            else if (offline.Current.Phase == ClassicBattlePhase.Selecting)
                offline.SelectAttack(offline.Current.SelectingPlayerIndex!.Value,
                    offline.Current.Enemies.First(enemy => enemy.Hp > 0).Slot);
            else AssertThat(offline.Advance()).IsTrue();
        }
        AssertThat(offline.Result is not null).IsTrue();
        AssertThat(offline.Result!.EventHash).IsEqual(actual.EventHash);
        BattleResultAssertions.AssertEquivalent(offline.Result, actual);
    }
}
#endif
