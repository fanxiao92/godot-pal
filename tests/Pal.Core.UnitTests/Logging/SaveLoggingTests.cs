using System.Collections.ObjectModel;
using Microsoft.Extensions.Logging;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Core.State;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class SaveLoggingTests
{
    [Fact]
    public void ExplorationSaveGate_and_restore_plans_log_capture_rejection_and_restore_events()
    {
        var loggerFactory = new FakeLoggerFactory();
        var (rules, leader, roles, inventory, cash, world) = CreateMinimalWorld();
        var gate = new ExplorationSaveGate(roles, inventory, cash, world, loggerFactory: loggerFactory);
        gate.NotifyProductionUpdateCommitted();

        var menu = CreateSystemMenu(roles);

        // 1. Rejection when menu is not at SystemMenu
        var rejected = gate.TryCapture(
            gate.CreateRequest(),
            new ExplorationSaveActivity(Battle: null, Trigger: null, Dialogue: null, Menu: menu),
            saveSlot: 1,
            savedTimes: 1,
            contentIdentity: "test-content");
        Assert.False(rejected.Captured);
        Assert.Equal(ExplorationSaveRejection.MenuLayerNotSavable, rejected.Rejection);

        // 2. Capture when menu is at SystemMenu
        menu.Open();
        menu.Press(ExplorationMenuKey.Down);
        menu.Press(ExplorationMenuKey.Confirm);
        menu.Press(ExplorationMenuKey.Confirm);
        Assert.Equal(ExplorationMenuMode.SystemMenu, menu.Mode);

        var captured = gate.TryCapture(
            gate.CreateRequest(),
            new ExplorationSaveActivity(Battle: null, Trigger: null, Dialogue: null, Menu: menu),
            saveSlot: 1,
            savedTimes: 1,
            contentIdentity: "test-content");
        Assert.True(captured.Captured);
        var save = captured.Save!;

        // 3. PlayerSaveRestorePlan.Build (success)
        var restoreContent = new PlayerSaveRestoreContent(
            EquipmentObjects: new Dictionary<int, BattleEquipmentObject>(),
            MagicObjects: new HashSet<int>(),
            ItemObjects: new HashSet<int>(),
            PoisonLevels: new Dictionary<int, int>());
        var roleCandidate = PlayerSaveRestorePlan.Build(save, restoreContent, loggerFactory: loggerFactory);

        // 4. PlayerSaveWorldRestorePlan.BuildWorld (success + mismatch rejection)
        var worldContent = new PlayerSaveWorldRestoreContent(
            SceneId: 1,
            SceneRules: rules,
            LeaderIdentity: leader);
        var worldCandidate = PlayerSaveWorldRestorePlan.BuildWorld(save, worldContent, roleCandidate, loggerFactory: loggerFactory);
        Assert.NotNull(worldCandidate.World);

        var mismatchedWorldContent = worldContent with { SceneId = 99 };
        Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildWorld(save, mismatchedWorldContent, roleCandidate, loggerFactory: loggerFactory));

        var gateCategory = typeof(ExplorationSaveGate).FullName!;
        var rolePlanCategory = typeof(PlayerSaveRestorePlan).FullName!;
        var worldPlanCategory = typeof(PlayerSaveWorldRestorePlan).FullName!;

        Assert.Contains(loggerFactory.Events, e =>
            e.Category == gateCategory
            && e.Level == LogLevel.Warning
            && e.EventId.Name == "SaveRejected"
            && Equals(e.Properties["Rejection"], ExplorationSaveRejection.MenuLayerNotSavable));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == gateCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "SaveCaptured"
            && Equals(e.Properties["SaveSlot"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == rolePlanCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "SaveRoleRestoreBuilt"
            && Equals(e.Properties["SaveSlot"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == worldPlanCategory
            && e.Level == LogLevel.Information
            && e.EventId.Name == "SaveWorldRestoreBuilt"
            && Equals(e.Properties["SceneId"], 1));
        Assert.Contains(loggerFactory.Events, e =>
            e.Category == worldPlanCategory
            && e.Level == LogLevel.Warning
            && e.EventId.Name == "SaveWorldRestoreRejected");
    }

    private static ExplorationMenuSession CreateSystemMenu(RoleLiveState roles)
    {
        var equipment = BattleEquipmentState.Initialize(
            Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<int>)[0, 0, 0, 0, 0, 0]).ToArray(),
            new Dictionary<int, BattleEquipmentObject>());
        var expTable = Enumerable.Range(0, 100).Select(i => i == 0 ? 0 : i * 10).ToArray();
        var growth = new Dictionary<int, ClassicBattleGrowthData>
        {
            [0] = new(expTable, [])
        };
        var words = new Dictionary<int, string>
        {
            [ExplorationMenuSession.StatusEntryWord] = "状态",
            [ExplorationMenuSession.SystemEntryWord] = "系统",
            [ExplorationMenuSession.SaveItemWord] = "存档",
            [ExplorationMenuSession.LoadItemWord] = "读取",
            [60100] = "大侠",
        };
        return new ExplorationMenuSession(
            [
                new ExplorationMenuEntry(ExplorationMenuPage.Status, ExplorationMenuSession.StatusEntryWord),
                new ExplorationMenuEntry(ExplorationMenuPage.System, ExplorationMenuSession.SystemEntryWord),
            ],
            [new ExplorationMenuMember(0, 60100, false, 1, 1, 1, 1, 1)],
            roles,
            equipment,
            growth,
            words);
    }

    private static (StaticSceneRules Rules, StaticLeader Leader, RoleLiveState Roles, InventoryLiveState Inventory, CashLiveState Cash, DynamicEventWorld World) CreateMinimalWorld()
    {
        var rules = new StaticSceneRules(
            new SceneMap(10, new uint[16384], [new SceneFrame(0, 32, 15)]),
            []);
        var leader = new StaticLeader(
            160, 112, 0, 0, 0, 3,
            new SceneSprite(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30))));
        var xp = new BattleExperienceSnapshot(0, 1, 0);
        var hidden = new ReadOnlyDictionary<string, BattleExperienceSnapshot>(
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
            {
                ["health"] = xp, ["magic"] = xp, ["attack"] = xp, ["magicPower"] = xp,
                ["defense"] = xp, ["dexterity"] = xp, ["flee"] = xp
            });
        var roleSnapshots = Enumerable.Range(0, 6)
            .Select(id => new BattleRoleSnapshot(
                id, 1, 100, 100, 50, 50, xp, hidden,
                new int[6], new int[32], new int[9], 0, 20, 10, 10, 20, 10))
            .ToArray();
        var roles = new RoleLiveState(roleSnapshots);
        var inventory = new InventoryLiveState([]);
        var cash = new CashLiveState(100);
        var world = DynamicEventWorld.ForHost(rules, leader, sceneId: 1, onEnter: 0, onTeleport: 0, roles, [0]);
        return (rules, leader, roles, inventory, cash, world);
    }
}
