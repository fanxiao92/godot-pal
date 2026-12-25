using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Exploration;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M10-A6 (#334) Game integration tests on formal world mode verifying:
/// - 0x0075 setParty alone (without 0x0098) triggers resident sprite loading and refreshes exploration menu members.
/// - Manual multi-member walking updates PartyTrail and renders the trailing party member following around turns.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("MultiScene")]
public class WorldPartyFidelityTests
{
    [TestCase(Timeout = 60000)]
    public async Task SetParty_0x0075_refreshes_sprites_and_menu_and_manual_walking_updates_party_trail()
    {
        // Scene 1 onEnter (L0001):
        //   L0001: setParty [1, 2, 0] -> roles [0, 1] (NO 0x0098 follower call!)
        //   L0002: setPartyPos (12, 16, 0) -> (384, 256) in open center of map
        //   L0003: end keep
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"setPartyPos","x":12,"y":16,"h":0,"next":"L0003","source":{"index":2,"opcode":70,"operands":[12,16,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = new MultiSceneWorldHostTests.SyntheticNativeWorldFixture(
            scene1OnEnter: 1, scene1OnTeleport: 0,
            scene2OnEnter: 0, scene2OnTeleport: 0,
            scene3OnEnter: 0, scene3OnTeleport: 0,
            obj1Trigger: 0, obj4Trigger: 0,
            commandsJson: commandsJson);

        string saveRoot = "user://m10-a6-party-" + Guid.NewGuid().ToString("N");
        var selection = GameSceneConfiguration.Create(
            assetRootUri: fixture.AssetRootUri,
            titleMenu: false,
            language: "zh-Hans",
            saveDirectory: saveRoot,
            battleSeed: 11);

        using var host = new MultiSceneWorldHostTests.WorldHost(selection);
        try
        {
            host.AssertHealthy();

            // Wait for 0x0075 onEnter to complete, reload sprites, and refresh the exploration menu.
            await host.Wait(() =>
                host.Main.Dynamic is { World: { PartyRoles.Count: 2, PendingPlayerSpriteReload: false } }
                && host.Main.Menu is { Party.Count: 2 });

            var world = host.Main.Dynamic!.World;
            AssertThat(world.PartyRoles.ToArray()).ContainsExactly(0, 1);
            AssertThat(world.PartyCompositionVersion).IsEqual(1);
            AssertThat(host.Main.Menu!.Party.Select(m => m.RoleId).ToArray()).ContainsExactly(0, 1);

            // Both leader (sprite 1) and newly joined role 1 (sprite 2) must be rendered.
            var initialActorIds = host.Main.WorldRenderPlan!.Commands
                .Where(c => c.Source == SceneDrawSource.Leader)
                .Select(c => c.ResourceId)
                .ToArray();
            AssertThat(initialActorIds).Contains(1, 2);

            // Walk South (Down) for at least 2 steps, then turn East (Right) for at least 2 steps.
            var startPos = (world.Leader.X, world.Leader.Y);
            host.Hold(Key.Down);
            try { await host.Wait(() => world.Leader.Y >= startPos.Y + 16); }
            finally { host.Release(Key.Down); }
            AssertThat((int)world.Leader.Y).IsEqual(startPos.Y + 16);

            var turnPos = (world.Leader.X, world.Leader.Y);
            host.Hold(Key.Right);
            try { await host.Wait(() => world.Leader.X >= turnPos.X + 32); }
            finally { host.Release(Key.Right); }
            AssertThat((int)world.Leader.X).IsEqual(turnPos.X + 32);

            // Wait one update boundary after release so standing pose settles.
            await host.Wait(() => !world.IsPartyWalking);

            // PartyTrail and trailing member pose must have moved off the start position and turned East (dir=3).
            AssertThat(world.PartyTrail[0].Direction).IsEqual(3);
            AssertThat(world.PartyMemberPoses.Count).IsEqual(1);
            var partnerPose = world.PartyMemberPoses[0];
            AssertThat(partnerPose.RoleOrSpriteId).IsEqual(1);
            AssertThat(partnerPose.X).IsNotEqual(startPos.X);
            AssertThat(partnerPose.Y).IsNotEqual(startPos.Y);

            var finalActors = host.Main.WorldRenderPlan!.Commands
                .Where(c => c.Source == SceneDrawSource.Leader)
                .ToArray();
            AssertThat(finalActors.Select(c => c.ResourceId).ToArray()).Contains(1, 2);
        }
        finally
        {
            string absSave = ProjectSettings.GlobalizePath(saveRoot);
            if (Directory.Exists(absSave)) Directory.Delete(absSave, recursive: true);
        }
    }
}
