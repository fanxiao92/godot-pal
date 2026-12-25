using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using Pal.Core.Menu;
using Pal.Core.Save;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("World")]
public class WorldLoadRandomTests
{
    private const int Draw = 12, InstallAuto = 16, RequireCash = 23, SwitchMusic = 29;

    [TestCase(1, 10004, Timeout = 25000)]
    [TestCase(0, 10005, Timeout = 25000)]
    [TestCase(1, 0, Timeout = 25000)]
    public async Task Load_loops_saved_music_until_the_next_search_selects_CD_or_fallback(int mode, int cdId)
    {
        var builder = SyntheticCampaignFixture.Create().WithBgmTracks(22).WithEventObject1Trigger(1)
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setMusic","musicId":1,"mode":{{{mode}}},"next":"L0002","source":{"index":1,"opcode":67,"operands":[1,{{{mode}}},0]}},
                  {"label":"L0002","op":"changeCash","amount":1,"to":"L0000","next":"L0003","source":{"index":2,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0003","op":"end","mode":"advance","next":"L0004","source":{"index":3,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0004","op":"playCdMusic","track":4,"musicId":22,"next":"L0005","source":{"index":4,"opcode":163,"operands":[4,22,0]}},
                  {"label":"L0005","op":"changeCash","amount":2,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[2,0,0]}},
                  {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
                ]
                """);
        if (cdId != 0) builder.WithBgmTracks(cdId);
        using var fixture = builder.Build();
        string saves = $"user://world-load-loop-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration("en", saves, battleSeed: 0,
                settingsPath: $"{saves}/settings.json"));
            await host.AwaitUpdates(1);
            var main = host.Main;
            var audio = main.AudioHost!;
            var original = audio.StateMachine;
            await Search(host);
            await SaveBothAndSelectFirstForLoad(host);
            var saved = PlayerSaveJson.Decode(main.SaveStorage!.ReadSlot(1)!, fixture.SourceIdentity);
            AssertThat(saved.World.Music!.MusicId).IsEqual(1);
            AssertThat(saved.World.Music.Mode).IsEqual(mode);
            await Press(host, Key.Enter);
            AssertThat(main.WorldLoadFailure).IsNull();
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(ReferenceEquals(main.AudioHost, audio)).IsTrue();
            AssertThat(ReferenceEquals(audio.StateMachine, original)).IsFalse();
            AssertThat(audio.StateMachine!.CdAvailable).IsEqual(cdId != 0);
            AssertThat(main.AudioSnapshot!.PersistedMusicMode).IsEqual(mode);
            AssertThat(main.AudioSnapshot!.BgmLoop).IsTrue();
            AssertThat(main.AudioSnapshot!.BgmStreamUri).EndsWith("/bgm_0001.res");
            var restored = (AudioStreamGeneratorPlayback)audio.BgmPlayer.GetStreamPlayback();
            main.Notification((int)Node.NotificationApplicationFocusOut);
            await host.AwaitUpdates(1);
            main.Notification((int)Node.NotificationApplicationFocusIn);
            await host.AwaitUpdates(1);
            AssertThat(audio.BgmPlayer.GetStreamPlayback().GetInstanceId()).IsEqual(restored.GetInstanceId());
            AssertThat(restored.GetFramesAvailable()).IsLess(32767);
            await Search(host);
            bool cd = cdId == 10004;
            var next = main.AudioSnapshot!;
            if (cd) AssertThat(next.CdTrack).IsEqual(4);
            else AssertThat(next.CdTrack).IsNull();
            AssertThat(next.CurrentBgmId).IsEqual(cd ? 0 : 22);
            AssertThat(next.PersistedMusicId).IsEqual(22);
            AssertThat(next.BgmLoop).IsTrue();
            AssertThat(next.BgmStreamUri).EndsWith(cd ? "/bgm_10004.res" : "/bgm_0022.res");
            var playback = (AudioStreamGeneratorPlayback)audio.BgmPlayer.GetStreamPlayback();
            AssertThat(playback.GetInstanceId()).IsNotEqual(restored.GetInstanceId());
            AssertThat(playback.GetFramesAvailable()).IsLess(32767);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase("missing", Timeout = 25000)]
    [TestCase("wrong id", Timeout = 25000)]
    [TestCase("cached", Timeout = 25000)]
    [TestCase("cold", Timeout = 25000)]
    [TestCase("unlisted", Timeout = 25000)]
    public async Task Load_binds_the_replayed_track_or_keeps_the_playable_world_and_random_stream(string scenario)
    {
        bool unlisted = scenario == "unlisted";
        using var fixture = CreateCampaign(Draw, SwitchMusic, 0, replayTrack: unlisted ? 7 : 2);
        string saves = $"user://world-load-track-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves,
                battleSeed: 0, settingsPath: $"{saves}/settings.json"));
            await host.AwaitUpdates(1);
            await Search(host);
            await SaveBothAndSelectFirstForLoad(host);
            var main = host.Main;
            var scene = main.ActiveScene!;
            var session = main.Dynamic!;
            var menu = main.Menu!;
            var audio = main.AudioHost!;
            var manifest = audio.Manifest!;
            AssertThat(main.AudioSnapshot!.BgmStreamUri).EndsWith("/bgm_0001.res");
            AssertThat(manifest.CachedBgmCount).IsEqual(1);
            string uri = manifest.BgmTracksById[2].StreamUri;
            if (scenario == "cached") AssertThat(manifest.LoadBgmRixTrack(2)!.TrackId).IsEqual(2);
            if (scenario is "missing" or "cached") File.Delete(ProjectSettings.GlobalizePath(uri));
            if (scenario == "wrong id") SyntheticCampaignFixture.RewriteDomainResource(SyntheticAudio.CreateRixTrack(3), uri);

            // The second equipment script switches tracks after the first has drawn at random.
            var saved = PlayerSaveJson.Decode(main.SaveStorage!.ReadSlot(1)!, fixture.SourceIdentity);
            AssertThat(saved.World.Music!.MusicId).IsEqual(1);
            var oldPlan = main.WorldRenderPlan;
            await Press(host, Key.Enter);
            bool rejected = scenario is "missing" or "wrong id";
            AssertThat(main.WorldLoadFailureTerminal).IsEqual(rejected);
            AssertThat(menu.PendingLoad).IsNull();
            if (rejected)
            {
                AssertThat(main.WorldLoadFailure!).Contains(uri);
                AssertThat(main.WorldLoadFailure!).Contains(scenario == "missing" ? "missing native BGM" : "TrackId mismatch (3 != 2)");
                AssertThat(main.WorldLoadFailure!.Split("make assets-pack").Length).IsEqual(scenario == "missing" ? 2 : 1);
            }
            AssertThat(ReferenceEquals(main.Menu, menu)).IsEqual(rejected);
            AssertThat(main.CurrentRecoverySlot).IsEqual(rejected ? 2 : 1);
            AssertThat(scene.IsDisposed).IsEqual(!rejected);
            AssertThat(ReferenceEquals(main.ActiveScene, scene)).IsEqual(rejected);
            AssertThat(ReferenceEquals(main.Dynamic, session)).IsEqual(rejected);
            AssertThat(ReferenceEquals(audio.StateMachine, main.Dynamic!.World.Audio)).IsTrue();
            AssertThat(manifest.CachedBgmCount).IsEqual(rejected || unlisted ? 1 : 2);
            var snapshot = main.AudioSnapshot!;
            AssertThat(snapshot.CurrentBgmId).IsEqual(unlisted ? 7 : rejected ? 1 : 2);
            AssertThat(snapshot.BgmUsesRixSynth).IsEqual(!unlisted);
            if (unlisted) AssertThat(snapshot.BgmStreamUri).IsNull();
            else AssertThat(snapshot.BgmStreamUri).EndsWith(rejected ? "/bgm_0001.res" : "/bgm_0002.res");
            if (rejected)
            {
                AssertThat(ReferenceEquals(main.WorldRenderPlan, oldPlan)).IsTrue();
                await Press(host, Key.Enter);
                AssertThat(main.WorldLoadFailure).IsNull();
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                await Press(host, Key.Escape);
                await Press(host, Key.Escape);
                await Press(host, Key.Escape);
            }
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            var plan = main.WorldRenderPlan!;
            await host.WaitFor(() => !ReferenceEquals(main.WorldRenderPlan, plan), "first exploration redraw");
            AssertThat(main.WorldRenderPlan!.Commands.Any(c => c.Source == SceneDrawSource.Leader)).IsTrue();
            await Search(host);
            AssertThat(main.WorldCash!.Cash).IsEqual(rejected ? 310u : 301u);
            if (rejected)
            {
                SyntheticCampaignFixture.RewriteDomainResource(SyntheticAudio.CreateRixTrack(2), uri);
                await SaveBothAndSelectFirstForLoad(host);
                await Press(host, Key.Enter);
                AssertThat(main.WorldLoadFailure).IsNull();
                AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
                AssertThat(scene.IsDisposed).IsTrue();
                AssertThat(main.CurrentRecoverySlot).IsEqual(1);
                AssertThat(main.WorldCash!.Cash).IsEqual(310u);
                AssertThat(main.AudioSnapshot!.BgmStreamUri).IsEqual(uri);
            }
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase("browse only", Draw, InstallAuto, 0, Timeout = 25000)]
    [TestCase("first item rejects", RequireCash, InstallAuto, 0, Timeout = 25000)]
    [TestCase("no draw", 1, InstallAuto, 0, Timeout = 25000)]
    [TestCase("second item rejects", Draw, RequireCash, 0, Timeout = 25000)]
    [TestCase("auto rejects", Draw, InstallAuto, 0, Timeout = 25000)]
    [TestCase("normal return", Draw, 2, 0, Timeout = 25000)]
    [TestCase("auto opens shop", Draw, InstallAuto, 1, Timeout = 25000)]
    public async Task Only_committed_equipment_replay_advances_the_next_search(
        string scenario, int first, int second, int store)
    {
        using var fixture = CreateCampaign(first, second, store);
        string saves = $"user://world-load-random-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves, battleSeed: 0));
            await host.AwaitUpdates(1);
            var main = host.Main;
            var scene = main.ActiveScene!;
            var session = main.Dynamic!;
            var menu = main.Menu!;
            await Search(host);
            AssertThat(main.WorldCash!.Cash).IsEqual(300u);
            await SaveBothAndSelectFirstForLoad(host);

            bool committed = scenario is "normal return" or "auto opens shop";
            if (scenario != "browse only")
            {
                await Press(host, Key.Enter);
                AssertThat(menu.PendingLoad).IsNull();
                AssertThat(main.WorldLoadFailureTerminal).IsEqual(!committed);
                if (!committed)
                {
                    AssertThat(main.WorldLoadFailure!).Contains(first == RequireCash || second == RequireCash
                        ? "An explicit cash owner is required" : "showBuyMenu store 0 is not authored");
                    await Press(host, Key.Enter);
                    AssertThat(main.WorldLoadFailureTerminal).IsFalse();
                }
            }

            AssertThat(main.WorldLoadFailure).IsNull();
            AssertThat(scene.IsDisposed).IsEqual(committed);
            AssertThat(ReferenceEquals(main.ActiveScene, scene)).IsEqual(!committed);
            AssertThat(ReferenceEquals(main.Dynamic, session)).IsEqual(!committed);
            AssertThat(ReferenceEquals(main.Menu, menu)).IsEqual(!committed);
            AssertThat(main.CurrentRecoverySlot).IsEqual(committed ? 1 : 2);
            if (!committed)
            {
                AssertThat(menu.SelectedSaveSlot).IsEqual(1);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemMenu);
                AssertThat(menu.PendingLoad).IsNull();
                AssertThat(menu.PendingSave).IsNull();
                await Press(host, Key.Escape);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.SystemItems);
                await Press(host, Key.Escape);
                AssertThat(menu.Mode).IsEqual(ExplorationMenuMode.MainMenu);
                await Press(host, Key.Escape);
            }
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            var world = main.Dynamic!.World;
            var npc = world.Objects.Single(o => o.Id == 1);
            AssertThat(world.SceneId).IsEqual(1);
            AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0);
            AssertThat(main.RoleLiveState!.Roles[0].Equipment.ToArray()).ContainsExactly(160, 161, 0, 0, 0, 0);
            AssertThat(world.ObjectScripts[(160, 1)]).IsEqual(committed ? 15 : first);
            AssertThat(world.ObjectScripts[(161, 1)]).IsEqual(store == 1 ? 18 : second);
            AssertThat(npc.TriggerEntry).IsEqual(7);
            if (store == 1)
            {
                await host.WaitFor(() => main.Shop?.Mode == ExplorationShopMode.BuyList, "restored auto call opens store 1");
                await Press(host, Key.Escape);
                await host.WaitFor(() => !main.Dynamic.BlocksSceneUpdates, "shop returns to exploration");
            }
            AssertThat(npc.AutoEntry).IsEqual(store == 1 ? 20 : 0);
            AssertThat(main.Dynamic.PendingAutoShopRequest).IsNull();
            if (store == 1) AssertThat(main.Shop!.Mode).IsEqual(ExplorationShopMode.Closed);
            else AssertThat(main.Shop).IsNull();
            AssertThat(main.WorldCash.Cash).IsEqual(300u);

            // Seed 0: 78, 32, 17, 89. The first search pays 10 without a load, 1 after one draw.
            await Search(host);
            AssertThat(main.WorldCash.Cash).IsEqual(committed ? 301u : 310u);
            AssertThat(main.CurrentRecoverySlot).IsEqual(committed ? 1 : 2);
            AssertThat(main.WorldLoadFailureTerminal).IsFalse();
            AssertThat(main.WorldLostReloadCompletions).IsEqual(0);
            AssertThat(main.WorldLostReloadDiagnostics).IsEqual(0);
            AssertThat(main.Menu.PendingLoad).IsNull();
            AssertThat(main.Dynamic.PendingAutoShopRequest).IsNull();
            if (store == 1) AssertThat(main.Shop!.Mode).IsEqual(ExplorationShopMode.Closed);
            else AssertThat(main.Shop).IsNull();

            if (scenario == "normal return")
            {
                // The host must use the committed session's continuation on the next load too:
                // 17 keeps A's entry, then 89 selects the larger reward from the saved 300.
                await Press(host, Key.Escape);
                await Press(host, Key.Up);
                await Press(host, Key.Enter);
                await Press(host, Key.Down);
                await Press(host, Key.Enter);
                AssertThat(main.Menu.SelectedSaveSlot).IsEqual(1);
                await Press(host, Key.Enter);
                AssertThat(main.Menu.Mode).IsEqual(ExplorationMenuMode.Closed);
                AssertThat(main.Dynamic.World.ObjectScripts[(160, 1)]).IsEqual(Draw);
                AssertThat(main.WorldCash.Cash).IsEqual(300u);
                await Search(host);
                AssertThat(main.WorldCash.Cash).IsEqual(310u);
            }
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    [TestCase(0, Timeout = 25000)]
    [TestCase(1, Timeout = 25000)]
    public async Task Guarded_sprite_change_on_success_uses_the_current_single_replay(int reload)
    {
        // X03-07 is a success-path characterization, not a rejected candidate. In the reference
        // the reload flag can re-enter A/B (17, 89) before B returns. A threshold of 15 separates
        // this host's third draw (17) from the fifth draw after that bounded re-entry (13).
        using var fixture = CreateCampaign(Draw, 25, 0, reload, searchRate: 15);
        string saves = $"user://world-load-guard-{Guid.NewGuid():N}";
        try
        {
            using var host = new WorldBoundaryHost(fixture.CreateConfiguration(language: "en", saveDirectory: saves, battleSeed: 0));
            await host.AwaitUpdates(1);
            await Search(host);
            await SaveBothAndSelectFirstForLoad(host);
            await Press(host, Key.Enter);
            var main = host.Main;
            AssertThat(main.WorldLoadFailureTerminal).IsFalse();
            AssertThat(main.CurrentRecoverySlot).IsEqual(1);
            AssertThat(main.Menu!.Mode).IsEqual(ExplorationMenuMode.Closed);
            var world = main.Dynamic!.World;
            AssertThat(world.ObjectScripts[(160, 1)]).IsEqual(15);
            AssertThat(world.ObjectScripts[(161, 1)]).IsEqual(28);
            AssertThat(world.PlayerSpriteNumbers[0]).IsEqual(2);
            await host.AwaitUpdates(1);
            AssertThat(world.PendingPlayerSpriteReload).IsFalse();
            AssertThat(main.WorldRenderPlan!.Commands.Single(c => c.Source == SceneDrawSource.Leader).ResourceId)
                .IsEqual(reload == 1 ? 2 : 1);
            await Search(host);
            AssertThat(main.WorldCash!.Cash).IsEqual(310u);
            host.AssertHealthy();
        }
        finally
        {
            string path = ProjectSettings.GlobalizePath(saves);
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
    }

    private static async Task Search(WorldBoundaryHost host)
    {
        var cash = host.Main.WorldCash!;
        uint before = cash.Cash;
        host.Tap(Key.Enter);
        await host.WaitFor(() => cash.Cash != before && !host.Main.Dynamic!.BlocksSceneUpdates,
            "search changes cash and returns to exploration");
    }

    private static async Task Press(WorldBoundaryHost host, Key key)
    {
        host.Tap(key);
        await host.AwaitUpdates(1);
        host.AssertHealthy();
    }

    private static async Task SaveBothAndSelectFirstForLoad(WorldBoundaryHost host)
    {
        var menu = host.Main.Menu!;
        await Press(host, Key.Escape);
        if (menu.Entries[menu.SelectedEntry].Page != ExplorationMenuPage.System) await Press(host, Key.Up);
        await Press(host, Key.Enter);
        if (menu.SelectedSystemItem != 0) await Press(host, Key.Up);
        await Press(host, Key.Enter); // Save
        AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Save);
        await Press(host, Key.Enter);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(1);
        await Press(host, Key.Down);
        await Press(host, Key.Enter);
        AssertThat(host.Main.CurrentRecoverySlot).IsEqual(2);
        await Press(host, Key.Escape);
        await Press(host, Key.Down);
        await Press(host, Key.Enter); // Load
        await Press(host, Key.Up);
        AssertThat(menu.SystemIntent).IsEqual(ExplorationSystemIntent.Load);
        AssertThat(menu.SelectedSaveSlot).IsEqual(1);
    }

    private static SyntheticCampaignFixture CreateCampaign(int first, int second, int store, int reload = 0, int searchRate = 50, int replayTrack = 2) =>
        SyntheticCampaignFixture.Create()
            .WithStores(stores => { if (store == 0 && second == InstallAuto) stores.RemoveAll(row => row.StoreId == 0); })
            .WithObjects(objects =>
            {
                objects.Add(new() { ObjectId = 160, View = "item", RawWords = [0, 0, 0, 1, 0, 0, 66] });
                objects.Add(new() { ObjectId = 161, View = "item", RawWords = [0, 0, 0, 2, 0, 0, 66] });
            })
            .WithWords("en", words => { words[160] = "Cap"; words[161] = "Ring"; })
            .WithRoles(roles => { roles[0].Equipment[0] = 160; roles[0].Equipment[1] = 161; })
            .WithEventObject1Trigger(second == SwitchMusic ? 31 : 3)
            // Initial equipment entries 1/2 are safe. Only the first search rewrites them;
            // subsequent searches run the random cash branch at 7, not the equipment scripts.
            .WithCommandsJson($$$"""
                [
                  {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0003","op":"setObjectScript","objectId":160,"value":{{{first}}},"slotIndex":1,"next":"L0004","source":{"index":3,"opcode":144,"operands":[160,{{{first}}},1]}},
                  {"label":"L0004","op":"setObjectScript","objectId":161,"value":{{{second}}},"slotIndex":1,"next":"L0005","source":{"index":4,"opcode":144,"operands":[161,{{{second}}},1]}},
                  {"label":"L0005","op":"changeCash","amount":300,"to":"L0000","next":"L0006","source":{"index":5,"opcode":30,"operands":[300,0,0]}},
                  {"label":"L0006","op":"end","mode":"advance","next":"L0007","source":{"index":6,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0007","op":"randomJump","rate":{{{searchRate}}},"to":"L000A","next":"L0008","source":{"index":7,"opcode":6,"operands":[{{{searchRate}}},10,0]}},
                  {"label":"L0008","op":"changeCash","amount":1,"to":"L0000","next":"L0009","source":{"index":8,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0009","op":"end","mode":"keep","next":"L000A","source":{"index":9,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L000A","op":"changeCash","amount":10,"to":"L0000","next":"L000B","source":{"index":10,"opcode":30,"operands":[10,0,0]}},
                  {"label":"L000B","op":"end","mode":"keep","next":"L000C","source":{"index":11,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L000C","op":"randomJump","rate":50,"to":"L000E","next":"L000D","source":{"index":12,"opcode":6,"operands":[50,14,0]}},
                  {"label":"L000D","op":"end","mode":"keep","next":"L000E","source":{"index":13,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L000E","op":"end","mode":"advance","next":"L000F","source":{"index":14,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L000F","op":"end","mode":"keep","next":"L0010","source":{"index":15,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0010","op":"setAutoEntry","eventObjectId":1,"entry":19,"next":"L0011","source":{"index":16,"opcode":36,"operands":[1,19,0]}},
                  {"label":"L0011","op":"end","mode":"advance","next":"L0012","source":{"index":17,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L0012","op":"end","mode":"keep","next":"L0013","source":{"index":18,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0013","op":"call","to":"L0015","eventObjectId":0,"next":"L0014","source":{"index":19,"opcode":4,"operands":[21,0,0]}},
                  {"label":"L0014","op":"end","mode":"keep","next":"L0015","source":{"index":20,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0015","op":"showBuyMenu","storeId":{{{store}}},"next":"L0016","source":{"index":21,"opcode":38,"operands":[{{{store}}},0,0]}},
                  {"label":"L0016","op":"end","mode":"keep","next":"L0017","source":{"index":22,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0017","op":"changeCash","amount":1,"to":"L0000","next":"L0018","source":{"index":23,"opcode":30,"operands":[1,0,0]}},
                  {"label":"L0018","op":"end","mode":"keep","next":"L0019","source":{"index":24,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0019","op":"randomJump","rate":50,"to":"L001C","next":"L001A","source":{"index":25,"opcode":6,"operands":[50,28,0]}},
                  {"label":"L001A","op":"setPlayerSprite","playerRole":0,"spriteNum":2,"reload":{{{reload}}},"next":"L001B","source":{"index":26,"opcode":101,"operands":[0,2,{{{reload}}}]}},
                  {"label":"L001B","op":"end","mode":"advance","next":"L001C","source":{"index":27,"opcode":1,"operands":[0,0,0]}},
                  {"label":"L001C","op":"end","mode":"keep","next":"L001D","source":{"index":28,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L001D","op":"setMusic","musicId":{{{replayTrack}}},"mode":0,"next":"L001E","source":{"index":29,"opcode":67,"operands":[{{{replayTrack}}},0,0]}},
                  {"label":"L001E","op":"end","mode":"keep","next":"L001F","source":{"index":30,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L001F","op":"setMusic","musicId":1,"mode":0,"next":"L0020","source":{"index":31,"opcode":67,"operands":[1,0,0]}},
                  {"label":"L0020","op":"goto","to":"L0003","limit":0,"next":null,"source":{"index":32,"opcode":3,"operands":[3,0,0]}}
                ]
                """)
            .Build();
}
