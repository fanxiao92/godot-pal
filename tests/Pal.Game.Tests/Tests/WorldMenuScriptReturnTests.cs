using System;
using System.Buffers.Binary;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Extract;
using Pal.Game.Battle;
using Pal.Game.Cutscene;
using Pal.Game.Editor;
using Pal.Game.Profiles;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldMenuScriptReturnTests
{
    [TestCase("zh-Hans", "合成草", "测试术", Timeout = 20000)]
    [TestCase("en", "Mint", "Pulse", Timeout = 20000)]
    public async Task Prepared_win95_words_prices_and_learned_magic_reach_new_game(string language, string item, string magic)
    {
        static void Word(byte[] bytes, int index, ushort value) =>
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(index * 2), value);

        var objects = new byte[7 * 14];
        Word(objects, 7 + 1, 37);
        Word(objects, 7 + 6, 32);
        Word(objects, 14, 1);
        Word(objects, 14 + 2, 5); // On success, reuse the shop's one-coin continuation.
        Word(objects, 14 + 3, 6); // On use, end without granting a coin.
        Word(objects, 14 + 6, 1);
        var stores = new byte[36];
        Word(stores, 9, 1);
        var roles = new byte[900];
        for (ushort r = 0; r < 6; r++)
        {
            Word(roles, 6 + r, r);
            Word(roles, 12 + r, (ushort)(r + 1));
            Word(roles, 36 + r, 1);
            Word(roles, 42 + r, 100);
            Word(roles, 48 + r, 50);
            Word(roles, 54 + r, 100);
            Word(roles, 60 + r, 50);
            Word(roles, 384 + r, 3);
        }
        Word(roles, 192, 2);
        var magics = new byte[64];
        Word(magics, 16 + 12, 8);
        var document = CampaignDataExporter.BuildFromChunks(objects, null, stores, new byte[70], new byte[10], roles,
            magics, new byte[12], new byte[20], new byte[40], new byte[100], new byte[200], [],
            "[BEGIN WORDS]\n1=合成草\n2=测试术\n[END WORDS]"u8.ToArray(),
            "[BEGIN WORDS]\n1=Mint\n2=Pulse\n[END WORDS]"u8.ToArray());
        CampaignDataExporter.ValidateDocument(document);
        string json = document.ToJsonString();
        string identity = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        var campaign = PrepareCampaignData.ParseCampaignData(json, identity);
        AssertThat(campaign.ObjectVariant).IsEqual("win95");
        using var fixture = ShopCampaign(1, false).WithSourceIdentity(identity)
            .WithRoles(rows => { rows.Clear(); rows.AddRange(campaign.Roles); }).Build();
        AssertThat(ResourceSaver.Save(campaign, fixture.CampaignDataUri)).IsEqual(Error.Ok);
        string saves = $"user://prepared-{fixture.Guid}";
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language, saves, titleMenu: true,
            battleSeed: 1, settingsPath: saves + "/settings.json"));
        var main = host.Main;
        await Press(host, Key.Enter);
        AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
        await Press(host, Key.Enter);
        await host.WaitFor(() => main.Dynamic is { BlocksSceneUpdates: false, World.EnteringScene: false }
            && main.ActiveWorldTransition is null, "new game accepts search");
        AssertThat(main.SelectedLanguage).IsEqual(language);
        await Press(host, Key.Enter);
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "open prepared store");
        AssertThat(main.Shop!.BuyRowsView()[0].Name).IsEqual(item);
        await BuyAndClose(host, 1, 37);
        await host.WaitFor(() => main.WorldCash!.Cash == 264 && !main.Dynamic!.BlocksSceneUpdates, "shop continuation");

        await Press(host, Key.Escape);
        var menu = main.Menu!;
        await Press(host, Key.Down);
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(ExplorationMenuPage.Magic);
        await Press(host, Key.Enter);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicList);
        AssertThat(menu.MagicListView().Single().Name).IsEqual(magic);
        await Press(host, Key.Enter);
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicTargets);
        AssertThat(main.RoleLiveState!.Roles[0].Mp).IsEqual(50);
        await Press(host, Key.Enter);
        AssertThat(main.RoleLiveState.Roles[0].Mp).IsEqual(42);
        AssertThat(main.WorldCash!.Cash).IsEqual(265u);
    }

    [TestCase(0, false, 201, 20)]
    [TestCase(1, false, 101, 100)]
    [TestCase(0, true, 201, 20)]
    [TestCase(1, true, 101, 100)]
    public async Task Search_and_direct_auto_buy_from_the_authored_row(int store, bool auto, int item, int price)
    {
        using var fixture = ShopCampaign(store, auto).Build();
        var content = NativeCampaignData.Load(fixture.CampaignDataUri, "en").BattleContent;
        AssertThat(content.Stores.ContainsKey(store)).IsTrue();
        AssertThat(content.Stores[store].Items[0]).IsEqual(item);
        AssertThat(content.ShopObjects[item].Price).IsEqual(price);

        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://shop-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var session = main.Dynamic!;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "search or direct auto opens shop");
        var script = session.Trigger;
        var request = (auto ? session.PendingAutoShopRequest : script?.PendingShopRequest)!;
        AssertThat((request.IsBuy, request.StoreId, request.Position.SourceAddress)).IsEqual((true, store, 4));
        bool Receipt(Guid id) => auto ? session.AcknowledgeAutoShop(id) : script!.AcknowledgeShop(id);
        AssertThat(Receipt(Guid.NewGuid())).IsFalse();
        await BuyAndClose(host, item, price, auto);
        AssertThat(Receipt(request.Id)).IsFalse();
        if (auto)
        {
            await Press(host, Key.Escape);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        }
        await host.WaitFor(() => main.WorldCash!.Cash == 301u - price && !session.BlocksSceneUpdates, "one post-shop coin");
        await host.AwaitUpdates(2);
        AssertThat(session.PendingAutoShopRequest).IsNull();
        AssertThat(main.WorldCash!.Cash).IsEqual((uint)(301 - price));
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        host.AssertHealthy();
    }

    [TestCase(0, 201)]
    [TestCase(1, 101)]
    public async Task Authored_zero_price_still_buys_one_item(int store, int item)
    {
        using var fixture = ShopCampaign(store, false)
            .WithObjects(objects => objects.Single(o => o.ObjectId == item).RawWords[1] = 0)
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://free-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        host.Tap(Key.Enter);
        await host.WaitFor(() => host.Main.Shop?.Mode == ExplorationShopMode.BuyList, "authored zero-price row");
        await BuyAndClose(host, item, 0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Empty_store_rejects_at_trigger_preflight_or_direct_auto_open(bool auto)
    {
        using var fixture = ShopCampaign(1, auto)
            .WithStores(stores => stores.Single(s => s.StoreId == 1).Items = new int[9])
            .Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://empty-{fixture.Guid}"));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var cash = main.WorldCash!;
        var bag = main.WorldInventory!;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || main.Shop?.Mode == ExplorationShopMode.BuyList, "empty store rejected");
        AssertThat(main.Failure!).Contains(auto ? "Store row 1 is not authored" : "showBuyMenu store 1 is not authored");
        AssertThat(cash.Cash).IsEqual(auto ? 300u : 0u);
        AssertThat(bag.GetAmount(101)).IsEqual(0);
    }

    [TestCase(false)]
    [TestCase(true)]
    public void Alchemy_row_without_a_price_word_is_not_a_buy_store(bool missingObject)
    {
        using var fixture = ShopCampaign(0, false)
            .WithObjects(objects =>
            {
                if (missingObject) objects.RemoveAll(o => o.ObjectId == 201);
                else objects.Single(o => o.ObjectId == 201).RawWords = [0];
            })
            .Build();
        var campaign = NativeCampaignData.Load(fixture.CampaignDataUri, "en");
        AssertThat(campaign.StoreZeroItems.ToArray()).ContainsExactly(201, 202, 203);
        AssertThat(campaign.BattleContent.Stores.ContainsKey(0)).IsFalse();
        AssertThat(campaign.BattleContent.Stores.ContainsKey(1)).IsTrue();
    }

    private static SyntheticCampaignBuilder ShopCampaign(int store, bool auto)
    {
        string dispatch = auto
            ? """{"label":"L0002","op":"setAutoEntry","eventObjectId":1,"entry":4,"next":"L0003","source":{"index":2,"opcode":36,"operands":[1,4,0]}}"""
            : """{"label":"L0002","op":"goto","to":"L0004","limit":0,"next":"L0003","source":{"index":2,"opcode":3,"operands":[4,0,0]}}""";
        return SyntheticCampaignFixture.Create().WithEventObject1Trigger(1).WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"changeCash","amount":300,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[300,0,0]}},
              {{{dispatch}}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"showBuyMenu","storeId":{{{store}}},"next":"L0005","source":{"index":4,"opcode":38,"operands":[{{{store}}},0,0]}},
              {"label":"L0005","op":"changeCash","amount":1,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """);
    }

    [TestCase(1, "default")]
    [TestCase(1, "cancel")]
    [TestCase(1, "yes")]
    [TestCase(0, "yes")]
    public async Task Menu_confirmation_only_opens_the_store_on_explicit_yes(int store, string choice)
    {
        using var fixture = ItemCampaign($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"confirmNoJump","to":"L0005","next":"L0002","source":{"index":1,"opcode":10,"operands":[5,0,0]}},
              {"label":"L0002","op":"showBuyMenu","storeId":{{{store}}},"next":"L0003","source":{"index":2,"opcode":38,"operands":[{{{store}}},0,0]}},
              {"label":"L0003","op":"changeCash","amount":1,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"advance","next":"L0005","source":{"index":4,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeCash","amount":7,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[7,0,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://confirm-{fixture.Guid}"));
        var main = host.Main;
        await UseItem(host);
        var script = main.ActiveWorldTriggerScript!;
        var confirm = main.PendingWorldConfirm!;
        AssertThat((confirm.YesAddress, confirm.NoAddress)).IsEqual((2, 5));
        AssertThat(main.WorldConfirmSelectionIsYes).IsFalse();
        if (choice != "default")
        {
            await Press(host, Key.Down);
            AssertThat(main.WorldConfirmSelectionIsYes).IsTrue();
        }
        await Press(host, choice == "cancel" ? Key.Escape : Key.Enter);
        AssertThat(script.AcknowledgeConfirm(confirm.Id, true)).IsFalse();
        AssertThat(main.WorldConfirmDialogActive).IsFalse();
        if (choice == "yes")
        {
            var request = script.PendingShopRequest!;
            AssertThat((request.Position.SourceAddress, request.StoreId)).IsEqual((2, store));
            AssertThat(script.AcknowledgeShop(confirm.Id)).IsFalse();
            await host.AwaitUpdates(1);
            AssertThat(main.Shop?.Mode).IsEqual(ExplorationShopMode.BuyList);
            AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(2);
            await BuyAndClose(host, store == 0 ? 201 : 101, store == 0 ? 20 : 100);
            AssertThat(script.AcknowledgeShop(request.Id)).IsFalse();
        }
        else AssertThat(main.Shop).IsNull();
        await CheckItemReturn(host, choice == "yes" ? 5 : 7);
        AssertThat(main.WorldCash!.Cash).IsEqual(choice != "yes" ? 307u : store == 0 ? 281u : 201u);
    }

    [TestCase(false, "won", 2, 121, Timeout = 25000)]
    [TestCase(false, "lost", 4, 7, Timeout = 25000)]
    [TestCase(false, "escaped", 6, 13, Timeout = 25000)]
    [TestCase(true, "won", 2, 121, Timeout = 25000)]
    [TestCase(true, "lost", 4, 7, Timeout = 25000)]
    [TestCase(true, "escaped", 6, 13, Timeout = 25000)]
    public async Task Battle_returns_to_the_requesting_script_once(bool fromMenu, string outcome, int branch, int gain)
    {
        using var fixture = BattleCampaign(outcome == "lost").Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://battle-{fixture.Guid}", battleSeed: 1));
        var main = host.Main;
        if (fromMenu) await UseItem(host);
        else
        {
            await host.AwaitUpdates(1);
            host.Tap(Key.Enter);
            await host.WaitFor(() => main.Dynamic!.Trigger?.PendingBattle is not null, "search issues battle");
        }
        var script = main.ActiveWorldTriggerScript!;
        var request = script.PendingBattle!;
        AssertThat(request.Position.SourceAddress).IsEqual(1);
        AssertThat(request.Caller).IsEqual(fromMenu ? 0 : 1);
        AssertThat(script.AcknowledgeBattle(request.Id, null)).IsFalse();
        var menuView = main.MenuView;
        await host.AwaitUpdates(1);
        AssertThat(main.WorldBattleActive).IsTrue();
        AssertThat(ReferenceEquals(main.WorldBattle, request.Session)).IsTrue();
        AssertThat(main.WorldBattleView!.Visible).IsTrue();
        if (fromMenu)
        {
            AssertThat(menuView!.Visible).IsFalse();
            AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(2);
        }
        AssertThat(main.WorldBattleMode).IsEqual(StoryBattlePresentation.AttackMenu);
        await Press(host, outcome switch { "lost" => Key.D, "escaped" => Key.Q, _ => Key.Enter });
        if (outcome == "won")
        {
            AssertThat(main.WorldBattleMode).IsEqual(StoryBattlePresentation.TargetMenu);
            await Press(host, Key.Enter);
        }
        while (main.WorldBattleActive)
        {
            if (main.WorldBattleMode == StoryBattlePresentation.Settlement) host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            host.AssertHealthy();
        }
        var result = request.Session.Result!;
        var expected = outcome switch { "lost" => ClassicBattlePhase.Lost, "escaped" => ClassicBattlePhase.Escaped, _ => ClassicBattlePhase.Won };
        AssertThat((result.Outcome, result.BranchAddress)).IsEqual((expected, branch));
        AssertThat(main.LastWorldBattleOutcome).IsEqual(expected);
        AssertThat(script.PendingBattle).IsNull();
        AssertThat(script.AcknowledgeBattle(Guid.NewGuid(), result)).IsFalse();
        AssertThat(script.AcknowledgeBattle(request.Id, result)).IsFalse();
        if (fromMenu)
        {
            await CheckItemReturn(host, branch + 2);
            AssertThat(ReferenceEquals(menuView, main.MenuView)).IsTrue();
            AssertThat(menuView!.Visible).IsTrue();
        }
        else
        {
            await host.WaitFor(() => !main.Dynamic!.BlocksSceneUpdates, "battle returns to exploration");
            AssertThat(main.Dynamic!.World.Objects.Single(o => o.Id == 1).TriggerEntry).IsEqual(branch + 2);
            await Press(host, Key.Escape);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        }
        AssertThat(main.WorldCash!.Cash).IsEqual((uint)((fromMenu ? 300 : 0) + gain));
        AssertThat(main.WorldBattlesCompleted).IsEqual(1);
        AssertThat(main.StoryCashGranted).IsEqual(outcome == "won" ? 120 : 0);
    }

    private static SyntheticCampaignBuilder BattleCampaign(bool defeat)
    {
        var builder = ItemCampaign("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":"L0004","isBoss":false,"fleeTarget":"L0006","next":"L0002","source":{"index":1,"opcode":7,"operands":[1,4,6]}},
              {"label":"L0002","op":"changeCash","amount":1,"to":"L0000","next":"L0003","source":{"index":2,"opcode":30,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"advance","next":"L0004","source":{"index":3,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0004","op":"changeCash","amount":7,"to":"L0000","next":"L0005","source":{"index":4,"opcode":30,"operands":[7,0,0]}},
              {"label":"L0005","op":"end","mode":"advance","next":"L0006","source":{"index":5,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0006","op":"changeCash","amount":13,"to":"L0000","next":"L0007","source":{"index":6,"opcode":30,"operands":[13,0,0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """).WithEventObject1Trigger(1);
        if (defeat)
        {
            builder.WithRoles(roles => { roles[0].Hp = 1; roles[0].Defense = 0; roles[0].Dexterity = 1; })
                .WithEnemies(enemies => { enemies[0].AttackStrength = 200; enemies[0].Dexterity = 200; });
        }
        return builder;
    }

    private static SyntheticCampaignBuilder ItemCampaign(string commands) => SyntheticCampaignFixture.Create()
        .WithCommandsJson(commands)
        .WithObjects(objects => objects.Single(o => o.ObjectId == 202).RawWords = [0, 30, 1, 0, 0, 0, 9]);

    private static async Task UseItem(WorldBoundaryHost host)
    {
        await host.AwaitUpdates(1);
        var main = host.Main;
        main.WorldCash!.Credit(300);
        main.WorldInventory!.AddItem(202, 2);
        await Press(host, Key.Escape);
        var menu = main.Menu!;
        AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertThat(menu.Entries.Any(e => e.Page == ExplorationMenuPage.Items)).IsTrue();
        for (int i = 0; i < menu.Entries.Count && menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.Items; i++)
        {
            int next = (menu.SelectedEntry + 1) % menu.Entries.Count;
            await Press(host, Key.Down);
            AssertThat(menu.SelectedEntry).IsEqual(next);
        }
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(ExplorationMenuPage.Items);
        await Press(host, Key.Enter);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Items);
        await Press(host, Key.Enter);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
        await Press(host, Key.Enter);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.ItemScript);
        AssertThat(main.Dynamic!.Trigger).IsNull();
        AssertThat(main.ActiveWorldTriggerScript!.SourceRequestId).IsEqual(main.Menu.PendingItemUse!.Id);
    }

    private static async Task CheckItemReturn(WorldBoundaryHost host, int entry)
    {
        await host.AwaitUpdates(2);
        var main = host.Main;
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
        AssertThat(main.Menu!.PendingItemUse).IsNull();
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
        AssertThat(main.MenuView!.Visible).IsTrue();
        AssertThat(main.Dynamic!.World.ObjectScripts[(202, 0)]).IsEqual(entry);
        AssertThat(main.WorldInventory!.GetAmount(202)).IsEqual(1);
        await Press(host, Key.Escape);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Items);
        AssertThat(main.WorldInventory.GetAmount(202)).IsEqual(1);
    }

    private static async Task BuyAndClose(WorldBoundaryHost host, int item, int price, bool auto = false)
    {
        var main = host.Main;
        var shop = main.Shop!;
        AssertThat(main.ShopView).IsNotNull();
        AssertThat(shop.BuyRowsView()[0].ObjectId).IsEqual(item);
        AssertThat(main.WorldCash!.Cash).IsEqual(300u);
        AssertThat(main.WorldInventory!.GetAmount(item)).IsEqual(0);
        await Press(host, Key.Enter);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.BuyConfirm);
        AssertThat(shop.ConfirmIndex).IsEqual(0);
        await Press(host, Key.Down);
        AssertThat(shop.ConfirmIndex).IsEqual(1);
        await Press(host, Key.Enter);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.BuyList);
        AssertThat(main.WorldCash.Cash).IsEqual((uint)(300 - price));
        AssertThat(main.WorldInventory.GetAmount(item)).IsEqual(1);
        if (auto)
            await WorldMenuInputOwnershipTests.CancelBuyList(host, true, item, 1, (uint)(300 - price));
        else
            await Press(host, Key.Escape);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.Closed);
        AssertThat(main.ShopView).IsNull();
    }

    private static async Task Press(WorldBoundaryHost host, Key key)
    {
        host.Tap(key);
        await host.AwaitUpdates(1);
        host.AssertHealthy();
    }
}
