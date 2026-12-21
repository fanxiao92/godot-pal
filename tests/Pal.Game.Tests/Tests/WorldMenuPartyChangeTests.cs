using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Dialogue;
using Pal.Core.Menu;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldMenuPartyChangeTests
{
    [TestCase(6)]
    [TestCase(7)]
    public async Task Search_replays_armed_equipment_only_for_a_valid_party_word(int word)
    {
        using var fixture = SyntheticCampaignFixture.Create().WithEventObject1Trigger(2).WithMgoSprites(6)
            .WithObjects(objects => objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 2050] }))
            .WithWords("en", words => words[160] = "Cap")
            .WithRoles(roles => roles[5].Equipment[0] = 160)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0002","op":"setObjectScript","objectId":160,"value":5,"slotIndex":1,"next":"L0003","source":{"index":2,"opcode":144,"operands":[160,5,1]}},
                  {"label":"L0003","op":"setParty","roleId0":{{{word}}},"roleId1":0,"roleId2":0,"next":"L0004","source":{"index":3,"opcode":117,"operands":[{{{word}}},0,0]}},
                  {"label":"L0004","op":"end","mode":"advance","next":"L0005","source":{"index":4,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0005","op":"changeCash","amount":7,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[7,0,0]}},
                  {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
                ]
                """).Build();
        using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://party-word-{fixture.Guid}", battleSeed: 1));
        await host.AwaitUpdates(1);
        var main = host.Main;
        var world = main.Dynamic!.World;
        var cash = main.WorldCash!;
        var actor = world.Objects.Single(o => o.Id == 1);
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Failure is not null || actor.TriggerEntry == 5, "search returns or rejects invalid party word");
        if (word == 7) AssertThat(main.Failure!).Contains("setParty requires role words in 0..6");
        else host.AssertHealthy();
        AssertThat(world.PartyRoles.ToArray()).ContainsExactly(word == 6 ? 5 : 0);
        AssertThat((world.ObjectScripts[(160, 1)], cash.Cash)).IsEqual(word == 6 ? (7, 7u) : (5, 0u));
    }

    [TestCase(1, false)]
    [TestCase(1, true)]
    [TestCase(2, true)]
    public async Task Synchronous_item_returns_to_the_same_slot_after_charging_once(int amount, bool swap)
    {
        using var fixture = Campaign(swap ? Swap : Noop).Build();
        using var host = await Start(fixture, amount);
        var main = host.Main;
        var owner = await SelectSecond(host, ExplorationMenuPage.Items);
        var samples = new List<(ExplorationMenuMode Mode, int Amount, bool Pending, int Target)>();
        void Observe()
        {
            var menu = main.Menu!;
            samples.Add((menu.Mode, main.WorldInventory!.GetAmount(103), owner.PendingItemUse is not null,
                menu.Mode == ExplorationMenuMode.ItemTargets ? menu.ItemTargetsView().Targets[menu.SelectedUseRole].RoleId : -1));
        }
        main.UpdateCompleted += Observe;
        try
        {
            await Tap(host, Key.Enter);
            await host.AwaitUpdates(1);
        }
        finally { main.UpdateCompleted -= Observe; }

        AssertThat(main.Dynamic!.World.ObjectScripts[(103, 0)]).IsEqual(8);
        AssertThat(main.RoleLiveState!.Roles[1].Hp).IsEqual(70);
        AssertThat(main.RoleLiveState.Roles[0].Hp).IsEqual(60);
        AssertThat(samples.Count >= 2).IsTrue();
        AssertThat(samples[0].Amount).IsEqual(amount - 1);
        AssertThat(samples[0].Pending).IsFalse();
        AssertThat(samples[^1].Mode).IsEqual(ExplorationMenuMode.ItemTargets);
        foreach (var sample in samples)
            AssertThat(sample).IsEqual((ExplorationMenuMode.ItemTargets, amount - 1, false, swap ? 0 : 1));
        AssertThat(main.Menu == owner).IsTrue();
        AssertThat(owner.SelectedUseRole).IsEqual(1);
        AssertThat(owner.ItemTargetsView().Amount).IsEqual(amount - 1);
        await Tap(host, Key.Enter);
        AssertThat(owner.Mode).IsEqual(amount == 1 ? ExplorationMenuMode.Items : ExplorationMenuMode.ItemTargets);
        AssertThat(main.RoleLiveState.Roles[0].Hp).IsEqual(amount == 1 ? 60 : 63);
        AssertThat(main.RoleLiveState.Roles[1].Hp).IsEqual(70);
        AssertThat(main.WorldInventory!.GetAmount(103)).IsEqual(0);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
    }

    [TestCase("keep", false)]
    [TestCase("swap", false)]
    [TestCase("swap", true)]
    [TestCase("leave", false)]
    [TestCase("join", false)]
    public async Task Dialogue_returns_to_the_original_item_request_before_any_rebuild(string change, bool fail)
    {
        var command = change switch { "keep" => Noop, "swap" => Swap, "leave" => Leave, _ => Join };
        using var fixture = Campaign(command, dialogue: true, fail: fail).Build();
        using var host = await Start(fixture, 1);
        var main = host.Main;
        var owner = await SelectSecond(host, ExplorationMenuPage.Items);
        var samples = new List<(bool Owner, Guid? Request, Guid? Source, Guid? Display, int Amount)>();
        void Observe() => samples.Add((main.Menu == owner, owner.PendingItemUse?.Id,
            main.ActiveWorldTriggerScript?.SourceRequestId, main.ActiveWorldTriggerScript?.PendingDisplay?.Id,
            main.WorldInventory!.GetAmount(103)));
        main.UpdateCompleted += Observe;
        try
        {
            await Tap(host, Key.Enter);
            await host.WaitFor(() => main.Display?.Current?.Phase == DialogueDisplayPhase.WaitingForAdvance, "item dialogue awaits input");
        }
        finally { main.UpdateCompleted -= Observe; }
        var script = main.ActiveWorldTriggerScript!;
        var request = owner.PendingItemUse!;
        var display = script.PendingDisplay!.Id;
        AssertThat(request.TargetRoleId).IsEqual(1);
        AssertThat(request.Id != display).IsTrue();
        AssertThat(script.SourceRequestId).IsEqual((Guid?)request.Id);
        AssertThat(main.Dynamic!.Trigger).IsNull();
        AssertThat(script.AcknowledgeDisplay(request.Id)).IsFalse();
        AssertThat(samples.Count > 1).IsTrue();
        await AnswerItemDialogue(host, owner, request.Id, fail);
        AssertThat(script.PendingDisplay).IsNull();
        AssertThat(script.AcknowledgeDisplay(display)).IsFalse();
        AssertThat((samples[^1].Owner, owner.PendingItemUse is null, main.WorldInventory!.GetAmount(103),
            main.Dynamic.World.ObjectScripts.GetValueOrDefault((103, 0)))).IsEqual((true, true, fail ? 1 : 0, 8));
        foreach (var sample in samples)
            AssertThat(sample).IsEqual((true, (Guid?)request.Id, (Guid?)request.Id, (Guid?)display, 1));
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
        AssertThat(main.RoleLiveState!.Roles[1].Hp).IsEqual(70);
        AssertThrown(() => owner.CompleteItemUse(request.Id, true)).IsInstanceOf<InvalidOperationException>();
        AssertThat(main.WorldInventory.GetAmount(103)).IsEqual(fail ? 1 : 0);
        if (change == "join")
        {
            // The next world update applies the outstanding composition revision.
            await host.AwaitUpdates(1);
            AssertThat(main.Menu != owner).IsTrue();
            AssertThat(owner.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        }
        else
        {
            AssertThat(main.Menu == owner).IsTrue();
            AssertThat(owner.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
            AssertThat(owner.SelectedUseRole).IsEqual(change == "leave" ? 0 : 1);
            AssertThat(owner.ItemTargetsView().Targets[owner.SelectedUseRole].RoleId).IsEqual(change == "keep" ? 1 : 0);
            await Tap(host, Key.Escape, Key.Escape);
        }
        if (!fail) main.WorldInventory.AddItem(103, 1);
        await Tap(host, Key.Escape);
        var next = main.Menu!;
        await OpenPage(host, ExplorationMenuPage.Items);
        AssertThat(next.ItemTargetsView().Targets.Select(row => row.RoleId).ToArray()).ContainsExactly(main.Dynamic.World.PartyRoles.ToArray());
        if (change == "join") await Tap(host, Key.Right);
        await Tap(host, Key.Enter);
        AssertThat(main.WorldInventory.GetAmount(103)).IsEqual(0);
        AssertThat(main.RoleLiveState.Roles[change == "join" ? 2 : change == "keep" ? 1 : 0].Hp).IsEqual(change == "keep" ? 73 : 63);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
    }

    private static async Task AnswerItemDialogue(WorldBoundaryHost host, ExplorationMenuSession owner, Guid id, bool fail)
    {
        var main = host.Main;
        var script = main.ActiveWorldTriggerScript!;
        var message = script.PendingDisplay!;
        var display = main.Display!;
        var frames = new List<(bool DisplayTick, DialogueDisplayPhase Phase, bool Owner, Guid? Request,
            Guid? Source, Guid? Message, int Amount, int Entry)>();
        void Capture(bool displayTick) => frames.Add((displayTick, message.Display.Current.Phase, main.Menu == owner,
            owner.PendingItemUse?.Id, main.ActiveWorldTriggerScript?.SourceRequestId, script.PendingDisplay?.Id,
            main.WorldInventory!.GetAmount(103), main.Dynamic!.World.ObjectScripts.GetValueOrDefault((103, 0))));
        void OnMain() => Capture(false);
        void OnDisplay() => Capture(true);
        display.UpdateCompleted += OnDisplay;
        main.UpdateCompleted += OnMain;
        try
        {
            host.Tap(Key.Enter);
            await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.Completed, "original item display completes");
            if (frames[^1].DisplayTick) await host.AwaitUpdates(1);
        }
        finally
        {
            display.UpdateCompleted -= OnDisplay;
            main.UpdateCompleted -= OnMain;
        }
        host.AssertHealthy();
        int completed = frames.FindIndex(frame => frame.Phase == DialogueDisplayPhase.Completed);
        AssertThat(completed >= 0 && completed + 1 < frames.Count).IsTrue();
        for (int i = 0; i <= completed; i++)
        {
            var frame = frames[i];
            AssertThat((frame.Owner, frame.Request, frame.Source, frame.Amount)).IsEqual((true, (Guid?)id, (Guid?)id, 1));
            AssertThat(frame.Message).IsEqual(i == completed ? (Guid?)null : message.Id);
        }
        AssertThat(frames[completed].DisplayTick).IsTrue();
        var first = frames[completed + 1];
        AssertThat((first.DisplayTick, first.Request, first.Source, first.Amount, first.Entry))
            .IsEqual((false, (Guid?)null, (Guid?)null, fail ? 1 : 0, 8));
    }

    [TestCase("keep", false)]
    [TestCase("swap", false)]
    [TestCase("swap", true)]
    [TestCase("restore", false)]
    [TestCase("leave", false)]
    [TestCase("join", false)]
    [TestCase("fail", true)]
    public async Task Magic_rereads_target_after_use_and_caster_after_success(string change, bool dialogue)
    {
        var party = change switch { "keep" => Noop, "leave" => Leave, "join" => Join, _ => Swap };
        using var fixture = MagicCampaign(party, dialogue, change == "fail", change == "restore" ? Restore : KeepOrder).Build();
        using var host = await Start(fixture, 1);
        var main = host.Main;
        var owner = await SelectSecond(host, ExplorationMenuPage.Magic);
        var roles = main.RoleLiveState!.Roles;
        await Tap(host, Key.Enter);
        if (dialogue)
        {
            var request = owner.PendingMagicUse!;
            var script = main.ActiveWorldTriggerScript!;
            var message = script.PendingDisplay!;
            AssertThat((request.TargetRoleId, request.CasterRoleId)).IsEqual((1, 0));
            AssertThat(script.SourceRequestId).IsEqual((Guid?)request.Id);
            await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.WaitingForAdvance, "cast waiting");
            AssertThat(main.Menu == owner).IsTrue();
            AssertThat((roles[0].Mp, roles[1].Mp)).IsEqual((50, 50));
            host.Tap(Key.Enter);
            await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.Completed, "cast dialogue completes");
            await host.AwaitUpdates(1);
            AssertThat(script.AcknowledgeDisplay(message.Id)).IsFalse();
            AssertThrown(() => owner.CompleteMagicUse(request.Id, true)).IsInstanceOf<InvalidOperationException>();
            AssertThrown(() => owner.CompleteMagicSuccess(request.Id, true)).IsInstanceOf<InvalidOperationException>();
        }
        await host.AwaitUpdates(1);
        host.AssertHealthy();
        AssertThat(owner.PendingMagicUse).IsNull();
        AssertThat(owner.PendingMagicSuccess).IsNull();
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
        AssertThat(main.Dynamic!.World.ObjectScripts[(300, 1)]).IsEqual(8);
        bool cancelled = change is "leave" or "fail";
        AssertThat(main.Dynamic.World.ObjectScripts.GetValueOrDefault((300, 0))).IsEqual(cancelled ? 0 : 11);
        AssertThat((roles[0].Hp, roles[1].Hp, roles[2].Hp)).IsEqual(change switch
        {
            "keep" => (60, 73, 60), "join" => (60, 70, 63), "leave" or "fail" => (60, 70, 60), _ => (63, 70, 60),
        });
        AssertThat((roles[0].Mp, roles[1].Mp, roles[2].Mp)).IsEqual(cancelled ? (50, 50, 50)
            : change == "swap" ? (50, 42, 50) : (42, 50, 50));
        AssertThat(main.WorldInventory!.GetAmount(103)).IsEqual(1);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        if (change == "join")
        {
            AssertThat(main.Menu != owner).IsTrue();
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            await SelectSecond(host, ExplorationMenuPage.Magic);
            AssertThat(main.Menu.MagicTargetsView().Targets[1].RoleId).IsEqual(2);
        }
        else
        {
            AssertThat(main.Menu == owner).IsTrue();
            if (change == "leave")
            {
                AssertThat(owner.Mode).IsEqual(ExplorationMenuMode.MagicList);
                await Tap(host, Key.Enter);
            }
            AssertThat(owner.Mode).IsEqual(ExplorationMenuMode.MagicTargets);
            AssertThat(owner.MagicTargetsView().Targets[owner.SelectedMagicTarget].RoleId)
                .IsEqual(change is "keep" or "restore" ? 1 : 0);
        }
        await Tap(host, Key.Escape, Key.Escape);
        AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
        AssertThat((roles[0].Mp, roles[1].Mp)).IsEqual(cancelled ? (50, 50) : change == "swap" ? (50, 42) : (42, 50));
    }

    [TestCase]
    public async Task Success_script_changing_the_party_charges_its_return_slot_not_the_original_role()
    {
        const string swapOnSuccess = """ "op":"setParty","roleId0":2,"roleId1":1,"roleId2":0,"source":{"index":9,"opcode":117,"operands":[2,1,0]}""";
        using var fixture = MagicCampaign(Noop, false, false, swapOnSuccess).Build();
        using var host = await Start(fixture, 1);
        var owner = await SelectSecond(host, ExplorationMenuPage.Magic);
        await Tap(host, Key.Enter);
        var roles = host.Main.RoleLiveState!.Roles;
        AssertThat(roles[1].Hp).IsEqual(73);
        AssertThat((roles[0].Mp, roles[1].Mp)).IsEqual((50, 42));
        AssertThat(owner.MagicTargetsView().Targets[1].RoleId).IsEqual(0);
        AssertThat(owner.CasterMp).IsEqual(42);
    }

    private const string Restore = """ "op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"source":{"index":9,"opcode":117,"operands":[1,2,0]}""";
    private const string KeepOrder = """ "op":"noop","source":{"index":9,"opcode":120,"operands":[0,0,0]}""";

    private static SyntheticCampaignBuilder MagicCampaign(string party, bool dialogue, bool fail, string success) =>
        Campaign(party, dialogue, fail, success)
            .WithObjects(objects => objects.Add(new() { ObjectId = 300, View = "magic", RawWords = [30, 0, 8, 3, 0, 0, 1] }))
            .WithMagics(magics => magics.Add(new() { MagicId = 30, CostMp = 8 }))
            .WithWords("en", words => words[300] = "Spell")
            .WithRoles(roles => { roles[0].Magics[0] = 300; roles[1].Magics[0] = 300; });

    [TestCase]
    public async Task Missing_caster_slot_after_use_cancels_success_and_allows_a_new_cast()
    {
        using var fixture = MagicCampaign(Leave, false, false, KeepOrder).Build();
        using var host = await Start(fixture, 1);
        var main = host.Main;
        await Tap(host, Key.Escape);
        var owner = main.Menu!;
        await OpenPage(host, ExplorationMenuPage.Magic, secondCaster: true);
        AssertThat((owner.SelectedMagicCaster, owner.SelectedMagicTarget)).IsEqual((1, 0));
        await Tap(host, Key.Enter);
        var roles = main.RoleLiveState!.Roles;
        AssertThat((roles[0].Hp, roles[0].Mp, roles[1].Mp)).IsEqual((70, 50, 50));
        AssertThat(owner.PendingMagicSuccess).IsNull();
        AssertThat(main.Dynamic!.World.ObjectScripts.ContainsKey((300, 0))).IsFalse();
        AssertThat(owner.Mode).IsEqual(ExplorationMenuMode.MagicList);
        AssertThat(owner.SelectedMagicCaster).IsEqual(0);
        await Tap(host, Key.Enter, Key.Enter);
        AssertThat((roles[0].Hp, roles[0].Mp, roles[1].Mp)).IsEqual((76, 42, 50));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Success_dialogue_spends_only_after_its_own_success(bool fail)
    {
        using var fixture = MagicCampaign(Swap, true, fail, KeepOrder)
            .WithObjects(objects => objects.Single(o => o.ObjectId == 300).RawWords = [30, 0, 3, 8, 0, 0, 1]).Build();
        using var host = await Start(fixture, 1);
        var main = host.Main;
        var owner = await SelectSecond(host, ExplorationMenuPage.Magic);
        await Tap(host, Key.Enter);
        var script = main.ActiveWorldTriggerScript!;
        var message = script.PendingDisplay!;
        var request = owner.PendingMagicSuccess!;
        AssertThat(owner.PendingMagicUse).IsNull();
        AssertThat(script.SourceRequestId).IsEqual((Guid?)request.Id);
        await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.WaitingForAdvance, "success dialogue awaits input");
        AssertThat(main.Menu == owner).IsTrue();
        var roles = main.RoleLiveState!.Roles;
        AssertThat((roles[1].Hp, roles[0].Mp, roles[1].Mp)).IsEqual((73, 50, 50));
        host.Tap(Key.Enter);
        await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.Completed, "success dialogue completes");
        await host.AwaitUpdates(1);
        AssertThat(owner.PendingMagicSuccess).IsNull();
        AssertThat(script.AcknowledgeDisplay(message.Id)).IsFalse();
        AssertThrown(() => owner.CompleteMagicSuccess(request.Id, true)).IsInstanceOf<InvalidOperationException>();
        AssertThat((roles[0].Mp, roles[1].Mp)).IsEqual((50, fail ? 50 : 42));
        AssertThat(owner.MagicTargetsView().Targets[1].RoleId).IsEqual(0);
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task Sell_returns_only_on_close_before_party_change_and_dialogue(bool confirm)
    {
        using var fixture = PartyCampaign().WithCommandsJson("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"end","mode":"advance","next":"L0003","source":{"index":2,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0003","op":"showSellMenu","next":"L0004","source":{"index":3,"opcode":39,"operands":[0,0,0]}},
              {"label":"L0004","op":"setParty","roleId0":2,"roleId1":1,"roleId2":0,"next":"L0005","source":{"index":4,"opcode":117,"operands":[2,1,0]}},
              {"label":"L0005","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0006","source":{"index":5,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
            ]
            """).Build();
        using var host = await Start(fixture, 1);
        var main = host.Main;
        var owner = main.Menu;
        var session = main.Dynamic!;
        host.Tap(Key.Enter);
        await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.SellList, "search opens sell list");
        var script = session.Trigger!;
        var sale = script.PendingShopRequest!;
        var shop = main.Shop!;
        await Tap(host, Key.Enter);
        AssertThat((shop.Mode, shop.SellSelection, shop.ConfirmIndex)).IsEqual((ExplorationShopMode.SellConfirm, 103, 0));
        await Tap(host, Key.Down, confirm ? Key.Enter : Key.Escape);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.SellList);
        AssertThat(script.PendingShopRequest!.Id).IsEqual(sale.Id);
        AssertThat(session.World.PartyRoles.ToArray()).ContainsExactly(0, 1);
        AssertThat((main.WorldInventory!.GetAmount(103), main.WorldCash!.Cash)).IsEqual(confirm ? (0, 5u) : (1, 0u));
        await Tap(host, Key.Escape);
        AssertThat(shop.Mode).IsEqual(ExplorationShopMode.Closed);
        AssertThat(script.PendingShopRequest).IsNull();
        AssertThat(script.AcknowledgeShop(sale.Id)).IsFalse();
        var message = script.PendingDisplay!;
        AssertThat(message.Id != sale.Id).IsTrue();
        await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.WaitingForAdvance, "after-sale dialogue");
        AssertThat(main.Menu != owner).IsTrue();
        AssertThat(main.Menu!.Party.Select(m => m.RoleId).ToArray()).ContainsExactly(1, 0);
        host.Tap(Key.Enter);
        await host.WaitFor(() => message.Display.Current.Phase == DialogueDisplayPhase.Completed, "after-sale display completes");
        await host.WaitFor(() => !session.BlocksSceneUpdates, "return from search");
        AssertThat(session.World.Objects.Single(o => o.Id == 1).TriggerEntry).IsEqual(7);
        AssertThat(script.AcknowledgeDisplay(message.Id)).IsFalse();
        AssertThat(script.AcknowledgeShop(sale.Id)).IsFalse();
        await Tap(host, Key.Escape);
        AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
        AssertThat((main.WorldInventory.GetAmount(103), main.WorldCash.Cash)).IsEqual(confirm ? (0, 5u) : (1, 0u));
    }

    private const string Leave = """ "op":"setParty","roleId0":1,"roleId1":0,"roleId2":0,"source":{"index":4,"opcode":117,"operands":[1,0,0]}""";
    private const string Join = """ "op":"setParty","roleId0":1,"roleId1":3,"roleId2":0,"source":{"index":4,"opcode":117,"operands":[1,3,0]}""";
    private const string Noop = """ "op":"noop","source":{"index":4,"opcode":120,"operands":[0,0,0]}""";
    private const string Swap = """ "op":"setParty","roleId0":2,"roleId1":1,"roleId2":0,"source":{"index":4,"opcode":117,"operands":[2,1,0]}""";

    private static SyntheticCampaignBuilder PartyCampaign() => SyntheticCampaignFixture.Create()
        .WithEventObject1Trigger(1)
        .WithMgoSprites(2, 3)
        .WithRoles(roles => { roles[0].Hp = 60; roles[1].Hp = 60; roles[2].Hp = 60; })
        .WithObjects(objects => objects.Add(new() { ObjectId = 103, View = "item", RawWords = [0, 11, 3, 0, 0, 0, 41] }))
        .WithWords("en", words => words[103] = "Tonic");

    private static SyntheticCampaignBuilder Campaign(string party, bool dialogue = false, bool fail = false, string success = KeepOrder) => PartyCampaign()
        .WithCommandsJson($$$"""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"changeHp","scope":0,"amount":10,"next":"L0004","source":{"index":3,"opcode":27,"operands":[0,10,0]}},
              {"label":"L0004",{{{party}}},"next":"L0005"},
              {"label":"L0005",{{{(dialogue ? """ "op":"showDialog","messageId":1,"descriptionLineWord":0,"source":{"index":5,"opcode":65535,"operands":[1,0,0]}""" : """ "op":"noop","source":{"index":5,"opcode":120,"operands":[0,0,0]}""")}}},"next":"L0006"},
              {"label":"L0006","op":"{{{(fail ? "markFailed" : "noop")}}}","next":"L0007","source":{"index":6,"opcode":{{{(fail ? 65 : 120)}}},"operands":[0,0,0]}},
              {"label":"L0007","op":"end","mode":"advance","next":"L0008","source":{"index":7,"opcode":1,"operands":[0,0,0]}},
              {"label":"L0008","op":"changeHp","scope":0,"amount":3,"next":"L0009","source":{"index":8,"opcode":27,"operands":[0,3,0]}},
              {"label":"L0009",{{{success}}},"next":"L000A"},
              {"label":"L000A","op":"end","mode":"advance","next":"L000B","source":{"index":10,"opcode":1,"operands":[0,0,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}
            ]
            """);

    private static async Task<WorldBoundaryHost> Start(SyntheticCampaignFixture fixture, int amount)
    {
        var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: $"user://party-menu-{fixture.Guid}", battleSeed: 1));
        try
        {
            await host.AwaitUpdates(1);
            host.Tap(Key.Enter);
            await host.WaitFor(() => host.Main.Dynamic!.World.PartyRoles.Count == 2 && !host.Main.Dynamic.BlocksSceneUpdates, "two-member party");
            host.Main.WorldInventory!.AddItem(103, amount);
            return host;
        }
        catch { host.Dispose(); throw; }
    }

    private static async Task<ExplorationMenuSession> SelectSecond(WorldBoundaryHost host, ExplorationMenuPage page)
    {
        await Tap(host, Key.Escape);
        await OpenPage(host, page);
        var menu = host.Main.Menu!;
        if (page == ExplorationMenuPage.Magic)
        {
            await Tap(host, Key.Right);
            AssertThat(menu.SelectedMagicTarget).IsEqual(1);
            return menu;
        }
        if (menu.SelectedUseRole == 0) await Tap(host, Key.Right);
        AssertThat(menu.SelectedUseRole).IsEqual(1);
        return menu;
    }

    private static async Task OpenPage(WorldBoundaryHost host, ExplorationMenuPage page, bool secondCaster = false)
    {
        var menu = host.Main.Menu!;
        for (int i = 0; i < menu.Entries.Count && menu.Entries[menu.SelectedEntry].Page != page; i++)
            await Tap(host, Key.Down);
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(page);
        await Tap(host, Key.Enter);
        if (secondCaster) await Tap(host, Key.Down);
        await Tap(host, Key.Enter);
        if (page == ExplorationMenuPage.Magic)
        {
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicList);
            await Tap(host, Key.Enter);
            AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MagicTargets);
        }
        else AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.ItemTargets);
    }

    private static async Task Tap(WorldBoundaryHost host, params Key[] keys)
    {
        foreach (var key in keys)
        {
            host.Tap(key);
            await host.AwaitUpdates(1);
            host.AssertHealthy();
        }
    }
}
