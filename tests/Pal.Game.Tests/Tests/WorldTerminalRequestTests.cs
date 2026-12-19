using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Events;
using Pal.Core.Menu;
using Pal.Game.Cutscene;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;
using static Pal.Game.Tests.WorldInputAndDialogueBoundaryTests;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldTerminalRequestTests
{
    [TestCase(false, Timeout = 25000)]
    [TestCase(true, Timeout = 25000)]
    public async Task Auto_ending_starts_once_and_stops_without_running_the_tail(bool viaCall)
    {
        using var fixture = EndingAssets(SyntheticCampaignFixture.Create())
            .WithCommandsJson("""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"call","to":"L0003","eventObjectId":0,"next":"L0002","source":{"index":1,"opcode":4,"operands":[3,0,0]}},
                  {"label":"L0002","op":"changeCash","amount":1,"to":"L0000","next":"L0003","source":{"index":2,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0003","op":"quitGame","next":"L0004","source":{"index":3,"opcode":160,"operands":[0,0,0]}},
                  {"label":"L0004","op":"changeCash","amount":2,"to":"L0000","next":"L0005","source":{"index":4,"opcode":30,"operands":[2,0,0]}},
                  {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
                ]
                """)
            .WithEventObjects(
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, AutoEntry = viaCall ? 1 : 3 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 1 })
            .Build();
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var world = main.Dynamic!;
            await host.WaitFor(() => world.PendingAutoEnding is not null || world.Trigger?.PendingEnding is not null,
                "auto reached quitGame");
            var owner = world.Trigger;
            var request = viaCall ? owner!.PendingEnding! : world.PendingAutoEnding!;
            AssertThat(owner is not null).IsEqual(viaCall);
            await FinishEnding(host, request);
            AssertThat(main.WorldEndingStopped).IsTrue();
            AssertThat(main.WorldCash!.Cash).IsEqual(0u);
            if (owner is not null) AssertThat(owner.EndingCompleted).IsTrue();
        });
    }

    [TestCase("item", Timeout = 25000)]
    [TestCase("use", Timeout = 25000)]
    [TestCase("success", Timeout = 25000)]
    public async Task Ordinary_movie_returns_to_its_menu_and_charges_once(string segment)
    {
        using var fixture = MenuCampaign(segment, "movie");
        WorldNestedAutoWaitTests.InstallTwoFrameMovie(fixture);
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var call = await InvokeMenu(host, segment);
            AssertThat(call.Transition).IsNotNull();
            AssertThat(call.Transition!.Kind).IsEqual("playRng");
            AssertThat(call.MovieFrames).IsEqual(1);
            await host.WaitFor(() => main.ActiveWorldTriggerScript is null, "menu receives movie completion");
            await host.AwaitUpdates(3);
            AssertThat(call.Script.AcknowledgeTransition(call.Transition.Id)).IsFalse();
            AssertThat(main.WorldCutscenePlayer!.RngFramesPresented).IsEqual(2);
            AssertThat(main.WorldCash!.Cash).IsEqual(segment == "item" ? 11u : 111u);
            AssertThat(main.WorldInventory!.GetAmount(101)).IsEqual(segment == "item" ? 1 : 2);
            AssertThat(main.RoleLiveState!.Roles[0].Mp).IsEqual(segment == "item" ? 50 : 42);
            AssertThat(main.Menu!.Mode).IsEqual(segment == "item" ? ExplorationMenuMode.ItemTargets : ExplorationMenuMode.MagicTargets);
            await Tap(host, Key.Escape);
            AssertThat(main.Menu.Mode).IsEqual(segment == "item" ? ExplorationMenuMode.Items : ExplorationMenuMode.MagicList);
            AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
            AssertThat(main.WorldEndingActive).IsFalse();
        });
    }

    [TestCase("item", true, Timeout = 25000)]
    [TestCase("use", true, Timeout = 25000)]
    [TestCase("success", true, Timeout = 25000)]
    [TestCase("item", false, Timeout = 25000)]
    [TestCase("use", false, Timeout = 25000)]
    [TestCase("success", false, Timeout = 25000)]
    public async Task Menu_reload_retires_the_script_and_restores_or_returns_to_title(string segment, bool saved)
    {
        using var fixture = MenuCampaign(segment, "reload");
        await Run(fixture, async host =>
        {
            var main = host.Main;
            if (saved)
            {
                main.WorldCash!.Credit(7);
                await Tap(host, Key.Escape, Key.Up, Key.Enter, Key.Enter, Key.Enter, Key.Escape, Key.Escape, Key.Escape);
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            }
            var oldWorld = main.Dynamic;
            var bag = main.WorldInventory!;
            var roles = main.RoleLiveState!;
            var cash = main.WorldCash!;
            cash.Credit(20);
            var call = await InvokeMenu(host, segment);
            AssertThat(call.Reload).IsNotNull();
            AssertThat(call.Script.PendingLostReload).IsNotNull();
            await host.AwaitUpdates(4);
            host.AssertHealthy();
            AssertThat(main.Dynamic != oldWorld).IsTrue();
            AssertThat(main.ActiveWorldTriggerScript).IsNull();
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            AssertThat(main.MenuView).IsNull();
            AssertThat((bag.GetAmount(101), roles.Roles[0].Mp)).IsEqual((2, 50));
            AssertThat(cash.Cash).IsEqual((saved ? 27u : 20u) + (segment == "success" ? 101u : 1u));
            if (saved)
            {
                AssertThat((main.WorldLostReloadDiagnostics, main.WorldLostReloadCompletions)).IsEqual((1, 1));
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(main.WorldCash!.Cash).IsEqual(7u);
                AssertThat(main.WorldInventory!.GetAmount(101)).IsEqual(0);
            }
            else await RestartFromTitle(host);
            await Walk(host);
        }, title: true);
    }

    [TestCase("item", true, Timeout = 25000)]
    [TestCase("use", true, Timeout = 25000)]
    [TestCase("success", true, Timeout = 25000)]
    [TestCase("item", false, Timeout = 25000)]
    [TestCase("use", false, Timeout = 25000)]
    [TestCase("success", false, Timeout = 25000)]
    public async Task Menu_ending_acknowledges_the_script_but_never_settles_the_menu(string segment, bool title)
    {
        using var fixture = MenuCampaign(segment, "ending");
        await Run(fixture, async host =>
        {
            var main = host.Main;
            var bag = main.WorldInventory!;
            var roles = main.RoleLiveState!;
            var cash = main.WorldCash!;
            var script = (await InvokeMenu(host, segment)).Script;
            var ending = script.PendingEnding!;
            AssertThat(ending).IsNotNull();
            AssertThat(script.EndingCompleted).IsFalse();
            await FinishEnding(host, ending);
            AssertThat(script.EndingCompleted).IsTrue();
            AssertThat(script.AcknowledgeEnding(ending.Id)).IsFalse();
            AssertThat(main.ActiveWorldTriggerScript).IsNull();
            AssertThat((bag.GetAmount(101), roles.Roles[0].Mp)).IsEqual((2, 50));
            AssertThat(cash.Cash).IsEqual(segment == "success" ? 101u : 1u);
            AssertThat(main.WorldEndingStopped).IsEqual(!title);
            if (title)
            {
                await RestartFromTitle(host);
                await Walk(host);
            }
        }, title);
    }

    private static async Task RestartFromTitle(WorldBoundaryHost host)
    {
        var main = host.Main;
        AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.MainMenu);
        AssertThat(main.CurrentRecoverySlot).IsNull();
        await Tap(host, Key.Enter);
        AssertThat(main.TitleMenuSnapshot!.Phase).IsEqual(TitleMenuPhase.Playing);
        AssertThat(main.WorldCash!.Cash).IsEqual(0u);
        AssertThat(main.ActiveWorldTriggerScript).IsNull();
    }

    private static async Task Walk(WorldBoundaryHost host)
    {
        host.Press(Key.Right);
        await host.WaitFor(() => host.Main.Exploration!.Leader.X > 160, "move after terminal handoff");
        host.Release(Key.Right);
    }

    private sealed record MenuInvocation(Guid Id, TriggerScriptSession Script, Guid? SourceId,
        TriggerScriptSession? DynamicTrigger, TriggerLostReloadRequest? Reload,
        TriggerTransitionRequest? Transition, int MovieFrames);

    private static async Task<MenuInvocation> InvokeMenu(WorldBoundaryHost host, string segment)
    {
        var main = host.Main;
        main.WorldInventory!.AddItem(101, 2);
        await Tap(host, Key.Escape);
        var menu = main.Menu!;
        var page = segment == "item" ? ExplorationMenuPage.Items : ExplorationMenuPage.Magic;
        for (int i = 0; i < menu.Entries.Count && menu.Entries[menu.SelectedEntry].Page != page; i++)
            await Tap(host, Key.Down);
        AssertThat(menu.Entries[menu.SelectedEntry].Page).IsEqual(page);
        await Tap(host, Key.Enter, Key.Enter);
        AssertThat(menu.Mode).IsEqual(segment == "item" ? ExplorationMenuMode.ItemTargets : ExplorationMenuMode.MagicTargets);
        // A simulated frame may cover both registration and replacement of the old world.
        var world = main.Dynamic!;
        MenuInvocation? first = null;
        bool multiple = false;
        void Observe()
        {
            if (main.Dynamic != world || main.Menu != menu) return;
            Guid? pending = segment switch
            {
                "item" => menu.PendingItemUse?.Id,
                "use" => menu.PendingMagicUse?.Id,
                "success" => menu.PendingMagicSuccess?.Id,
                _ => null,
            };
            if (pending is null || main.ActiveWorldTriggerScript is not { } active) return;
            if (first is not null)
            {
                multiple |= pending != first.Id || active != first.Script || active.SourceRequestId != first.SourceId
                    || !ReferenceEquals(active.PendingLostReload, first.Reload);
                return;
            }
            first = new MenuInvocation(pending.Value, active, active.SourceRequestId, world.Trigger,
                active.PendingLostReload, active.PendingTransition, main.WorldCutscenePlayer!.RngFramesPresented);
        }
        main.UpdateCompleted += Observe;
        try { await Tap(host, Key.Enter); }
        finally { main.UpdateCompleted -= Observe; }
        AssertThat(first is not null).IsTrue();
        AssertThat(first!.SourceId).IsEqual((Guid?)first.Id);
        AssertThat(first.DynamicTrigger).IsNull();
        AssertThat(multiple).IsFalse();
        AssertThat(ReferenceEquals(first.Script.PendingLostReload, first.Reload)).IsTrue();
        return first;
    }

    private static SyntheticCampaignFixture MenuCampaign(string segment, string operation)
    {
        string command = operation switch
        {
            "movie" => """{"label":"L0002","op":"playRng","startFrame":0,"endFrame":1,"speed":16,"next":"L0003","source":{"index":2,"opcode":55,"operands":[0,1,16]}}""",
            "reload" => """{"label":"L0002","op":"requestReload","next":"L0003","source":{"index":2,"opcode":78,"operands":[0,0,0]}}""",
            "ending" => """{"label":"L0002","op":"quitGame","next":"L0003","source":{"index":2,"opcode":160,"operands":[0,0,0]}}""",
            _ => throw new ArgumentOutOfRangeException(nameof(operation)),
        };
        // 1 marks entry into the tested segment, 10 its tail and 100 the other magic segment.
        var builder = SyntheticCampaignFixture.Create();
        if (operation == "ending") EndingAssets(builder);
        return builder.WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"changeCash","amount":1,"to":"L0000","next":"L0002","source":{"index":1,"opcode":30,"operands":[1,0,0]}},
                  {{{command}}},
                  {"label":"L0003","op":"changeCash","amount":10,"to":"L0000","next":"L0004","source":{"index":3,"opcode":30,"operands":[10,0,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0005","op":"changeCash","amount":100,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[100,0,0]}},
                  {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
                ]
                """)
            .WithObjects(objects =>
            {
                objects.Single(o => o.ObjectId == 101).RawWords = [0, 100, 1, 0, 0, 0, 9];
                objects.Add(new() { ObjectId = 300, View = "magic", RawWords = segment == "success"
                    ? [30, 0, 1, 5, 0, 0, 1] : [30, 0, 5, 1, 0, 0, 1] });
            })
            .WithMagics(magics => magics.Add(new() { MagicId = 30, CostMp = 8 }))
            .WithWords("en", words => words[300] = "Spell")
            .WithRoles(roles => roles[0].Magics[0] = 300)
            .Build();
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

    private static SyntheticCampaignBuilder EndingAssets(SyntheticCampaignBuilder builder) => builder
        .WithPalettes(4, 5, 8).WithRngMovies(10, 11).WithBgmTracks(9, 17, 25, 26);

    private static async Task FinishEnding(WorldBoundaryHost host, TriggerEndingRequest request)
    {
        var main = host.Main;
        await host.AwaitUpdates(2);
        host.AssertHealthy();
        AssertThat(main.WorldEndingActive).IsTrue();
        AssertThat(main.Menu is null or { Mode: ExplorationMenuMode.Closed }).IsTrue();
        AssertThat(main.MenuView).IsNull();
        var player = main.WorldCutscenePlayer!;
        AssertThat(ReferenceEquals(player.EndingSession, request.Session)).IsTrue();
        AssertThat(player.AviFallbackNames.Count(name => name == "4.avi")).IsEqual(1);
        int signals = 0;
        void OnEnding() => signals++;
        main.EndingCompleted += OnEnding;
        try
        {
            for (int i = 0; i < 128 && !player.WaitingForEndingKey; i++) main.StepWorldEndingForHost(1000);
            AssertThat(player.WaitingForEndingKey).IsTrue();
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            for (int i = 0; i < 128 && main.WorldEndingActive; i++) main.StepWorldEndingForHost(1000);
            await host.AwaitUpdates(3);
            AssertThat(request.Session.IsCompleted).IsTrue();
            AssertThat(main.WorldEndingActive).IsFalse();
            AssertThat((signals, main.WorldEndingCompletedCount)).IsEqual((1, 1));
        }
        finally { main.EndingCompleted -= OnEnding; }
    }

    private static async Task Run(SyntheticCampaignFixture fixture, Func<WorldBoundaryHost, Task> check, bool title = false)
    {
        string root = $"user://terminal-requests-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", root, title, settingsPath: root + "/settings.json"));
            await host.AwaitUpdates(1);
            if (title)
            {
                if (host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroLogo) await Tap(host, Key.Enter);
                if (host.Main.TitleMenuSnapshot!.Phase == TitleMenuPhase.IntroTitleSplash) await Tap(host, Key.Enter);
                await RestartFromTitle(host);
                await host.WaitFor(() => host.Main.Dynamic is { BlocksSceneUpdates: false, World.EnteringScene: false }
                    && host.Main.ActiveWorldTransition is null, "new game ready");
            }
            await check(host);
            host.AssertHealthy();
        }
        finally
        {
            string disk = ProjectSettings.GlobalizePath(root);
            if (Directory.Exists(disk)) Directory.Delete(disk, recursive: true);
        }
    }
}
