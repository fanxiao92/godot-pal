using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class BattleDataRepositoryLoggingTests
{
    [Fact]
    public void BattleDataRepository_logs_construction_and_json_import_and_rejection()
    {
        var loggerFactory = new FakeLoggerFactory();
        var content = CreateMinimalContent();

        var repo = new BattleDataRepository(content, loggerFactory: loggerFactory);
        string exported = repo.ExportJson();

        var imported = BattleDataRepository.ImportJson(exported, loggerFactory: loggerFactory);
        Assert.Equal(repo.DataVersion, imported.DataVersion);

        Assert.Throws<InvalidDataException>(() => BattleDataRepository.ImportJson("{invalid", loggerFactory: loggerFactory));

        var category = typeof(BattleDataRepository).FullName!;
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Debug
            && e.EventId.Name == "BattleDataRepositoryInitialized"
            && Equals(e.Properties["DataVersion"], repo.DataVersion));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Information
            && e.EventId.Name == "BattleDataImported"
            && Equals(e.Properties["DataVersion"], repo.DataVersion));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == category
            && e.Level == LogLevel.Warning
            && e.EventId.Name == "BattleDataImportFailed");
    }

    private static TriggerBattleContent CreateMinimalContent()
    {
        var xp = new BattleExperienceSnapshot(0, 1, 0);
        var hidden = new ReadOnlyDictionary<string, BattleExperienceSnapshot>(
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
            {
                ["health"] = xp, ["magic"] = xp, ["attack"] = xp, ["magicPower"] = xp,
                ["defense"] = xp, ["dexterity"] = xp, ["flee"] = xp
            });
        var role = new BattleRoleSnapshot(
            0, 1, 100, 150, 50, 50, xp, hidden,
            new int[6], new int[32], new int[9], 0, 40, 20, 20, 100, 10);
        var expTable = Enumerable.Range(0, 100).Select(i => i == 0 ? 0 : i * 10).ToArray();
        var growth = new ClassicBattleGrowthData(expTable, []);
        return new TriggerBattleContent(
            role,
            new ClassicBattlePlayer(0, 100, 150, 40, 20, 100),
            growth,
            new Dictionary<int, ClassicBattleEnemy> { [18] = new(7, 0, 100, 20, 20, 20, 1) });
    }
}
