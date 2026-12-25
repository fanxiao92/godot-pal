using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Battle;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A8 (#336) formal world + campaign-data Game integration tests verifying
/// first-class player Magic, Item, and Auto-Battle commands, target selection, resource consumption,
/// effect execution, and battle settlement return.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldBattleCommandsTests
{
    // The solo auto-attack fixture earns 80 EXP and crosses one hidden threshold.
    private static async Task ConfirmAutoBattleRewards(MultiSceneWorldHostTests.WorldHost host)
    {
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement);
        var view = host.Main.WorldBattleView!;
        AssertThat(view.SettlementPage is StoryBattleSettlementPage.Rewards { Experience: 80, Cash: 150 }).IsTrue();
        var gain = host.Main.WorldBattle!.Settlement!.Growth.Single().HiddenGains.Single();
        int entered = host.Updates;
        host.Tap(Key.Enter);
        await host.Wait(() => host.Updates > entered);
        AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.Settlement);
        AssertThat(view.SettlementPage is StoryBattleSettlementPage.HiddenGain page && page.Amount == gain.Amount).IsTrue();
        host.Tap(Key.Enter);
    }

    [TestCase(Timeout = 60000)]
    public async Task Presentation_waits_and_real_rng_skip_preserve_identical_owned_result()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"waitForAnyKey","next":"L0006","source":{"index":5,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0006","op":"setPlayingRng","rngId":1,"next":"L0007","source":{"index":6,"opcode":54,"operands":[1,0,0]}},
              {"label":"L0007","op":"playRng","startFrame":0,"endFrame":1,"speed":1,"next":"L0008","source":{"index":7,"opcode":55,"operands":[0,1,1]}},
              {"label":"L0008","op":"waitForAnyKey","next":"L0009","source":{"index":8,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0009","op":"changeCash","amount":7,"to":"L000A","next":"L000A","source":{"index":9,"opcode":30,"operands":[7,10,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":null,"source":{"index":10,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands, battleEndScript: 5, startOnEnter: true);
        using var cutscenes = new CutsceneTitleAndEndingTests.SyntheticCutsceneFixture(includeBattlefield0Fbp: true, outputUri: fixture.RootUri + "/Cutscenes");
        int previousMaxFps = Engine.MaxFps;
        async Task<(string Setup, string Data, BattleResult Result)> Play(int heldUpdates, bool skip)
        {
            using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
                assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
            string accepted = BattleSetupJson.Serialize(request.Session.Setup);
            string fixedData = request.Data.ExportJson();
            AssertThat(accepted).IsEqual(BattleSetupJson.Serialize(request.Setup));
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey");
            int pause = request.Session.PendingPause!.Sequence;
            int parked = host.Updates;
            await host.Wait(() => host.Updates > parked + heldUpdates);
            AssertThat(request.Session.PendingPause?.Sequence ?? -1).IsEqual(pause);
            AssertThat(request.Session.Result is null).IsTrue();
            host.Tap(Key.Space);
            await host.Wait(() => request.Session.PendingPause?.Kind == "playRng"
                && host.Main.ActiveBattleCutscenePlayer is { IsRngPlaying: true, RngFramesPresented: 1 });
            var player = host.Main.ActiveBattleCutscenePlayer!;
            if (skip) host.Tap(Key.Enter);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey" && !player.IsRngPlaying);
            AssertThat(player.RngFramesPresented).OverrideFailureMessage(
                "The skip case must take the actual input-driven RNG skip branch.").IsEqual(skip ? 1 : 2);
            host.Tap(Key.Space);
            await host.Wait(() => !host.Main.WorldBattleActive);
            var result = request.Session.Result!;
            AssertThat(request.Session.OwnsResult(result)).IsTrue();
            var offline = BattleSession.FromJsonPresented(accepted, fixedData);
            offline.SelectAutoBattle();
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pending) offline.Acknowledge(pending.Sequence);
                else offline.Advance();
            }
            BattleResultAssertions.AssertEquivalent(result, offline.Result);
            host.AssertHealthy();
            return (accepted, fixedData, result);
        }
        try
        {
            Engine.MaxFps = 60;
            var fast = await Play(0, false);
            var slow = await Play(7, false);
            var skipped = await Play(7, true);
            foreach (var other in new[] { slow, skipped })
            {
                AssertThat(other.Setup).OverrideFailureMessage("The actual accepted setups must be identical.").IsEqual(fast.Setup);
                AssertThat(other.Data).IsEqual(fast.Data);
                AssertThat(other.Result.EventHash).IsEqual(fast.Result.EventHash);
                AssertThat(other.Result.RandomState).IsEqual(fast.Result.RandomState);
                AssertThat(System.Text.Json.JsonSerializer.Serialize(other.Result)).OverrideFailureMessage(
                    "428_PRESENTATION_CHANGED_OWNED_RESULT").IsEqual(System.Text.Json.JsonSerializer.Serialize(fast.Result));
            }
        }
        finally { Engine.MaxFps = previousMaxFps; }
    }

    [TestCase]
    public void Native_world_authoring_preserves_external_resource_paths_without_cache_registration()
    {
        var saved = new List<(Resource Resource, string Uri)>();
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands,
            onSaved: (resource, uri) => saved.Add((resource, uri)));
        AssertThat(saved.Count).IsGreater(0);
        foreach (var (resource, uri) in saved)
        {
            AssertThat(resource.ResourcePath).IsEqual(uri);
            AssertThat(ResourceLoader.HasCached(uri)).OverrideFailureMessage(
                "Native world authoring must preserve external paths without registering ResourceCache entries.").IsFalse();
        }
        string sceneUri = fixture.RootUri + "/Scenes/Scene-1.tres";
        string sceneText = Godot.FileAccess.GetFileAsString(sceneUri);
        foreach (string relative in new[] { "Maps/Map-1.tres", "Palettes/Palette-0.tres", "Sprites/Sprite-10.tres", "Sprites/Sprite-11.tres" })
            AssertThat(sceneText).Contains("path=\"" + fixture.RootUri + "/" + relative + "\"");
        AssertThat(Godot.FileAccess.GetFileAsString(fixture.RootUri + "/Maps/Map-1.tres"))
            .Contains("path=\"" + fixture.RootUri + "/Tiles/Tiles-1.tres\"");
        var scene = ResourceLoader.Load<PalSceneData>(sceneUri, cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
        AssertThat((scene.SceneId, scene.MapId, scene.WEventObjectIndex, scene.NextEventObjectIndex)).IsEqual((1, 1, 0, 2));
        AssertThat((scene.Map.MapId, scene.Map.Width, scene.Map.Height, scene.Map.RawCells.Length)).IsEqual((1, 64, 128, 16384));
        AssertThat(scene.Map.Tiles.ResourcePath).IsEqual(fixture.RootUri + "/Tiles/Tiles-1.tres");
        AssertThat(scene.Map.Tiles.Frames.Count).IsEqual(2);
        AssertThat(scene.Sprites.Select(sprite => sprite.SpriteId).ToArray()).ContainsExactly(10, 11);
        AssertThat((scene.Sprites[0].Frames[0].Width, scene.Sprites[0].Frames[0].Height)).IsEqual((16, 24));
        AssertThat((scene.Palette.Rgb[1], scene.Palette.Rgb[2])).IsEqual(((byte)40, (byte)80));
        AssertThat(saved.All(item => !ResourceLoader.HasCached(item.Uri))).IsTrue();
    }

    [TestCase(0)]
    [TestCase(37)]
    [TestCase(65535)]
    public void Native_world_baseline_metadata_survives_load_and_new_game(int word)
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands, authorRole: role =>
        {
            role.Avatar = 11; role.BattleSprite = 12; role.SpriteNum = 13; role.NameWord = word;
            role.AttackAll = word; role.PoisonResistance = 17; role.ElementalResistance = [1, 2, 3, 4, 5];
            role.WalkFrames = 3; role.CooperativeMagic = word;
        });
        var native = NativeWorldManifest.Load(fixture.ManifestUri);
        var owner = DynamicEventWorld.CreateNewGame(native.Campaign).RoleLiveState;
        void Check(BattleRoleSnapshot role)
        {
            AssertThat(new[] { role.Avatar, role.BattleSprite, role.SpriteNum, role.NameWord, role.AttackAll,
                role.PoisonResistance, role.WalkFrames, role.CooperativeMagic }).OverrideFailureMessage(
                "World baseline role metadata must survive native load and New Game ownership.")
                .ContainsExactly(11, 12, 13, word, word, 17, 3, word);
            AssertThat(role.ElementalResistance.ToArray()).ContainsExactly(1, 2, 3, 4, 5);
            AssertThat(((IList<int>)role.ElementalResistance).IsReadOnly).IsTrue();
        }
        Check(native.Campaign.InitialRoles[0]);
        Check(owner.Roles[0]);
        native.Manifest.NewGameBaseline.Roles[0].ElementalResistance[0] = 99;
        native.Manifest.NewGameBaseline.Roles[0].CooperativeMagic = 99;
        Check(native.Campaign.InitialRoles[0]);
        Check(owner.Roles[0]);
    }

    [TestCase]
    public void Native_world_baseline_default_empty_elements_keep_five_zero_resistances()
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands);
        var native = NativeWorldManifest.Load(fixture.ManifestUri);
        AssertThat(native.Manifest.NewGameBaseline.Roles[0].ElementalResistance.Length).IsEqual(0);
        AssertThat(native.Campaign.InitialRoles[0].ElementalResistance.ToArray()).ContainsExactly(0, 0, 0, 0, 0);
    }

    [TestCase("Avatar")]
    [TestCase("BattleSprite")]
    [TestCase("SpriteNum")]
    [TestCase("NameWord")]
    [TestCase("AttackAll")]
    [TestCase("PoisonResistance")]
    [TestCase("WalkFrames")]
    [TestCase("CooperativeMagic")]
    public void Native_world_baseline_rejects_invalid_metadata_word(string field)
    {
        foreach (int word in new[] { -1, 65536 })
        {
            using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands, authorRole: role =>
            {
                switch (field)
                {
                    case "Avatar": role.Avatar = word; break;
                    case "BattleSprite": role.BattleSprite = word; break;
                    case "SpriteNum": role.SpriteNum = word; break;
                    case "NameWord": role.NameWord = word; break;
                    case "AttackAll": role.AttackAll = word; break;
                    case "PoisonResistance": role.PoisonResistance = word; break;
                    case "WalkFrames": role.WalkFrames = word; break;
                    case "CooperativeMagic": role.CooperativeMagic = word; break;
                    default: throw new ArgumentOutOfRangeException(nameof(field));
                }
            });
            bool rejected = false;
            try { _ = NativeWorldManifest.Load(fixture.ManifestUri); }
            catch (InvalidDataException error)
            {
                AssertThat(error.Message).IsEqual($"World baseline Role.{field} must be a WORD.");
                rejected = true;
            }
            AssertThat(rejected).OverrideFailureMessage("World baseline WORD metadata must reject an out-of-domain author value.").IsTrue();
        }
    }

    [TestCase(4)]
    [TestCase(6)]
    public void Native_world_baseline_rejects_invalid_element_shape(int length)
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands,
            authorRole: role => role.ElementalResistance = Enumerable.Repeat(1, length).ToArray());
        bool rejected = false;
        try { _ = NativeWorldManifest.Load(fixture.ManifestUri); }
        catch (InvalidDataException error)
        {
            AssertThat(error.Message).IsEqual("World baseline Role.ElementalResistance requires zero or five WORDs.");
            rejected = true;
        }
        AssertThat(rejected).OverrideFailureMessage("World baseline elemental metadata must reject malformed nonempty shape.").IsTrue();
    }

    [TestCase(-1)]
    [TestCase(65536)]
    public void Native_world_baseline_rejects_invalid_element_word(int word)
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands,
            authorRole: role => role.ElementalResistance = [0, 0, word, 0, 0]);
        bool rejected = false;
        try { _ = NativeWorldManifest.Load(fixture.ManifestUri); }
        catch (InvalidDataException error)
        {
            AssertThat(error.Message).IsEqual("World baseline Role.ElementalResistance must contain WORDs.");
            rejected = true;
        }
        AssertThat(rejected).OverrideFailureMessage("World baseline elemental metadata must reject an out-of-domain WORD.").IsTrue();
    }

    [TestCase(0, 1, false, Timeout = 60000)]
    [TestCase(201, 1, false, Timeout = 60000)]
    [TestCase(0, 2, false, Timeout = 60000)]
    [TestCase(201, 2, true, Timeout = 60000)]
    public async Task World_baseline_cooperative_magic_is_the_accepted_current_owner(int cooperativeMagic, int partySize, bool available)
    {
        using var fixture = new SyntheticBattleCommandsFixture(1,
            partySize == 2 ? TwoMemberCatalogRouteCommands : CatalogRouteCommands, catalogRoutes: true,
            authorRole: role => role.CooperativeMagic = cooperativeMagic);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
        AssertThat(host.Main.Dynamic.World.RoleLiveState!.Roles[0].CooperativeMagic).OverrideFailureMessage(
            "World baseline cooperative metadata must reach the current owner before battle capture.").IsEqual(cooperativeMagic);
        AssertThat(request.Setup.State.Roles.Single(role => role.RoleId == 0).CooperativeMagic).IsEqual(cooperativeMagic);
        AssertThat(request.Session.Current.Players[0].CooperativeMagic).IsEqual(cooperativeMagic);
        AssertThat(request.Session.Current.Players.Count).IsEqual(partySize);
        AssertThat(request.Session.QueryCommands(0).Options.Any(option => option.Command.Kind == BattleCommandKind.CooperativeMagic))
            .IsEqual(available);
        host.AssertHealthy();
    }

    [TestCase("default", Timeout = 60000)]
    [TestCase("yes", Timeout = 60000)]
    [TestCase("cancel", Timeout = 60000)]
    public async Task Battle_choice_starts_on_no_and_only_explicit_yes_takes_the_fallthrough(string input)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"confirmNoJump","to":"L0005","next":"L0004","source":{"index":3,"opcode":10,"operands":[5,0,0]}},
              {"label":"L0004","op":"waitForAnyKey","next":"L0005","source":{"index":4,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0005","op":"end","mode":"keep","next":null,"source":{"index":5,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands, turnStartScript: 3);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
        host.Tap(Key.Enter);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.HookDialogue
            && host.Main.WorldBattle?.PendingPause?.Kind == "choice");
        int parked = host.Updates;
        await host.Wait(() => host.Updates > parked + 1);
        var dialog = host.Main.WorldConfirmDialogView!;
        AssertThat(dialog.IsShown).IsTrue();
        AssertThat(dialog.SelectionIsYes).IsFalse();
        if (input != "default")
        {
            host.Tap(Key.Right);
            int moved = host.Updates;
            await host.Wait(() => host.Updates > moved);
            AssertThat(dialog.SelectionIsYes).IsTrue();
        }
        host.Tap(input == "cancel" ? Key.Escape : Key.Enter);
        await host.Wait(() => host.Main.WorldBattle?.PendingPause?.Kind != "choice");
        AssertThat(dialog.IsShown).IsFalse();
        AssertThat(host.Main.WorldBattle?.PendingPause?.Kind == "waitForAnyKey").IsEqual(input == "yes");
        if (input == "yes") host.Tap(Key.Space);
        await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
        host.AssertHealthy();
    }

    [TestCase("palette", Timeout = 60000)]
    [TestCase("opening-palette", Timeout = 60000)]
    [TestCase("opening-day-flag", Timeout = 60000)]
    [TestCase("opening-set-palette", Timeout = 60000)]
    [TestCase("red", Timeout = 60000)]
    [TestCase("red-outer", Timeout = 60000)]
    [TestCase("red-dialog", Timeout = 60000)]
    public async Task Private_battle_palette_and_red_fade_finish_before_the_owned_world_publication(string effect)
    {
        var commands = JsonNode.Parse("""
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"useNightPalette","next":"L0006","source":{"index":5,"opcode":84,"operands":[0,0,0]}},
              {"label":"L0006","op":"waitForAnyKey","next":"L0007","source":{"index":6,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0007","op":"end","mode":"keep","next":null,"source":{"index":7,"opcode":0,"operands":[0,0,0]}}
            ]
            """)!.AsArray();
        bool startsAtNight = effect.StartsWith("opening-", StringComparison.Ordinal);
        bool visibleNight = startsAtNight && effect != "opening-set-palette";
        if (startsAtNight)
        {
            commands[1] = JsonNode.Parse("""{"label":"L0001","op":"useNightPalette","next":"L0002","source":{"index":1,"opcode":84,"operands":[0,0,0]}}""");
            commands[2] = JsonNode.Parse("""{"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}}""");
            commands[5] = JsonNode.Parse(effect switch
            {
                "opening-day-flag" => """{"label":"L0005","op":"useDayPalette","next":"L0006","source":{"index":5,"opcode":83,"operands":[0,0,0]}}""",
                "opening-set-palette" => """{"label":"L0005","op":"setPalette","paletteId":0,"next":"L0006","source":{"index":5,"opcode":139,"operands":[0,0,0]}}""",
                _ => """{"label":"L0005","op":"waitForAnyKey","next":"L0006","source":{"index":5,"opcode":77,"operands":[0,0,0]}}"""
            });
            if (effect == "opening-palette")
                commands[6] = JsonNode.Parse("""{"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}}""");
        }
        bool redEffect = effect.StartsWith("red", StringComparison.Ordinal);
        if (redEffect)
        {
            commands[5] = JsonNode.Parse("""{"label":"L0005","op":"fadeToRed","next":"L0006","source":{"index":5,"opcode":79,"operands":[0,0,0]}}""");
            commands[6] = JsonNode.Parse("""{"label":"L0006","op":"end","mode":"keep","next":"L0007","source":{"index":6,"opcode":0,"operands":[0,0,0]}}""");
        }
        if (effect == "red-outer")
        {
            commands[2] = JsonNode.Parse("""{"label":"L0002","op":"fadeToRed","next":"L0003","source":{"index":2,"opcode":79,"operands":[0,0,0]}}""");
            commands[3] = JsonNode.Parse("""{"label":"L0003","op":"delay","delayUnits":2,"next":"L0004","source":{"index":3,"opcode":133,"operands":[2,0,0]}}""");
        }
        if (effect == "red-dialog")
            commands[6] = JsonNode.Parse("""{"label":"L0006","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0007","source":{"index":6,"opcode":65535,"operands":[1,0,0]}}""");
        using var fixture = new SyntheticBattleCommandsFixture(1, commands.ToJsonString(), battleEndScript: 5,
            rngDialogue: effect == "red-dialog", distinctNightPalette: true);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
            var compositor = host.Main.WorldBattleView!.Compositor!;
            if (startsAtNight)
            {
                AssertThat(host.Main.Dynamic.World.NightPalette).IsTrue();
                AssertThat(compositor.Palette.CopyActivePalette()[42] == new PaletteRgb(7, 8, 9))
                    .OverrideFailureMessage("The accepted opening palette must be presented by the battle compositor.").IsTrue();
            }
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            ScreenTransitionSession? red = null;
            if (redEffect)
            {
                int entered = host.Updates;
                await host.Wait(() => host.Updates >= entered + 4);
                AssertThat(host.Main.WorldBattleActive && host.Main.ActiveWorldTransition is { Spec.Kind: ScreenTransitionKind.FadeToRed }
                    && host.Main.Dynamic.World.LastFadeToRedSpec is null)
                    .OverrideFailureMessage("The private red-fade driver must finish before the owned world publication.").IsTrue();
                red = host.Main.ActiveWorldTransition!;
                AssertThat(red.IsCompleted).IsFalse();
                AssertThat((red.Spec.StepCount, red.Spec.StepIntervalMs)).IsEqual((32, 75));
                AssertThat(request.Session.PendingPause?.Kind).IsEqual("fadeToRed");
                if (effect == "red-dialog")
                {
                    await host.Wait(() => request.Session.PendingPause?.Kind == "display");
                    AssertThat(red.IsCompleted).IsTrue();
                    int restores = host.Main.WorldDialogueBackgroundRestoreCount;
                    await host.Wait(() => host.Main.Display?.Current?.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.WaitingForAdvance);
                    host.Tap(Key.Enter);
                    await host.Wait(() => host.Main.WorldDialogueBackgroundRestoreCount > restores
                        && host.Main.Display?.Current?.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.WaitingForAdvance);
                    host.Tap(Key.Enter);
                }
                await host.Wait(() => !host.Main.WorldBattleActive);
                AssertThat(red.IsCompleted).IsTrue();
                AssertThat(compositor.Palette.CopyActivePalette()[42]).IsEqual(new PaletteRgb(125, 0, 0));
                AssertThat(compositor.Palette.CopyActivePalette()[79]).IsEqual(new PaletteRgb(237, 40, 80));
            }
            else
            {
                await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey"
                    && host.Main.WorldBattleMode == StoryBattlePresentation.HookDialogue);
                var expected = visibleNight ? new PaletteRgb(7, 8, 9) : new PaletteRgb(126, 40, 80);
                AssertThat(compositor.Palette.CopyActivePalette()[42]).IsEqual(expected);
                AssertThat(host.Main.WorldAppliedNightPalette).IsEqual(visibleNight);
                AssertThat(host.Main.Dynamic.World.NightPalette).IsEqual(startsAtNight);
                host.Tap(Key.Space);
                await host.Wait(() => !host.Main.WorldBattleActive);
            }
            int returned = host.Updates;
            if (effect == "red-outer")
            {
                AssertThat(ReferenceEquals(red, host.Main.ActiveWorldTransition)).IsTrue();
                var outerSpec = host.Main.Dynamic!.World.LastFadeToRedSpec!;
                AssertThat(ReferenceEquals(red!.Spec, outerSpec)).IsFalse();
                AssertThat(outerSpec.Kind).IsEqual(ScreenTransitionKind.FadeToRed);
                AssertThat((outerSpec.StepCount, outerSpec.StepIntervalMs)).IsEqual((32, 75));
                ScreenTransitionSession? outerRed = null;
                int observed = 0;
                await host.Wait(() =>
                {
                    observed++;
                    AssertThat(host.Updates).IsEqual(returned + observed);
                    var active = host.Main.ActiveWorldTransition!;
                    if (observed == 1)
                    {
                        outerRed = active;
                        AssertThat(ReferenceEquals(red, active)).IsFalse();
                        AssertThat((active.CurrentStep, active.ElapsedMs)).IsEqual((0, 0));
                    }
                    else AssertThat(ReferenceEquals(outerRed, active)).IsTrue();
                    AssertThat(ReferenceEquals(outerSpec, active.Spec)).IsTrue();
                    AssertThat(ReferenceEquals(outerSpec, host.Main.Dynamic!.World.LastFadeToRedSpec)).IsTrue();
                    var pending = host.Main.ActiveWorldTriggerScript?.PendingTransition;
                    AssertThat(ReferenceEquals(outerSpec, pending?.ScreenTransition)).IsTrue();
                    AssertOuterRedStep(active, compositor.Palette.ActivePalette);
                    return observed == 4;
                });
                await host.Wait(() => outerRed!.IsCompleted);
                AssertThat(compositor.Palette.CopyActivePalette()[42]).IsEqual(new PaletteRgb(95, 0, 0));
                AssertThat(compositor.Palette.ActivePalette[79]).IsEqual(new PaletteRgb(237, 40, 80));
            }
            else
            {
                await host.Wait(() => host.Updates >= returned + 4);
                AssertThat(compositor.Palette.CopyActivePalette()[42]).IsEqual(redEffect ? new PaletteRgb(125, 0, 0)
                    : visibleNight ? new PaletteRgb(7, 8, 9) : new PaletteRgb(126, 40, 80));
                if (!redEffect) AssertThat(host.Main.Dynamic!.World.NightPalette).IsEqual(effect != "opening-day-flag");
                if (red is not null) AssertThat(ReferenceEquals(red, host.Main.ActiveWorldTransition)).IsTrue();
            }
            var offline = BattleSession.FromJsonPresented(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAutoBattle();
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result!.EventHash);
            BattleResultAssertions.AssertEquivalent(offline.Result, request.Session.Result);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = previousMaxFps; }
    }

    private static void AssertOuterRedStep(ScreenTransitionSession fade, ReadOnlySpan<PaletteRgb> palette)
    {
        AssertThat(fade.IsCompleted).IsFalse();
        AssertThat(fade.CurrentStep).IsEqual(fade.ElapsedMs / 75);
        // Fixture index 42 reaches its final color at step 4, well before the 32-step fade completes.
        byte expectedRed = fade.CurrentStep switch { 0 => 125, 1 => 117, 2 => 109, 3 => 101, _ => 95 };
        AssertThat(palette[42]).IsEqual(new PaletteRgb(expectedRed, 0, 0));
        AssertThat(palette[79]).IsEqual(new PaletteRgb(237, 40, 80));
    }

    [TestCase(16, 16, 16, 125)]
    [TestCase(54, 0, 85, 117)]
    [TestCase(50, 50, 50, 109)]
    [TestCase(0, 0, 150, 109)]
    [TestCase(75, 150, 75, 95)]
    public void Outer_red_fade_four_updates_follow_elapsed_time(int secondMs, int thirdMs, int fourthMs, int expectedRed)
    {
        var handoff = new PaletteRgb[ScreenTransitionSession.PaletteSize];
        handoff[42] = new PaletteRgb(125, 0, 0);
        handoff[79] = new PaletteRgb(237, 40, 80);
        var fade = ScreenTransitionSession.Start(ScreenTransitionSpec.FadeToRed(0, false), handoff);
        AssertOuterRedStep(fade, fade.CurrentPalette);
        foreach (int delta in new[] { secondMs, thirdMs, fourthMs })
        {
            fade.Advance(delta);
            AssertOuterRedStep(fade, fade.CurrentPalette);
        }
        AssertThat((int)fade.CurrentPalette[42].R).IsEqual(expectedRed);
    }

    [TestCase(false, false, Timeout = 60000)]
    [TestCase(true, false, Timeout = 60000)]
    [TestCase(false, true, Timeout = 60000)]
    public async Task Private_battle_rng_dialogue_restores_its_frame_and_hands_canvas_back_before_outer_redraw(
        bool fadeBeforeRng, bool battleRedraw)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"redraw","delayUnits":1,"updateGestures":0,"next":"L0003","source":{"index":2,"opcode":5,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"setPlayingRng","rngId":1,"next":"L0006","source":{"index":5,"opcode":54,"operands":[1,0,0]}},
              {"label":"L0006","op":"playRng","startFrame":0,"endFrame":1,"speed":16,"next":"L0007","source":{"index":6,"opcode":55,"operands":[0,1,16]}},
              {"label":"L0007","op":"setDialog","box":"lower","portraitId":1,"color":42,"rngWord":1,"next":"L0008","source":{"index":7,"opcode":61,"operands":[1,42,1]}},
              {"label":"L0008","op":"showDialog","messageId":1,"descriptionLineWord":0,"next":"L0009","source":{"index":8,"opcode":65535,"operands":[1,0,0]}},
              {"label":"L0009","op":"waitForAnyKey","next":"L000A","source":{"index":9,"opcode":77,"operands":[0,0,0]}},
              {"label":"L000A","op":"end","mode":"keep","next":null,"source":{"index":10,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        string selectedCommands = commands;
        if (fadeBeforeRng)
        {
            var input = JsonNode.Parse(commands)!.AsArray();
            input[1] = JsonNode.Parse("""{"label":"L0001","op":"fadeOut","delay":0,"next":"L0002","source":{"index":1,"opcode":80,"operands":[0,0,0]}}""");
            input[2] = JsonNode.Parse("""{"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}}""");
            input[3] = JsonNode.Parse("""{"label":"L0003","op":"redraw","delayUnits":1,"updateGestures":0,"next":"L0004","source":{"index":3,"opcode":5,"operands":[1,0,0]}}""");
            selectedCommands = input.ToJsonString();
        }
        if (battleRedraw)
        {
            var input = JsonNode.Parse(selectedCommands)!.AsArray();
            input[9] = JsonNode.Parse("""{"label":"L0009","op":"redraw","delayUnits":100,"updateGestures":1,"next":"L000A","source":{"index":9,"opcode":5,"operands":[0,100,1]}}""");
            input[10] = JsonNode.Parse("""{"label":"L000A","op":"waitForAnyKey","next":"L000B","source":{"index":10,"opcode":77,"operands":[0,0,0]}}""");
            input.Add(JsonNode.Parse("""{"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}"""));
            selectedCommands = input.ToJsonString();
        }
        using var fixture = new SyntheticBattleCommandsFixture(1, selectedCommands, battleEndScript: 5, rngDialogue: true);
        AssertThat(ResourceLoader.Exists(fixture.RootUri + "/Dialogue/Dialogue/Portrait-001.tres")).IsTrue();
        using var cutscenes = new CutsceneTitleAndEndingTests.SyntheticCutsceneFixture(includeBattlefield0Fbp: true, outputUri: fixture.RootUri + "/Cutscenes");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            var canvas = host.Main.Dynamic!.World.CutsceneCanvas;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var request = host.Main.Dynamic.Trigger!.PendingBattle!;
            var compositor = host.Main.WorldBattleView!.Compositor!;
            int backups = compositor.BackupCount, screenRestores = compositor.RestoreCount;
            AssertThat(host.Main.Dynamic.World.NeedToFadeIn).IsEqual(fadeBeforeRng);
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => request.Session.PendingPause?.Kind == "display"
                && host.Main.Display?.Current?.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.WaitingForAdvance);
            AssertThat(canvas.Revision == 0 && !canvas.HasBackup && host.Main.WorldCutscenePlayer!.RngFramesPresented == 0)
                .OverrideFailureMessage("Private RNG playback and dialogue backup must not mutate or use the exploration canvas owner before the owned ACK.").IsTrue();
            AssertThat(request.Session.State.WorldEffects.Any(e => e.Op == "setDialog")).IsTrue();
            AssertThat(host.Main.Dynamic.Trigger.Context.PlayingRng).IsFalse();
            AssertThat(request.Session.State.WorldEffects.Any(e => e.Op == "playRng")).IsTrue();
            AssertThat(host.Main.Dynamic.World.NeedToFadeIn).IsEqual(fadeBeforeRng);
            AssertThat(compositor.BackupCount).IsEqual(backups + 1);
            AssertThat(compositor.Palette.CopyActivePalette()[42]).IsEqual(new PaletteRgb(126, 40, 80));
            var privatePlayer = host.Main.ActiveBattleCutscenePlayer!;
            AssertThat(privatePlayer.RngFramesPresented).IsEqual(2);
            AssertThat(privatePlayer.IsOverlayVisible).IsTrue();
            AssertThat(new[] { privatePlayer.CanvasRg8Buffer![0], privatePlayer.CanvasRg8Buffer[2],
                privatePlayer.CanvasRg8Buffer[4], privatePlayer.CanvasRg8Buffer[6] }).ContainsExactly((byte)42, (byte)43, (byte)44, (byte)45);
            int restores = host.Main.WorldDialogueBackgroundRestoreCount;
            var explorationPlan = host.Main.WorldRenderPlan;
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldDialogueBackgroundRestoreCount > restores);
            AssertThat(canvas.Revision).IsEqual(0);
            AssertThat(ReferenceEquals(explorationPlan, host.Main.WorldRenderPlan)).IsTrue();
            AssertThat(ReferenceEquals(privatePlayer, host.Main.ActiveBattleCutscenePlayer)).IsTrue();
            AssertThat(privatePlayer.IsOverlayVisible).IsTrue();
            AssertThat(new[] { privatePlayer.CanvasRg8Buffer![0], privatePlayer.CanvasRg8Buffer[2],
                privatePlayer.CanvasRg8Buffer[4], privatePlayer.CanvasRg8Buffer[6] }).ContainsExactly((byte)42, (byte)43, (byte)44, (byte)45);
            await host.Wait(() => host.Main.Display!.Current!.Phase == Pal.Core.Dialogue.DialogueDisplayPhase.WaitingForAdvance);
            host.Tap(Key.Enter);
            await host.Wait(() => request.Session.PendingPause?.Kind is "redraw" or "waitForAnyKey");
            AssertThat(request.Session.PendingPause!.Kind).IsEqual("waitForAnyKey");
            AssertThat(compositor.RestoreCount).IsEqual(screenRestores + (battleRedraw ? 1 : 0));
            host.Tap(Key.Space);
            await host.Wait(() => !host.Main.WorldBattleActive);
            int returned = host.Updates;
            await host.Wait(() => host.Updates >= returned + 2);
            AssertThat(ReferenceEquals(canvas, host.Main.Dynamic.World.CutsceneCanvas)).IsTrue();
            AssertThat(canvas.HasBackup).IsTrue();
            // Two native frames and one restore per redraw, never replay the private restore twice.
            AssertThat(canvas.Revision).IsEqual(battleRedraw ? 4 : 3);
            AssertThat(compositor.BackupCount).IsEqual(backups + 1);
            AssertThat(compositor.RestoreCount).IsEqual(screenRestores + (battleRedraw ? 2 : 1));
            AssertThat(host.Main.Dynamic.World.NeedToFadeIn).IsFalse();
            AssertThat(canvas.Pixels[..4].ToArray()).ContainsExactly((byte)42, (byte)43, (byte)44, (byte)45);
            AssertThat(canvas.BackupPixels[..4].ToArray()).ContainsExactly((byte)42, (byte)43, (byte)44, (byte)45);
            var offline = BattleSession.FromJsonPresented(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAutoBattle();
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result!.EventHash);
            BattleResultAssertions.AssertEquivalent(offline.Result, request.Session.Result);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(Timeout = 60000)]
    public async Task Private_battle_buffers_wave_and_shake_are_presented_before_owned_outer_restore()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"restoreScreen","next":"L0003","source":{"index":2,"opcode":142,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"backupScreen","next":"L0006","source":{"index":5,"opcode":166,"operands":[0,0,0]}},
              {"label":"L0006","op":"shakeScreen","times":3,"level":0,"next":"L0007","source":{"index":6,"opcode":53,"operands":[3,0,0]}},
              {"label":"L0007","op":"waveScreen","level":5,"progression":1,"next":"L0008","source":{"index":7,"opcode":113,"operands":[5,1,0]}},
              {"label":"L0008","op":"delay","delayUnits":2,"next":"L0009","source":{"index":8,"opcode":133,"operands":[2,0,0]}},
              {"label":"L0009","op":"restoreScreen","next":"L000A","source":{"index":9,"opcode":142,"operands":[0,0,0]}},
              {"label":"L000A","op":"waitForAnyKey","next":"L000B","source":{"index":10,"opcode":77,"operands":[0,0,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands, battleEndScript: 5);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        bool sawShake = false, sawWave = false;
        void Sample()
        {
            var compositor = host.Main.WorldBattleView?.Compositor;
            sawShake |= compositor?.ShakeOffsetY is < 0 or > 0;
            sawWave |= compositor?.WaveLevel > 0;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
            var compositor = host.Main.WorldBattleView!.Compositor!;
            int backups = compositor.BackupCount, restores = compositor.RestoreCount;
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey"
                && host.Main.WorldBattleMode == StoryBattlePresentation.HookDialogue);
            AssertThat(compositor.BackupCount == backups + 1 && compositor.RestoreCount == restores + 1
                && sawShake && sawWave).OverrideFailureMessage(
                "Private buffer, wave and shake intents must reach the active battle compositor before the owned ACK.").IsTrue();
            AssertThat(compositor.IsShowingBackup).IsTrue();
            AssertThat(host.Main.Dynamic.World.ScreenBackupRevision).IsEqual(0);
            AssertThat(host.Main.Dynamic.World.ScreenRestoreRevision).IsEqual(0);
            AssertThat(host.Main.Dynamic.World.ScreenWave).IsEqual(0);
            host.Tap(Key.Space);
            await host.Wait(() => !host.Main.WorldBattleActive);
            int returnedUpdate = host.Updates;
            await host.Wait(() => host.Updates >= returnedUpdate + 2);
            AssertThat(compositor.BackupCount).IsEqual(backups + 1);
            AssertThat(compositor.RestoreCount).IsEqual(restores + 2); // one private restore, then the real outer restore
            AssertThat(host.Main.Dynamic.World.ScreenBackupRevision).IsEqual(1);
            AssertThat(host.Main.Dynamic.World.ScreenRestoreRevision).IsEqual(2);
            var offline = BattleSession.FromJsonPresented(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAutoBattle();
            for (int step = 0; step < 100 && offline.Result is null; step++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result!.EventHash).IsEqual(request.Session.Result!.EventHash);
            BattleResultAssertions.AssertEquivalent(offline.Result, request.Session.Result);
            host.AssertHealthy();
        }
        finally { host.Main.UpdateCompleted -= Sample; Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(Timeout = 60000)]
    public async Task Private_battle_fade_to_scene_replaces_an_older_backup_once_before_fading()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"backupScreen","next":"L0006","source":{"index":5,"opcode":166,"operands":[0,0,0]}},
              {"label":"L0006","op":"fadeToScene","next":"L0007","source":{"index":6,"opcode":155,"operands":[0,0,0]}},
              {"label":"L0007","op":"waitForAnyKey","next":"L0008","source":{"index":7,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0008","op":"end","mode":"keep","next":null,"source":{"index":8,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands, battleEndScript: 5);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        int previousMaxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
            var compositor = host.Main.WorldBattleView!.Compositor!;
            int backups = compositor.BackupCount;
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => request.Session.PendingPause?.Kind == "waitForAnyKey"
                && host.Main.WorldBattleMode == StoryBattlePresentation.HookDialogue, 600);
            AssertThat(compositor.BackupCount).OverrideFailureMessage(
                "0x009B fadeToScene in battle must unconditionally back up the current screen even when an older backup exists.").IsEqual(backups + 2);
            host.Tap(Key.Space);
            await host.Wait(() => !host.Main.WorldBattleActive);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = previousMaxFps; }
    }

    [TestCase(Key.H, Timeout = 60000)]
    [TestCase(Key.Up, Timeout = 60000)]
    public async Task Private_battle_any_key_and_screen_receipts_follow_real_updates_without_early_world_commit(Key anyKey)
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0002","source":{"index":1,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"waitForAnyKey","next":"L0006","source":{"index":5,"opcode":77,"operands":[0,0,0]}},
              {"label":"L0006","op":"fadeOut","delay":0,"next":"L0007","source":{"index":6,"opcode":80,"operands":[0,0,0]}},
              {"label":"L0007","op":"fadeIn","delay":0,"next":"L0008","source":{"index":7,"opcode":81,"operands":[0,0,0]}},
              {"label":"L0008","op":"stopMusic","fadeUnits":0,"next":"L0009","source":{"index":8,"opcode":119,"operands":[0,0,0]}},
              {"label":"L0009","op":"playCdMusic","track":-1,"musicId":7,"next":"L000A","source":{"index":9,"opcode":163,"operands":[65535,7,0]}},
              {"label":"L000A","op":"setState","eventObjectId":2,"state":9,"next":"L000B","source":{"index":10,"opcode":73,"operands":[2,9,0]}},
              {"label":"L000B","op":"end","mode":"keep","next":null,"source":{"index":11,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands, battleEndScript: 5);
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, battleSeed: 1));
        bool sawFade = false, sawCompletedFade = false, sawPrivateFade = false;
        ScreenTransitionSession? firstFade = null;
        int previousMaxFps = Engine.MaxFps;
        bool prematureFadeReceipt = false;
        void Sample()
        {
            if (host.Main.ActiveWorldTransition is { Spec.Kind: ScreenTransitionKind.FadeOut } driver)
            {
                firstFade ??= driver;
                sawFade = true;
                sawPrivateFade |= host.Main.WorldBattle?.PendingPause?.Kind == "fadeOut"
                    && !host.Main.Dynamic!.World.NeedToFadeIn && host.Main.WorldBattle.Result is null;
            }
            sawCompletedFade |= firstFade?.IsCompleted == true;
            if (firstFade is { IsCompleted: false } && host.Main.WorldBattle?.PendingPause?.Kind != "fadeOut")
                prematureFadeReceipt = true;
        }
        host.Main.UpdateCompleted += Sample;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var session = host.Main.WorldBattle!;
            var request = host.Main.Dynamic!.Trigger!.PendingBattle!;
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.HookDialogue
                && session.PendingPause?.Kind == "waitForAnyKey");
            int waiting = session.PendingPause!.Sequence;
            int before = host.Updates;
            await host.Wait(() => host.Updates >= before + 3);
            AssertThat(session.PendingPause!.Sequence).IsEqual(waiting);
            var leaderBefore = host.Main.Dynamic.World.Leader;
            host.Tap(anyKey);
            before = host.Updates;
            await host.Wait(() => host.Updates >= before + 4);
            AssertThat(session.PendingPause?.Sequence != waiting).OverrideFailureMessage(
                "Only search/menu keys may receipt a 0x004D pause.").IsFalse();
            AssertThat(sawFade).IsFalse();
            host.Tap(anyKey == Key.H ? Key.Escape : Key.Enter);
            before = host.Updates;
            await host.Wait(() => host.Updates >= before + 4);
            AssertThat(session.PendingPause?.Sequence != waiting).IsTrue();
            AssertThat(sawFade).OverrideFailureMessage("The private transition must expose the existing real screen driver.").IsTrue();
            AssertThat(sawPrivateFade).IsTrue();
            await host.Wait(() => !host.Main.WorldBattleActive);
            AssertThat(sawCompletedFade).IsTrue();
            AssertThat(prematureFadeReceipt).IsFalse();
            AssertThat(session.Result is not null).IsTrue();
            AssertThat(host.Main.Dynamic!.World.AllObjects.Single(row => row.Id == 2).State).IsEqual(9);
            AssertThat(host.Main.Dynamic.World.Audio.PersistedMusic).IsEqual(new TriggerMusicState(7, 0));
            AssertThat(host.Main.Dynamic.World.LastStopMusicRequest!.FadeSeconds).IsEqual(2);
            AssertThat(host.Main.Dynamic.World.LastCdMusicRequest!.Track).IsEqual(-1);
            var offline = BattleSession.FromJsonPresented(BattleSetupJson.Serialize(request.Setup), request.Data.ExportJson());
            offline.SelectAutoBattle();
            for (int action = 0; action < 100 && offline.Result is null; action++)
            {
                if (offline.PendingPause is { } pause) AssertThat(offline.Acknowledge(pause.Sequence)).IsTrue();
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.EventHash).IsEqual(session.Result!.EventHash);
            BattleResultAssertions.AssertEquivalent(offline.Result, session.Result);
            before = host.Updates;
            await host.Wait(() => host.Updates >= before + 3);
            AssertThat(host.Main.Dynamic.World.Leader.X).IsEqual(leaderBefore.X);
            AssertThat(host.Main.Dynamic.World.Leader.Y).IsEqual(leaderBefore.Y);
            host.AssertHealthy();
        }
        finally
        {
            host.Main.UpdateCompleted -= Sample;
            Engine.MaxFps = previousMaxFps;
        }
    }

#if DEBUG
    [TestCase(Timeout = 20000)]
    public void Battle_export_configuration_rejects_unsafe_path_components_before_any_file_output()
    {
        foreach (string invalid in new[] { ".artifacts/C:/outside", ".artifacts/C:relative", ".artifacts/file:stream",
            ".artifacts/CON", ".artifacts/con.txt", ".artifacts/NUL", ".artifacts/COM1", ".artifacts/LPT9.log",
            ".artifacts/end.", ".artifacts/end ", ".artifacts/a?b", ".artifacts/a*b", ".artifacts/a\"b",
            ".artifacts/a<b", ".artifacts/a>b", ".artifacts/a|b", ".artifacts/a\u0001b", ".artifacts/../outside",
            ".artifacts//outside", "C:/.artifacts/outside", "/.artifacts/outside", "\\server\\.artifacts\\outside" })
        {
            bool rejected = false;
            try
            {
                GameSceneConfiguration.Create(assetRootUri: "res://Tests", titleMenu: false)
                    .WithBattleExportDirectory(invalid);
            }
            catch (InvalidDataException) { rejected = true; }
            AssertThat(rejected).OverrideFailureMessage(
                "Battle export must reject unsafe path before file output: " + invalid).IsTrue();
        }
        var valid = GameSceneConfiguration.Create(assetRootUri: "res://Tests", titleMenu: false)
            .WithBattleExportDirectory(".artifacts/422-424/safe_export.1");
        AssertThat(valid.BattleExportDirectory).IsEqual(".artifacts/422-424/safe_export.1");
    }

    [TestCase(Timeout = 60000)]
    public async Task Native_battle_exports_complete_setup_before_play_and_reopens_through_the_same_offline_entry()
    {
        const string commands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;
        using var fixture = new SyntheticBattleCommandsFixture(1, commands);
        string artifacts = ".artifacts/422-424/game-export/" + Guid.NewGuid().ToString("N");
        string saves = "user://battle-setup-export-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
                assetRootUri: fixture.RootUri, titleMenu: false, saveDirectory: saves, battleSeed: 1)
            .WithBattleExportDirectory(artifacts);
        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        int previousMaxFps = Engine.MaxFps;
        try
        {
            // Bound this fixture's render scheduling without changing the business clock.
            Engine.MaxFps = 60;
            AssertThat(Engine.MaxFps).IsEqual(60);
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            AssertThat(host.Main.WorldBattleActive).IsFalse();
            host.Tap(Key.Enter);
            // Stop at the first active update, not the first update with a complete export.
            await host.Wait(() => host.Main.WorldBattleActive);
            var receipt = host.Main.LastBattleSetupExport;
            var captured = host.Main.LastBattleSetup;
            var acceptedRequest = host.Main.Dynamic!.Trigger!.PendingBattle!;
            _ = AcceptedBattleExportAssertions.Read(host.Main, acceptedRequest, artifacts);
            AssertThat(receipt is not null && captured is not null).OverrideFailureMessage(
                "The first battle update must expose its complete setup and separate fixed-data export.").IsTrue();
            string repository = FindRepositoryForExportTest();
            string setupJson = File.ReadAllText(Path.Combine(repository, receipt!.SetupPath));
            string fixedJson = File.ReadAllText(Path.Combine(repository, receipt.FixedDataPath));
            var parsed = BattleSetupJson.Deserialize(setupJson);
            AssertThat(BattleSetupJson.Serialize(parsed)).IsEqual(BattleSetupJson.Serialize(captured!));
            AssertThat(parsed.RandomState).IsEqual(1015568748u);
            AssertThat(parsed.State.Roles.Count).IsEqual(6);
            AssertThat(parsed.State.Equipment.Registers.Count).IsEqual(42);
            AssertThat(parsed.State.Poisons[0].Slots.Count).IsEqual(16);
            AssertThat(parsed.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(2);
            AssertThat(parsed.Configuration.EnemyTeamId).IsEqual(1);
            AssertThat(parsed.Configuration.IsBoss).IsTrue();
            AssertThat(parsed.Configuration.NextAddress).IsEqual(3);
            AssertThat(setupJson.Contains("initialRoles", StringComparison.Ordinal)).IsFalse();
            AssertThat(Path.IsPathRooted(receipt.SetupPath)).IsFalse();
            AssertThat(receipt.SetupPath.StartsWith(artifacts + "/", StringComparison.Ordinal)).IsTrue();
            var offline = BattleSession.FromJsonPresented(setupJson, fixedJson);
            AssertThat(offline.Current.Players[0].Hp).IsEqual(host.Main.WorldBattle!.Current.Players[0].Hp);
            AssertThat(offline.Current.Players[0].Mp).IsEqual(50);
            AssertThat(offline.Current.Enemies[0].Hp).IsEqual(250);
            offline.SelectAutoBattle();
            for (int action = 0; action < 100 && offline.Result is null; action++)
            {
                if (offline.PendingPause is { } pause) offline.Acknowledge(pause.Sequence);
                else AssertThat(offline.Advance()).IsTrue();
            }
            AssertThat(offline.Result is not null).IsTrue();
            AssertThat(offline.Result!.Outcome).IsEqual(ClassicBattlePhase.Won);
            int automaticUpdates = host.Updates;
            host.Tap(Key.A);
            await ConfirmAutoBattleRewards(host);
            await host.Wait(() => !host.Main.WorldBattleActive);
            AssertThat(host.Updates - automaticUpdates).IsLessEqual(240);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(offline.Result.Outcome);
            AssertThat(acceptedRequest!.Session.Result is not null).IsTrue();
            AssertThat(offline.Result.EventHash).IsEqual(acceptedRequest.Session.Result!.EventHash);
            AssertThat(System.Text.Json.JsonSerializer.Serialize(offline.Result))
                .IsEqual(System.Text.Json.JsonSerializer.Serialize(acceptedRequest.Session.Result));
            AssertThat(offline.Result.State.Script.AutoBattle).IsEqual(host.Main.Dynamic!.World.AutoBattle);
            foreach (var role in offline.Result.State.Roles)
            {
                AssertThat(host.Main.RoleLiveState!.Roles[role.RoleId].Hp).IsEqual(role.Hp);
                AssertThat(host.Main.RoleLiveState.Roles[role.RoleId].Mp).IsEqual(role.Mp);
            }
            AssertThat(BattleSetupJson.Serialize(captured!)).IsEqual(setupJson);
            AssertThat(File.ReadAllText(Path.Combine(repository, receipt.SetupPath))).IsEqual(setupJson);
        }
        finally
        {
            Engine.MaxFps = previousMaxFps;
            CleanupNamespace(saves);
            AssertThat(Engine.MaxFps).IsEqual(previousMaxFps);
        }
    }

    private static string FindRepositoryForExportTest()
    {
        for (var directory = new DirectoryInfo(ProjectSettings.GlobalizePath("res://")); directory is not null; directory = directory.Parent)
            if (File.Exists(Path.Combine(directory.FullName, "GodotPal.sln"))) return directory.FullName;
        throw new InvalidOperationException("The test repository root was not found.");
    }
#endif

    [TestCase(Timeout = 60000)]
    public async Task World_battle_magic_item_and_auto_battle_commands_consume_resources_execute_and_settle()
    {
        // L0001: addItem item=101 count=2 (0x001F) -> gives player 2 healing herbs
        // L0002: startBattle team=1, boss=false, loss=null, flee=null (0x0007)
        // L0003: setState obj=2, state=5 (post-win marker)
        // L0004: end keep
        // L0005: changeHp scope=0 amount=30 (item 101 healing script!)
        // L0006: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"setState","eventObjectId":2,"state":5,"next":"L0004","source":{"index":3,"opcode":73,"operands":[2,5,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticBattleCommandsFixture(obj1Trigger: 1, commandsJson: commandsJson);
        string saveRoot = "user://m10-a8-battle-cmds-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            // Trigger battle (gives 2x item 101 then enters battle against 250-HP enemy)
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var trigger = host.Main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;

            int mpBeforeMagic = host.Main.WorldBattle!.Current.Players[0].Mp;
            int enemyHpBeforeMagic = host.Main.WorldBattle.Current.Enemies[0].Hp;
            AssertThat(mpBeforeMagic).IsEqual(50);
            AssertThat(enemyHpBeforeMagic).IsEqual(250);

            // 1. Player Magic command: M -> MagicMenu -> Enter (select spell 201, cost 15 MP, baseDamage 60) -> TargetMenu -> Enter
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.Count).IsEqual(1);
            AssertThat(host.Main.WorldBattleMagicChoices[0]).IsEqual(201);

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle.Current.Round >= 1, maxFrames: 600);

            AssertThat(host.Main.WorldBattle.Current.Players[0].Mp).IsEqual(35);
            AssertThat(host.Main.WorldBattle.Current.Enemies[0].Hp).IsLess(enemyHpBeforeMagic);

            // 2. Player Item command: I -> ItemMenu -> Enter (select herb 101) -> AllyTargetMenu -> Enter
            int hpBeforeItem = host.Main.WorldBattle.Current.Players[0].Hp;
            int itemCountBefore = host.Main.Dynamic!.Trigger!.InventoryLiveState!.GetAmount(101);
            AssertThat(itemCountBefore).IsEqual(2);

            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            AssertThat(host.Main.WorldBattleItemChoices.Contains(101)).IsTrue();

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle.Current.Round >= 2, maxFrames: 600);

            AssertThat(request.Session.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(1);
            AssertThat(request.Session.Result is null).IsTrue();
            AssertThat(trigger.InventoryLiveState!.GetAmount(101)).IsEqual(2);
            // Healing script (+30) kept HP healthy even after enemy's turn
            AssertThat(host.Main.WorldBattle.Current.Players[0].Hp).IsGreaterEqual(hpBeforeItem);

            // 3. Player Auto-Battle command: A -> auto-attacks until enemy is defeated -> Settlement -> Won!
            host.Tap(Key.A);
            await host.Wait(() => host.Main.WorldBattleAutoBattle || host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 600);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Settlement || !host.Main.WorldBattleActive, maxFrames: 1200);
            if (host.Main.WorldBattleMode == StoryBattlePresentation.Settlement)
            {
                host.Tap(Key.Enter);
                await host.Wait(() => !host.Main.WorldBattleActive, maxFrames: 600);
            }

            // Post-battle trigger script ran and set obj 2 state = 5
            await host.Wait(() => host.Main.Dynamic!.World.AllObjects.Single(o => o.Id == 2).State == 5);
            AssertThat(host.Main.WorldBattlesCompleted).IsEqual(1);
            AssertThat(host.Main.LastWorldBattleOutcome).IsEqual(ClassicBattlePhase.Won);
            AssertThat(request.Session.OwnsResult(request.Session.Result)).IsTrue();
            AssertThat(trigger.InventoryLiveState!.GetAmount(101)).IsEqual(1);
            AssertThat(trigger.AcknowledgeBattle(request.Id, request.Session.Result)).IsFalse();
            AssertThat(trigger.InventoryLiveState.GetAmount(101)).IsEqual(1);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    [TestCase(Timeout = 60000)]
    public async Task World_battle_hud_renders_independent_party_status_boxes_and_quadrant_menu_without_overlap_in_2v3_formation()
    {
        // Reproduces L4-F02 Team 19 (2 party members vs 3 enemies) through live WorldBattle wiring.
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"addItem","itemId":101,"count":2,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new SyntheticBattleCommandsFixture(
            obj1Trigger: 1,
            commandsJson: commandsJson,
            partyRoleIds: [0, 1],
            enemyTeamIds: [1, 1, 1], catalogRoutes: true);
        string saveRoot = "user://m12-8b-battle-hud-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 1);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });

            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleActive && host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);

            // AttackMenu: 4-quadrant menu (Attack highlighted) + 2 independent party status boxes, zero overlap
            var attackHud = host.Main.WorldBattleView!.HudLayout;
            AssertThat(attackHud is not null).IsTrue();
            AssertThat(attackHud!.CommandMenuVisible).IsTrue();
            AssertThat(attackHud.Quadrants.Count).IsEqual(4);
            AssertThat(attackHud.Quadrants.Single(q => q.Command == BattleHudCommand.Attack).IsHighlighted).IsTrue();
            AssertThat(attackHud.StatusBoxes.Count).IsEqual(2);
            AssertThat(attackHud.StatusBoxes[0].PortraitInitial).IsEqual("李");
            AssertThat(attackHud.StatusBoxes[1].PortraitInitial).IsEqual("赵");
            AssertThat(attackHud.StatusBoxes[0].HpText).IsEqual("100/150");
            AssertThat(attackHud.StatusBoxes[0].MpText).IsEqual("50/50");
            AssertThat(attackHud.StatusBoxes[0].IsSelecting).IsTrue();
            AssertThat(attackHud.StatusBoxes[1].IsSelecting).IsFalse();
            AssertThat(attackHud.CommandMenuBounds.Intersects(attackHud.StatusBoxes[0].BoxBounds)).IsFalse();
            AssertThat(attackHud.CommandMenuBounds.Intersects(attackHud.StatusBoxes[1].BoxBounds)).IsFalse();
            AssertThat(attackHud.StatusBoxes[0].BoxBounds.Intersects(attackHud.StatusBoxes[1].BoxBounds)).IsFalse();

            var hud = host.Main.WorldBattleView!.HudLayer!;
            AssertThat(hud.ActiveTargetArrows.Count).IsEqual(1);
            var initial = hud.ActiveTargetArrows.Single();
            AssertThat(initial.Position).IsEqual(new Vector2(192, 102));
            AssertThat(initial.FrameIndex is 68 or 69).IsTrue();
            await host.Wait(() => hud.ActiveTargetArrows.Single().FrameIndex != initial.FrameIndex);
            AssertThat(hud.ActiveTargetArrows.Single().FrameIndex).IsEqual(137 - initial.FrameIndex);

            async Task Direction(Key key, BattleHudCommand command)
            {
                host.Tap(key);
                await host.AwaitUpdates(1);
                AssertThat(host.Main.WorldBattleView!.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command).IsEqual(command);
            }
            await Direction(Key.Right, BattleHudCommand.CooperativeMagic);
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.TargetMenu);
            AssertThat(host.Main.WorldBattleView!.HudLayout!.Quadrants.Single(q => q.IsHighlighted).Command)
                .IsEqual(BattleHudCommand.CooperativeMagic);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            await Direction(Key.Down, BattleHudCommand.Misc);
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            AssertThat(host.Main.WorldBattleView!.CommandMenuLabel).IsEqual("Use");
            host.Tap(Key.Enter);
            await host.AwaitUpdates(1);
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            await Direction(Key.Up, BattleHudCommand.Attack);
            await Direction(Key.Left, BattleHudCommand.Magic);

            // MagicMenu: Magic quadrant highlighted + SubmenuBanner disjoint from command menu and status boxes
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            var magicHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(magicHud.Quadrants.Single(q => q.Command == BattleHudCommand.Magic).IsHighlighted).IsTrue();
            AssertThat(magicHud.SubmenuBanner is not null).IsTrue();
            AssertThat(magicHud.SubmenuBanner!.Bounds.Intersects(magicHud.CommandMenuBounds)).IsFalse();
            AssertThat(magicHud.SubmenuBanner.Bounds.Intersects(magicHud.StatusBoxes[0].BoxBounds)).IsFalse();
            AssertThat(magicHud.SubmenuBanner.Bounds.Intersects(magicHud.StatusBoxes[1].BoxBounds)).IsFalse();

            // TargetMenu from Magic: Magic quadrant stays highlighted + target banner disjoint
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            AssertThat(hud.ActiveTargetArrows.Count).IsEqual(2);
            AssertThat(hud.ActiveTargetArrows.Any(a => a.FrameIndex is 66 or 67)).IsTrue();
            var targetHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(targetHud.Quadrants.Single(q => q.Command == BattleHudCommand.Magic).IsHighlighted).IsTrue();
            AssertThat(targetHud.SubmenuBanner is not null).IsTrue();
            AssertThat(targetHud.SubmenuBanner!.Bounds.Intersects(targetHud.StatusBoxes[0].BoxBounds)).IsFalse();

            // The item shortcut belongs to the bottom Misc quadrant, not cooperative magic.
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            var itemHud = host.Main.WorldBattleView!.HudLayout!;
            AssertThat(itemHud.Quadrants.Single(q => q.Command == BattleHudCommand.Misc).IsHighlighted).IsTrue();
            AssertThat(itemHud.SubmenuBanner is not null).IsTrue();
            AssertThat(itemHud.SubmenuBanner!.Bounds.Intersects(itemHud.CommandMenuBounds)).IsFalse();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.D);
            await host.Wait(() => host.Main.WorldBattle!.Current.SelectingPlayerIndex == 1);
            AssertThat(hud.ActiveTargetArrows.Single().Position).IsEqual(new Vector2(248, 78));
            host.Tap(Key.D);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.Resolving);
            AssertThat(hud.ActiveTargetArrows.Count).IsEqual(0);
        }
        finally
        {
            CleanupNamespace(saveRoot);
        }
    }

    private const string CatalogRouteCommands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"addItem","itemId":101,"count":2,"next":"L0002","source":{"index":1,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":"L0004","source":{"index":3,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

    // New Game starts solo. Recruit the partner through the world script before battle capture.
    private const string TwoMemberCatalogRouteCommands = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"addItem","itemId":101,"count":2,"next":"L0003","source":{"index":2,"opcode":31,"operands":[101,2,0]}},
              {"label":"L0003","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0004","source":{"index":3,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0004","op":"end","mode":"keep","next":"L0005","source":{"index":4,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0005","op":"changeHp","scope":0,"amount":30,"next":"L0006","source":{"index":5,"opcode":27,"operands":[0,30,0]}},
              {"label":"L0006","op":"end","mode":"keep","next":null,"source":{"index":6,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

    [TestCase(Timeout = 60000)]
    public async Task Catalog_choices_drive_affordable_magic_dual_item_throw_and_cooperative_real_menu_routes()
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, TwoMemberCatalogRouteCommands, catalogRoutes: true);
        string saves = "user://catalog-routes-" + Guid.NewGuid().ToString("N");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, saveDirectory: saves, battleSeed: 1));
        int maxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var trigger = host.Main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            AssertThat(host.Main.Dynamic.World.RoleLiveState!.Roles[0].CooperativeMagic).OverrideFailureMessage(
                "World baseline cooperative metadata must reach the current owner before the original C route.").IsEqual(201);
            host.Tap(Key.M);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.MagicMenu);
            AssertThat(host.Main.WorldBattleMagicChoices.SequenceEqual(new[] { 201 })).OverrideFailureMessage(
                "Real magic menu must list only the affordable catalog spell, excluding learned spell202 with cost51 and MP50.").IsTrue();
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.I);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AllyTargetMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Escape);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            host.Tap(Key.T);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.ItemMenu);
            AssertThat(host.Main.WorldBattleItemChoices.SequenceEqual(new[] { 101 })).IsTrue();
            AssertThat(host.Main.WorldBattleView!.CommandMenuLabel!.StartsWith("THR:", StringComparison.Ordinal)).IsTrue();
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && request.Session.Current.SelectingPlayerIndex == 1);
            AssertThat(request.Session.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(2);
            host.Tap(Key.D);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round == 1, maxFrames: 600);
            AssertThat(request.Session.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(1);
            AssertThat(request.Session.Result is null).IsTrue();
            AssertThat(trigger.InventoryLiveState!.GetAmount(101)).IsEqual(2);
            AssertThat(host.Main.WorldBattle!.Current.Players[0].Mp).IsEqual(50);
            var beforeCoop = request.Session.Current.Players;
            AssertThat(beforeCoop[1].Counts.Defense).IsEqual(2);
            host.Tap(Key.C);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round == 2, maxFrames: 600);
            AssertThat(request.Session.Current.SelectingPlayerIndex == 0).IsTrue();
            AssertThat(host.Main.WorldBattle!.Current.LastCooperativeMagic!.MagicObjectId).IsEqual(201);
            var cast = request.Session.Events.First(e => e.Kind == "action" && e.Combat.LastCooperativeMagic is not null).Combat;
            AssertThat(cast.LastCooperativeMagic!.ContributorPartyIndices.SequenceEqual(new[] { 0, 1 })).IsTrue();
            for (int i = 0; i < 2; i++)
            {
                AssertThat(cast.Players[i].Hp).IsEqual(beforeCoop[i].Hp - 15);
                AssertThat(cast.Players[i].Mp).IsEqual(50);
            }
            // The cooperative cast ends selection without another defend this round.
            AssertThat(request.Session.Current.Players[1].Counts.Defense).IsEqual(2);
            AssertThat(host.Main.WorldBattle.Current.Players[0].Mp).IsEqual(50);
            AssertThat(host.Main.WorldBattle.Current.Players[0].Hp).IsLessEqual(85);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = maxFps; CleanupNamespace(saves); }
    }

    [TestCase(Timeout = 60000)]
    public async Task Existing_item_menu_keeps_throw_only_items_and_submits_their_catalog_enemy_target()
    {
        using var fixture = new SyntheticBattleCommandsFixture(1, CatalogRouteCommands, catalogRoutes: true, throwOnly: true);
        string saves = "user://catalog-throw-only-" + Guid.NewGuid().ToString("N");
        using var host = new MultiSceneWorldHostTests.WorldHost(GameSceneConfiguration.Create(
            assetRootUri: fixture.RootUri, titleMenu: false, saveDirectory: saves, battleSeed: 1));
        int maxFps = Engine.MaxFps;
        try
        {
            Engine.MaxFps = 60;
            await host.Wait(() => host.Main.Dynamic is { Phase: DynamicEventPhase.Exploring });
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu);
            var trigger = host.Main.Dynamic!.Trigger!;
            var request = trigger.PendingBattle!;
            int before = host.Updates;
            host.Tap(Key.I);
            await host.Wait(() => host.Updates > before);
            AssertThat(host.Main.WorldBattleItemChoices.SequenceEqual(new[] { 101 })).OverrideFailureMessage(
                "Existing I menu must retain the throw-only catalog item without requiring the new T shortcut.").IsTrue();
            AssertThat(host.Main.WorldBattleMode).IsEqual(StoryBattlePresentation.ItemMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.TargetMenu);
            host.Tap(Key.Enter);
            await host.Wait(() => host.Main.WorldBattleMode == StoryBattlePresentation.AttackMenu && host.Main.WorldBattle!.Current.Round == 1, maxFrames: 600);
            AssertThat(request.Session.State.Inventory!.Single(s => s.ItemId == 101).Amount).IsEqual(1);
            AssertThat(request.Session.Result is null).IsTrue();
            AssertThat(trigger.InventoryLiveState!.GetAmount(101)).IsEqual(2);
            AssertThat(host.Main.WorldBattle!.Current.Players[0].Mp).IsEqual(50);
            host.AssertHealthy();
        }
        finally { Engine.MaxFps = maxFps; CleanupNamespace(saves); }
    }

    private static void CleanupNamespace(string saveRoot)
    {
        string path = ProjectSettings.GlobalizePath(saveRoot);
        if (Directory.Exists(path)) Directory.Delete(path, true);
    }

    internal sealed class SyntheticBattleCommandsFixture : IDisposable
    {
        private const string FakeSha = "3333333333333333333333333333333333333333333333333333333333333333";
        public string RootUri { get; } = "res://Assets/RuntimeTests/WorldBattleCmds-" + Guid.NewGuid().ToString("N");
        public string ManifestUri => RootUri + "/World/WorldManifest.tres";
        public string CampaignDataUri => RootUri + "/CampaignData/PalCampaignData.tres";
        private readonly Action<Resource, string>? onSaved;

        public SyntheticBattleCommandsFixture(
            int obj1Trigger,
            string commandsJson,
            int[]? partyRoleIds = null,
            int[]? enemyTeamIds = null,
            bool catalogRoutes = false,
            bool throwOnly = false,
            int battleEndScript = 0,
            bool rngDialogue = false,
            bool distinctNightPalette = false,
            Action<PalWorldRoleBaseline>? authorRole = null,
            Action<Resource, string>? onSaved = null, bool startOnEnter = false, int turnStartScript = 0)
        {
            this.onSaved = onSaved;
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(RootUri));
            if (rngDialogue)
            {
                var language = new PalDialogueLanguage { Language = "zh-Hans", SourceIdentity = FakeSha };
                language.Messages.Add(new PalDialogueMessageRange { StartMessageId = 1, EndMessageId = 1,
                    Entries = [new() { Text = "A" }, new() { Kind = PalDialogueMessageEntry.EntryKind.Clear }, new() { Text = "A" }] });
                Save(language, "Dialogue/Dialogue/Language.zh-Hans.tres");
                Save(Synthetic.SyntheticIndexedFrame.CreateDialogueImage(48, 48, 21, FakeSha),
                    "Dialogue/Dialogue/Portrait-001.tres");
                for (int i = 0; i < 3; i++)
                    Save(new PalDialogueIndexedImage { Width = 8, Height = 8, PaletteIndices = new byte[64],
                        Alpha = Enumerable.Repeat((byte)255, 64).ToArray() }, $"Dialogue/Dialogue/Prompt-{i:00}.tres");
            }

            byte[] dayRgb = Enumerable.Range(0, 256).SelectMany(i => new[] { (byte)((i * 3) & 255), (byte)40, (byte)80 }).ToArray();
            var palDay = Save(new PalPalette { PaletteId = 0, Lighting = "day", SelectedLighting = "day", Rgb = dayRgb }, "Palettes/Palette-0.tres");
            byte[] nightRgb = distinctNightPalette
                ? Enumerable.Range(0, 256).SelectMany(_ => new byte[] { 7, 8, 9 }).ToArray() : dayRgb;
            Save(new PalPalette { PaletteId = 0, Lighting = "night", SelectedLighting = "night", Rgb = nightRgb }, "Palettes/Palette-0-night.tres");

            var map1 = SaveMap(1);
            int[] allSpriteIds = [1, 2, 3, 4, 5, 6, 10, 11];
            var sprites = new Dictionary<int, PalSprite>();
            var spriteUris = new Godot.Collections.Dictionary<int, string>();
            foreach (int sid in allSpriteIds)
            {
                string rel = $"Sprites/Sprite-{sid}.tres";
                sprites[sid] = SaveSprite(sid, rel);
                spriteUris[sid] = RootUri + "/" + rel;
            }

            var globalObjs = new[]
            {
                new PalGlobalEventObject { OwnerId = 1, X = 144, Y = 120, State = 1, TriggerMode = 1, TriggerEntry = obj1Trigger, SpriteId = 10, SpriteFrames = 1 },
                new PalGlobalEventObject { OwnerId = 2, X = 224, Y = 160, State = 2, TriggerMode = 1, TriggerEntry = 0, SpriteId = 11, SpriteFrames = 1 },
            };
            Save(new PalGlobalEventObjects { FormatVersion = 1, SourceIdentity = FakeSha, Objects = globalObjs }, "GlobalEventObjects.tres");

            var parsedCmds = JsonNode.Parse(commandsJson)!.AsArray();
            int instructionCount = parsedCmds.Count;
            string indexText = $$"""
                {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":{{instructionCount}},"byteLength":{{instructionCount * 8}},"sha256":"dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd"},"files":["world"]}
                """;
            string fileText = $$"""
                {"formatVersion":1,"profile":"faithful","fileId":"world","entries":[],"commands":{{commandsJson}}}
                """;
            var archive = new PalEventArchive { FormatVersion = 1, SourceIdentity = FakeSha, InstructionCount = instructionCount, IndexText = indexText };
            archive.EventFiles["world"] = fileText;
            Save(archive, "EventArchive.tres");

            var scene1Data = new PalSceneData
            {
                SceneId = 1, MapId = 1, WScriptOnEnter = 0, WScriptOnTeleport = 0,
                WEventObjectIndex = 0, NextEventObjectIndex = 2, BundleSha256 = FakeSha,
                SpriteIds = [10, 11], Map = map1, Palette = palDay,
            };
            scene1Data.Sprites.Add(sprites[10]);
            scene1Data.Sprites.Add(sprites[11]);
            Save(scene1Data, "Scenes/Scene-1.tres");

            var baseline = new PalWorldNewGameBaseline
            {
                FormatVersion = 1, SceneId = 1, EnteringScene = true,
                PartyOffsetX = 160, PartyOffsetY = 112, PartyRoleIds = partyRoleIds ?? [0],
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201; // Offensive fire spell
                if (catalogRoutes) learned[1] = 202;
                baseline.Roles.Add(new PalWorldRoleBaseline
                {
                    RoleId = r, SpriteNum = r + 1, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6],
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3, Magic = learned,
                    CooperativeMagic = catalogRoutes ? 201 : 0,
                });
            }

            authorRole?.Invoke(baseline.Roles[0]);

            var manifest = new PalWorldManifest
            {
                FormatVersion = 1, BundleSha256 = FakeSha, ScenesSelection = "1",
                TotalSceneCount = 1, SelectedSceneIds = [1], DefaultPaletteId = 0, DefaultLighting = "day",
                SpriteUris = spriteUris, PartyRoleSpriteIds = [1, 2, 3, 4, 5, 6],
                PartyRoleWalkFrames = [3, 3, 3, 3, 3, 3], PartyRoleNameWords = [0, 0, 0, 0, 0, 0],
                FollowerSpriteIds = [],
                GlobalEventObjectsUri = RootUri + "/GlobalEventObjects.tres",
                EventArchiveUri = RootUri + "/EventArchive.tres",
                NewGameBaseline = baseline,
            };
            manifest.PaletteUris[0] = RootUri + "/Palettes/Palette-0.tres";
            manifest.NightPaletteUris[0] = RootUri + "/Palettes/Palette-0-night.tres";
            manifest.Maps.Add(new PalWorldMapRecord { MapId = 1, MapResourceUri = RootUri + "/Maps/Map-1.tres", TilesResourceUri = RootUri + "/Tiles/Tiles-1.tres" });
            manifest.Scenes.Add(new PalWorldSceneRecord { SceneId = 1, MapId = 1, WScriptOnEnter = startOnEnter ? obj1Trigger : 0, WScriptOnTeleport = 0, WEventObjectIndex = 0, NextEventObjectIndex = 2, Selected = true, SpriteIds = [10, 11], SceneResourceUri = RootUri + "/Scenes/Scene-1.tres" });
            Save(manifest, "World/WorldManifest.tres");

            var campaign = new PalCampaignData
            {
                FormatVersion = 1, Profile = "faithful", ObjectVariant = "win95", SourceSha256 = FakeSha,
                LevelUpExp = Enumerable.Range(0, 100).Select(i => i * 100).ToArray(),
                EnemyPosX = Enumerable.Repeat(100, 25).ToArray(),
                EnemyPosY = Enumerable.Repeat(120, 25).ToArray(),
            };
            for (int r = 0; r < 6; r++)
            {
                int[] learned = new int[32];
                learned[0] = 201;
                if (catalogRoutes) learned[1] = 202;
                campaign.Roles.Add(new PalCampaignRole
                {
                    RoleId = r, BattleSprite = r, SpriteNum = r + 1, NameWord = 36 + r, Level = 1,
                    MaxHp = 150, Hp = 100, MaxMp = 50, Mp = 50,
                    Equipment = new int[6], Magics = learned, ElementalResistance = [20, 0, 0, 0, 0],
                    PoisonResistance = 10,
                    AttackStrength = 100, MagicStrength = 60, Defense = 50, Dexterity = 80, FleeRate = 99,
                    WalkFrames = 3,
                    CooperativeMagic = catalogRoutes ? 201 : 0,
                });
            }
            campaign.Enemies.Add(new PalCampaignEnemy
            {
                EnemyId = 1, IdleFrames = 1, IdleAnimSpeed = 1, AttackFrames = 1,
                Health = 250, Exp = 80, Cash = 150, Level = 1,
                AttackStrength = 5, Defense = 5, Dexterity = 5, FleeRate = 1,
                ElementalResistance = new int[5],
            });
            campaign.EnemyTeams.Add(new PalCampaignEnemyTeam { TeamId = 1, Enemies = enemyTeamIds ?? [1] });
            if (battleEndScript != 0 || turnStartScript != 0)
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 1, View = "enemy", RawWords = [1, 0, turnStartScript, battleEndScript, 0, 0, 0] });
            campaign.Magics.Add(new PalCampaignMagic
            {
                MagicId = 10, BaseDamage = 60, Elemental = 0, CostMp = 15,
                Type = (int)BattleMagicType.Normal, Sound = 0, Effect = 0
            });
            // Item 101: usable + consuming (flags = (1<<0)|(1<<3) = 9), scriptOnUse = 5 (L0005: +30 HP)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 101, View = "item", RawWords = [0, 50, 5, 0, 0, 0, 9] });
            // Magic 201: magicNumber = 10, usableInBattle | usableToEnemy (flags = (1<<1)|(1<<3) = 10)
            campaign.Objects.Add(new PalCampaignObject { ObjectId = 201, View = "magic", RawWords = [10, 0, 0, 0, 0, 0, 10] });
            if (catalogRoutes)
            {
                campaign.Objects.Single(o => o.ObjectId == 101).RawWords = [0, 50, 5, 0, 0, 0, throwOnly ? 12 : 13];
                campaign.Magics.Add(new PalCampaignMagic { MagicId = 11, BaseDamage = 60, CostMp = 51, Type = 0 });
                campaign.Objects.Add(new PalCampaignObject { ObjectId = 202, View = "magic", RawWords = [11, 0, 0, 0, 0, 0, 10] });
            }
            campaign.WordsZhHans[23] = "Use";
            campaign.WordsZhHans[36] = "李逍遥";
            campaign.WordsZhHans[37] = "赵灵儿";
            campaign.WordsZhHans[38] = "林月如";
            campaign.WordsZhHans[101] = "止血草";
            campaign.WordsZhHans[201] = "御剑术";
            Save(Synthetic.SyntheticFont.Create(campaign.WordsZhHans.Values, FakeSha), "Dialogue/Dialogue/Font.tres");
            Save(campaign, "CampaignData/PalCampaignData.tres");
            Pal.Game.Tests.Synthetic.SyntheticCampaignFixture.EnsureMissingDomains(RootUri);
        }

        private PalMap SaveMap(int mapId)
        {
            var tiles = new PalTiles { MapId = mapId };
            for (int f = 0; f < 2; f++)
            {
                var img = Image.CreateEmpty(32, 15, false, Image.Format.Rgba8);
                img.Fill(new Color(0.2f, 0.3f, 0.4f, 1f));
                tiles.Frames.Add(new PalFrame { Index = f, Width = 32, Height = 15, Indices = new byte[32 * 15], Alpha = Enumerable.Repeat((byte)255, 32 * 15).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            Save(tiles, $"Tiles/Tiles-{mapId}.tres");
            const int cells = 16384;
            var topFrames = new int[cells];
            Array.Fill(topFrames, -1);
            var map = new PalMap
            {
                MapId = mapId, Width = 64, Height = 128, HalfRows = 2, DecodedByteLength = 65536, CellOrder = "[y,x,h]",
                Tiles = tiles, RawCells = new long[cells], BottomFrames = new int[cells], TopFrames = topFrames,
                BottomHeights = new int[cells], TopHeights = new int[cells], Blocked = new byte[cells],
            };
            return Save(map, $"Maps/Map-{mapId}.tres");
        }

        private PalSprite SaveSprite(int spriteId, string rel)
        {
            var sprite = new PalSprite { SpriteId = spriteId, DecodedByteLength = 256, FrameCount = 12 };
            for (int f = 0; f < 12; f++)
            {
                var img = Image.CreateEmpty(16, 24, false, Image.Format.Rgba8);
                img.Fill(new Color((spriteId * 17 % 255) / 255f, 0.5f, 0.5f, 1f));
                sprite.Frames.Add(new PalFrame { Index = f, SourceOffset = f * 16, Width = 16, Height = 24, Indices = new byte[16 * 24], Alpha = Enumerable.Repeat((byte)255, 16 * 24).ToArray(), Texture = ImageTexture.CreateFromImage(img) });
            }
            return Save(sprite, rel);
        }

        private T Save<T>(T resource, string rel) where T : Resource
        {
            string uri = RootUri + "/" + rel;
            string full = ProjectSettings.GlobalizePath(uri);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var err = ResourceSaver.Save(resource, uri);
            if (err != Error.Ok) throw new InvalidOperationException($"Failed to save {uri}: {err}");
            resource.SetPathCache(uri);
            onSaved?.Invoke(resource, uri);
            return resource;
        }

        public void Dispose()
        {
            string full = ProjectSettings.GlobalizePath(RootUri);
            if (Directory.Exists(full)) Directory.Delete(full, true);
        }
    }
}
