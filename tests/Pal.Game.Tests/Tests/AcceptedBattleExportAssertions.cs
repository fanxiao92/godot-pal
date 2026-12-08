#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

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
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "pal.ps1"))) root = root.Parent;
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
        var offline = BattleSession.FromJson(exported.SetupJson, exported.FixedJson);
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
        AssertThat(JsonSerializer.Serialize(offline.Result)).IsEqual(JsonSerializer.Serialize(actual));
    }
}
#endif
