using Pal.Core;
using Xunit;
using Pal.Core.Exploration;
using Pal.Core.Dialogue;
using Pal.Core.Battle;
using Pal.Core.Events;
using Pal.Core.Save;
using Pal.Core.State;

namespace Pal.Core.Tests;

/// <summary>M8-5 (#289; upgraded from M6-C #226): world-domain restore plan tests covering
/// single-scene sparse-delta merge, all V2 control/follower/trail fields, ScreenWaveProgression
/// zeroing, and full cross-scene campaign restore with strict closure validation.</summary>
public sealed class PlayerSaveWorldRestorePlanTests
{
    [Fact]
    public void Restore_rebuilds_the_world_domain_from_the_literal_v2_snapshot_and_sparse_delta()
    {
        var fixture = new WorldFixture();
        var roles = PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent);
        var candidate = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent, roles);
        Assert.NotNull(candidate);

        Assert.Equal(77, candidate.World.SceneId);
        Assert.Equal(WorldFixture.LeaderIdentity() with { X = 1200, Y = 800, Direction = 3, Layer = 1, StepPhase = 2 },
            candidate.World.Leader);
        Assert.Equal(new[] { 2, 4, 0 }, candidate.World.PartyRoles);

        // Sparse delta: objects 5 and 6 were overlaid from the save; object 7 was omitted from
        // $.world.objects and therefore stays at its static baseline!
        Assert.Equal((1250, 850, 2, 1, 2, 0, 1, 392, 0, 0, 65535), Words(candidate.World, 5));
        Assert.Equal((1210, 830, 1, 2, -2, 800, 0, 0, 16, 3, 17), Words(candidate.World, 6));
        Assert.Equal((400, 340, 3, 2, 1, 0, 2, 200, 0, 0, 0), Words(candidate.World, 7));

        Assert.Equal(2, candidate.World.SceneScripts.Count);
        Assert.Equal((40, 0), (candidate.World.SceneScripts[77].Item1, candidate.World.SceneScripts[77].Item2));
        Assert.Equal((0, 3), (candidate.World.SceneScripts[13].Item1, candidate.World.SceneScripts[13].Item2));
        Assert.Equal(1, candidate.World.Scenes[77].MapId);
        Assert.Equal(2, candidate.World.ObjectScripts.Count);
        Assert.Equal(328, candidate.World.ObjectScripts[(5, 2)]);
        Assert.Equal(77, candidate.World.ObjectScripts[(7, 0)]);

        // V2 control, follower, and trail domains + transient ScreenWaveProgression == 0.
        Assert.Equal(3, candidate.World.Battlefield);
        Assert.Equal(19, candidate.World.BattleMusic);
        Assert.Equal(45, candidate.World.CollectValue);
        Assert.Equal(4, candidate.World.ScreenWave);
        Assert.Equal(0, candidate.World.ScreenWaveProgression);
        Assert.Equal(3, candidate.World.ChaseRange);
        Assert.Equal(25, candidate.World.ChaseSpeedChangeCycles);
        Assert.True(candidate.World.NightPalette);
        Assert.Equal(new[] { 12, 34 }, candidate.World.Followers);
        Assert.Equal(new[]
        {
            new PartyTrailSlot(1200, 800, 3),
            new PartyTrailSlot(1184, 792, 3),
            new PartyTrailSlot(1168, 784, 2),
            new PartyTrailSlot(1152, 776, 1),
            new PartyTrailSlot(1136, 768, 0),
        }, candidate.World.PartyTrail);
        Assert.Equal(new TriggerMusicState(3, 1), candidate.Music);
        Assert.Equal(3, candidate.World.Audio.MusicId);
        // res.c restores scene music looping even when the saved script requested a one-shot.
        Assert.Equal(candidate.Music, candidate.World.Audio.PersistedMusic);
        Assert.True(candidate.World.Audio.Loop);
        Assert.Equal(19, candidate.World.Audio.BattleMusicId);
        Assert.Equal(Pal.Core.Audio.AudioFadePhase.FadingIn, candidate.World.Audio.FadePhase);
        candidate.World.Audio.Advance(0.5);
        Assert.Equal(Pal.Core.Audio.AudioFadePhase.Idle, candidate.World.Audio.FadePhase);
        Assert.Equal(1.0, candidate.World.Audio.CurrentGain, precision: 6);

        Assert.False(candidate.Exploration.Current.IsWalking);
        Assert.Equal(candidate.World.Leader, candidate.Exploration.Current.Leader);
        Assert.Equal((1040, 688), (candidate.Exploration.Current.Plan.CameraX, candidate.Exploration.Current.Plan.CameraY));
        var view5 = candidate.Exploration.Objects.Single(o => o.Id == 5);
        Assert.Equal(((ushort)1250, (ushort)850, (ushort)392), (view5.X, view5.Y, view5.TriggerEntry));
        Assert.Equal((42, 3), (view5.SpriteNumber, view5.SpriteFrames));
        Assert.Same(WorldFixture.ObjectSprite, view5.Sprite);
        var view7 = candidate.Exploration.Objects.Single(o => o.Id == 7);
        Assert.Equal(((ushort)400, (ushort)340, (ushort)200), (view7.X, view7.Y, view7.TriggerEntry));
        var plan = candidate.Exploration.Current.Plan;
        Assert.DoesNotContain(plan.Commands, command => command.Source == SceneDrawSource.Object && command.ObjectId == 6);
        Assert.Contains(plan.Commands, command => command.Source == SceneDrawSource.Object && command.ObjectId == 5);
        // Object 7 remained at its off-screen static baseline (400, 340) vs camera (1040, 688).
        Assert.DoesNotContain(plan.Commands, command => command.Source == SceneDrawSource.Object && command.ObjectId == 7);
    }

    [Fact]
    public void Campaign_restore_seeds_static_baseline_then_overlays_cross_scene_sparse_delta_and_mapIds()
    {
        var campaign = CampaignFixture.Definition();
        var save = CampaignFixture.Save();
        var roles = PlayerSaveRestorePlan.Build(save, CampaignFixture.RoleContent());
        var content = new PlayerSaveCampaignRestoreContent(
            campaign,
            ActiveSceneRules: new StaticSceneRules(CampaignFixture.Map(202), campaign.AllObjects.Skip(2).ToArray()),
            LeaderIdentity: WorldFixture.LeaderIdentity(),
            ValidMapIds: new HashSet<int> { 101, 102, 202 },
            ValidFollowerSprites: new HashSet<int> { 12, 34 });

        var candidate = PlayerSaveWorldRestorePlan.BuildCampaignWorld(save, content, roles);

        // Active scene is scene 2 (with 0x0099 mutated mapId 202); enteringScene is cleared on load.
        Assert.Equal(2, candidate.World.SceneId);
        Assert.False(candidate.World.EnteringScene);
        Assert.Equal(202, candidate.World.Scenes[2].MapId);
        Assert.Equal(101, candidate.World.Scenes[1].MapId);
        Assert.Equal((50, 60), (candidate.World.Scenes[1].OnEnter, candidate.World.Scenes[1].OnTeleport));
        Assert.Equal((70, 80), (candidate.World.Scenes[2].OnEnter, candidate.World.Scenes[2].OnTeleport));

        // Cross-scene sparse delta:
        // - Object 1 (unloaded scene 1): modified in save -> overlaid!
        // - Object 2 (unloaded scene 1): omitted from sparse delta -> retains static baseline!
        // - Object 3 (active scene 2): omitted from sparse delta -> retains static baseline!
        // - Object 4 (active scene 2): modified in save -> overlaid!
        Assert.Equal(4, candidate.World.AllObjects.Count);
        Assert.Equal(2, candidate.World.Objects.Count); // only active scene 2 objects (3, 4)
        var obj1 = candidate.World.AllObjects.Single(o => o.Id == 1);
        Assert.Equal((555, 666, -1, 120), (obj1.X, obj1.Y, obj1.State, obj1.VanishTime));
        var obj2 = candidate.World.AllObjects.Single(o => o.Id == 2);
        Assert.Equal((200, 120, 2, 0), (obj2.X, obj2.Y, obj2.State, obj2.VanishTime));
        var obj3 = candidate.World.Objects.Single(o => o.Id == 3);
        Assert.Equal((150, 150, 1, 0), (obj3.X, obj3.Y, obj3.State, obj3.VanishTime));
        var obj4 = candidate.World.Objects.Single(o => o.Id == 4);
        Assert.Equal((777, 888, 3, 9), (obj4.X, obj4.Y, obj4.State, obj4.TriggerIdleCount));

        // V2 control/follower/trail domains + zeroed sWaveProgression.
        Assert.Equal(19, candidate.World.BattleMusic);
        Assert.Equal(45, candidate.World.CollectValue);
        Assert.Equal(4, candidate.World.ScreenWave);
        Assert.Equal(0, candidate.World.ScreenWaveProgression);
        Assert.Equal(3, candidate.World.ChaseRange);
        Assert.Equal(25, candidate.World.ChaseSpeedChangeCycles);
        Assert.True(candidate.World.NightPalette);
        Assert.Equal(new[] { 12, 34 }, candidate.World.Followers);
        Assert.Equal(new PartyTrailSlot(320, 240, 2), candidate.World.PartyTrail[0]);
    }

    [Fact]
    public void Campaign_restore_rejects_out_of_closure_scene_followers_objects_and_maps_fail_closed()
    {
        var campaign = CampaignFixture.Definition();
        var validRoles = PlayerSaveRestorePlan.Build(CampaignFixture.Save(), CampaignFixture.RoleContent());
        var activeRules = new StaticSceneRules(CampaignFixture.Map(202), campaign.AllObjects.Skip(2).ToArray());
        var validMaps = new HashSet<int> { 101, 102, 202 };
        var validFollowers = new HashSet<int> { 12, 34 };

        // Out-of-bounds sceneId.
        var badScene = CampaignFixture.Save(sceneId: 99);
        Assert.StartsWith("$.world.sceneId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(badScene,
                new PlayerSaveCampaignRestoreContent(campaign, activeRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);

        // Follower sprite outside closure.
        var badFollowers = CampaignFixture.Save(followers: [12, 999]);
        Assert.StartsWith("$.world.followers", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(badFollowers,
                new PlayerSaveCampaignRestoreContent(campaign, activeRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);

        // Cross-scene objectId outside campaign object pool.
        var badObject = CampaignFixture.Save(objects: [new PlayerSaveObject(999, 10, 10, 0, 0, 1, 0, 0, 0, 0, 0, 0)]);
        Assert.StartsWith("$.world.objects.objectId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(badObject,
                new PlayerSaveCampaignRestoreContent(campaign, activeRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);

        // SceneScript referencing unknown sceneId.
        var badSceneScript = CampaignFixture.Save(sceneScripts: [new PlayerSaveSceneScript(99, 101, 0, 0)]);
        Assert.StartsWith("$.world.sceneScripts.sceneId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(badSceneScript,
                new PlayerSaveCampaignRestoreContent(campaign, activeRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);

        // SceneScript referencing unknown mapId.
        var badMapId = CampaignFixture.Save(sceneScripts: [new PlayerSaveSceneScript(2, 999, 70, 80)]);
        Assert.StartsWith("$.world.sceneScripts.mapId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(badMapId,
                new PlayerSaveCampaignRestoreContent(campaign, activeRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);

        // ActiveSceneRules.MapId mismatching effective restored mapId for active scene.
        var mismatchedRules = new StaticSceneRules(CampaignFixture.Map(102), campaign.AllObjects.Skip(2).ToArray());
        Assert.StartsWith("$.world.sceneScripts.mapId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildCampaignWorld(CampaignFixture.Save(),
                new PlayerSaveCampaignRestoreContent(campaign, mismatchedRules, WorldFixture.LeaderIdentity(), validMaps, validFollowers),
                validRoles)).Message);
    }

    [Fact]
    public void Second_only_follower_round_trips_without_requiring_a_sprite_for_the_empty_first_slot()
    {
        var campaign = CampaignFixture.Definition();
        var bundle = DynamicEventWorld.CreateNewGame(campaign);
        var script = new TriggerScriptSession(CampaignFixture.MutationEvents(), Language(), bundle.World);
        script.StartAtAddress(3, 1);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.True(bundle.World.AcknowledgePlayerSpriteReload());
        var gate = new ExplorationSaveGate(bundle.RoleLiveState, bundle.InventoryLiveState, bundle.CashLiveState, bundle.World);
        gate.NotifyProductionUpdateCommitted();
        var menu = CampaignFixture.SystemSaveMenu(bundle.RoleLiveState);
        var outcome = gate.TryCapture(gate.CreateRequest(), new ExplorationSaveActivity(null, null, null, menu),
            1, 1, "campaign/m8@sha256:abcd");
        Assert.True(outcome.Captured);
        var decoded = PlayerSaveJson.Decode(PlayerSaveJson.EncodeToUtf8(outcome.Save!), "campaign/m8@sha256:abcd");
        var restored = PlayerSaveWorldRestorePlan.BuildCampaignWorld(decoded,
            new PlayerSaveCampaignRestoreContent(campaign,
                new StaticSceneRules(CampaignFixture.Map(101), campaign.AllObjects.Take(2).ToArray()),
                WorldFixture.LeaderIdentity(), new HashSet<int> { 101, 102 }, new HashSet<int> { 34 }),
            PlayerSaveRestorePlan.Build(decoded, CampaignFixture.RoleContent()));
        Assert.Equal([0, 34], restored.World.Followers);
        Assert.Throws<InvalidDataException>(() => CampaignFixture.Save(followers: [34, 0]));
        Assert.Throws<InvalidDataException>(() => CampaignFixture.Save(followers: [0, 0]));
    }

    [Fact]
    public void CreateNewGame_captures_and_round_trips_through_v2_json_and_campaign_restore()
    {
        var campaign = CampaignFixture.Definition();
        var bundle = DynamicEventWorld.CreateNewGame(campaign);

        // Mutate object 1 (leave objects 2, 3, 4 untouched) and V2 control words through a real TriggerScriptSession.
        var mutationScript = new TriggerScriptSession(CampaignFixture.MutationEvents(), Language(), bundle.World);
        mutationScript.Start("campaign", "mutate", 1);
        Assert.Equal(TriggerScriptPhase.Completed, mutationScript.Phase);
        bundle.World.CollectValue = 123;
        bundle.World.ChangeSceneMap(2, 202);

        var gate = new ExplorationSaveGate(bundle.RoleLiveState, bundle.InventoryLiveState, bundle.CashLiveState, bundle.World);
        gate.NotifyProductionUpdateCommitted();
        var menu = CampaignFixture.SystemSaveMenu(bundle.RoleLiveState);
        var outcome = gate.TryCapture(gate.CreateRequest(),
            new ExplorationSaveActivity(null, null, null, menu), 1, 1, "campaign/m8@sha256:abcd");
        Assert.True(outcome.Captured);
        var save = outcome.Save!;

        // Sparse delta: ONLY object 1 was modified; objects 2, 3, 4 are omitted!
        Assert.Single(save.World.Objects);
        Assert.Equal(1, save.World.Objects[0].ObjectId);
        Assert.Equal(9, save.World.Objects[0].State);
        Assert.Equal(202, save.World.SceneScripts.Single(s => s.SceneId == 2).MapId);
        Assert.Equal(123, save.World.CollectValue);

        // Round-trip through JSON and restore into a brand new campaign world.
        byte[] bytes = PlayerSaveJson.EncodeToUtf8(save);
        PlayerSaveV2 decoded = PlayerSaveJson.Decode(bytes, "campaign/m8@sha256:abcd");
        var roles = PlayerSaveRestorePlan.Build(decoded, CampaignFixture.RoleContent());
        var restored = PlayerSaveWorldRestorePlan.BuildCampaignWorld(decoded,
            new PlayerSaveCampaignRestoreContent(
                campaign,
                new StaticSceneRules(CampaignFixture.Map(101), campaign.AllObjects.Take(2).ToArray()),
                WorldFixture.LeaderIdentity(),
                new HashSet<int> { 101, 102, 202 },
                new HashSet<int>()),
            roles);

        Assert.Equal(1, restored.World.SceneId);
        Assert.Equal(9, restored.World.AllObjects.Single(o => o.Id == 1).State);
        Assert.Equal(2, restored.World.AllObjects.Single(o => o.Id == 2).State); // baseline preserved
        Assert.Equal(202, restored.World.Scenes[2].MapId);
        Assert.Equal(123, restored.World.CollectValue);
        Assert.Equal(0, restored.World.ScreenWaveProgression);
    }

    [Fact]
    public void Campaign_round_trip_restores_persisted_music_role_sprite_object_layer_and_party_offset()
    {
        var baseCampaign = CampaignFixture.Definition();
        var baselineObjects = baseCampaign.AllObjects.Select(o => o.Id == 2 ? o with { Layer = 8 } : o).ToArray();
        var campaign = baseCampaign with
        {
            AllObjects = baselineObjects,
            PlayerSpriteNumbers = new Dictionary<int, int> { [0] = 1, [1] = 2, [2] = 3, [3] = 4, [4] = 5, [5] = 6 },
        };
        var bundle = DynamicEventWorld.CreateNewGame(campaign);

        // Mutate all 4 M10-A9 fields via real script opcodes (including clearing obj 2's non-zero baseline layer 8 -> 0).
        var eventsJson = """
            {
              "formatVersion": 1, "profile": "faithful", "fileId": "campaign",
              "entries": [{ "id": "m10a9", "owner": { "type": "eventObject", "id": 1 }, "slot": "wTriggerScript", "kind": "trigger", "target": "L0001", "sourceAddress": 1 }],
              "commands": [
                { "label": "L0000", "op": "raw", "next": "L0001", "source": { "index": 0, "opcode": 134, "operands": [0, 0, 0] } },
                { "label": "L0001", "op": "setMusic", "musicId": 11, "mode": 0, "next": "L0002", "source": { "index": 1, "opcode": 67, "operands": [11, 0, 0] } },
                { "label": "L0002", "op": "setPlayerSprite", "playerRole": 0, "spriteNum": 21, "reload": 1, "next": "L0003", "source": { "index": 2, "opcode": 101, "operands": [0, 21, 1] } },
                { "label": "L0003", "op": "setObjectLayer", "eventObjectId": 1, "layer": 16, "next": "L0004", "source": { "index": 3, "opcode": 126, "operands": [1, 16, 0] } },
                { "label": "L0004", "op": "setObjectLayer", "eventObjectId": 2, "layer": 0, "next": "L0005", "source": { "index": 4, "opcode": 126, "operands": [2, 0, 0] } },
                { "label": "L0005", "op": "moveViewport", "xOffset": 6, "yOffset": 8, "frames": 65535, "next": "L0006", "source": { "index": 5, "opcode": 127, "operands": [6, 8, 65535] } },
                { "label": "L0006", "op": "end", "mode": "keep", "next": null, "source": { "index": 6, "opcode": 0, "operands": [0, 0, 0] } }
              ]
            }
            """;
        var events = TriggerEventCollection.Parse(
            """{"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":7,"byteLength":56,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["campaign"]}""",
            new Dictionary<string, string> { ["campaign"] = eventsJson });
        var trigger = new TriggerScriptSession(events, Language(), bundle.World);
        trigger.Start("campaign", "m10a9", 1);
        Assert.Equal(TriggerScriptPhase.Completed, trigger.Phase);
        // Direct PLAYERROLES writes do not refresh the world's cached sprite numbers.
        bundle.RoleLiveState.SetField(1, 2, 35);
        bundle.RoleLiveState.SetField(2, 2, 0);

        var gate = new ExplorationSaveGate(bundle.RoleLiveState, bundle.InventoryLiveState, bundle.CashLiveState, bundle.World);
        gate.NotifyProductionUpdateCommitted();
        var menu = CampaignFixture.SystemSaveMenu(bundle.RoleLiveState);
        // Trigger is null during stable exploration!
        var outcome = gate.TryCapture(gate.CreateRequest(),
            new ExplorationSaveActivity(null, Trigger: null, null, menu), 1, 1, "campaign/m10@sha256:abcd");
        Assert.True(outcome.Captured);

        byte[] encoded = PlayerSaveJson.EncodeToUtf8(outcome.Save!);
        PlayerSaveV2 decoded = PlayerSaveJson.Decode(encoded, "campaign/m10@sha256:abcd");
        var roles = PlayerSaveRestorePlan.Build(decoded, CampaignFixture.RoleContent());
        var restored = PlayerSaveWorldRestorePlan.BuildCampaignWorld(decoded,
            new PlayerSaveCampaignRestoreContent(
                campaign,
                new StaticSceneRules(CampaignFixture.Map(101), campaign.AllObjects.Take(2).ToArray()),
                WorldFixture.LeaderIdentity(),
                new HashSet<int> { 101, 102, 202 },
                new HashSet<int>()),
            roles);

        Assert.Equal(new TriggerMusicState(11, 0), restored.World.Audio.PersistedMusic);
        Assert.Equal(11, restored.World.Audio.MusicId);
        Assert.True(restored.World.Audio.Loop);
        Assert.Equal(21, restored.World.PlayerSpriteNumbers[0]);
        Assert.Equal(21, roles.Roles.Roles[0].SpriteNum);
        Assert.Equal(35, restored.World.PlayerSpriteNumbers[1]);
        Assert.Equal(0, restored.World.PlayerSpriteNumbers[2]);
        Assert.True(restored.World.PendingPlayerSpriteReload);
        Assert.Equal(16, restored.World.AllObjects.Single(o => o.Id == 1).Layer);
        Assert.Equal(0, restored.World.AllObjects.Single(o => o.Id == 2).Layer);
        Assert.Equal((short)16, restored.Exploration.Objects.Single(o => o.Id == 1).Layer);
        Assert.Equal((short)0, restored.Exploration.Objects.Single(o => o.Id == 2).Layer);
        Assert.Equal(128, restored.World.PartyOffsetX);
        Assert.Equal(96, restored.World.PartyOffsetY);
    }

    [Fact]
    public void Campaign_restore_falls_back_safely_when_older_v2_save_omits_optional_m10_fields()
    {
        var baseCampaign = CampaignFixture.Definition();
        var baselineObjects = baseCampaign.AllObjects.Select(o => o.Id == 1 ? o with { Layer = 12 } : o).ToArray();
        var campaign = baseCampaign with
        {
            AllObjects = baselineObjects,
            PlayerSpriteNumbers = new Dictionary<int, int> { [0] = 1, [1] = 2, [2] = 3, [3] = 4, [4] = 5, [5] = 6 },
        };

        // Older M8/M9 save omits spriteNum, object layer, partyOffsetX, and partyOffsetY.
        var legacySave = CampaignFixture.Save();
        byte[] legacyBytes = PlayerSaveJson.EncodeToUtf8(legacySave);
        string legacyText = System.Text.Encoding.UTF8.GetString(legacyBytes);
        Assert.DoesNotContain("\"spriteNum\"", legacyText);
        Assert.DoesNotContain("\"layer\":", legacyText.Split("\"objects\":[")[1].Split("],\"sceneScripts\"")[0]);
        Assert.DoesNotContain("\"partyOffsetX\"", legacyText);
        Assert.DoesNotContain("\"partyOffsetY\"", legacyText);

        PlayerSaveV2 decoded = PlayerSaveJson.Decode(legacyBytes, legacySave.ContentIdentity);
        var roles = PlayerSaveRestorePlan.Build(decoded, CampaignFixture.RoleContent());
        var restored = PlayerSaveWorldRestorePlan.BuildCampaignWorld(decoded,
            new PlayerSaveCampaignRestoreContent(
                campaign,
                new StaticSceneRules(CampaignFixture.Map(202), campaign.AllObjects.Skip(2).ToArray()),
                WorldFixture.LeaderIdentity(),
                new HashSet<int> { 101, 102, 202 },
                new HashSet<int> { 12, 34 }),
            roles);

        // Baseline sprites preserved without triggering reload; object 1 keeps static baseline layer 12; offsets default to (160, 112).
        Assert.Equal(1, restored.World.PlayerSpriteNumbers[0]);
        Assert.False(restored.World.PendingPlayerSpriteReload);
        Assert.Equal(12, restored.World.AllObjects.Single(o => o.Id == 1).Layer);
        Assert.Equal(160, restored.World.PartyOffsetX);
        Assert.Equal(112, restored.World.PartyOffsetY);
    }

    [Fact]
    public void Continued_exploration_starts_at_the_saved_position_on_a_new_scheduling_basis()
    {
        var fixture = new WorldFixture();
        var candidate = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent,
            PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent));

        Assert.True(candidate.Exploration.Update(5_000_000, 3));
        Assert.True(candidate.Exploration.Current.IsWalking);
        Assert.Equal(WorldFixture.LeaderIdentity() with { X = 1216, Y = 808, Direction = 3, Layer = 1, StepPhase = 3 },
            candidate.Exploration.Current.Leader);
        Assert.Equal((1056, 696), (candidate.Exploration.Current.Plan.CameraX, candidate.Exploration.Current.Plan.CameraY));
        Assert.False(candidate.Exploration.Update(5_000_000, 3));
        Assert.True(candidate.Exploration.Update(5_000_100, 3));
        Assert.Equal(1232, candidate.Exploration.Current.Leader.X);
    }

    [Fact]
    public void Repeated_restore_builds_isolated_candidates_and_copies_preserve_the_saved_words()
    {
        var fixture = new WorldFixture();
        var roles = PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent);
        var first = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent, roles);
        var second = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent, roles);

        Assert.Equal(first.World.SceneId, second.World.SceneId);
        Assert.Equal(first.World.Leader, second.World.Leader);
        Assert.Equal(first.World.SceneScripts.Count, second.World.SceneScripts.Count);
        Assert.Equal(first.World.SceneScripts[13], second.World.SceneScripts[13]);
        Assert.Equal(first.World.ObjectScripts[(5, 2)], second.World.ObjectScripts[(5, 2)]);
        Assert.Equal(first.World.Battlefield, second.World.Battlefield);
        Assert.Equal(first.World.BattleMusic, second.World.BattleMusic);
        Assert.Equal(first.World.CollectValue, second.World.CollectValue);
        Assert.Equal(first.World.Followers, second.World.Followers);
        Assert.Equal(first.World.PartyTrail, second.World.PartyTrail);
        Assert.Equal(first.Music, second.Music);
        Assert.Equal(Words(first.World, 6), Words(second.World, 6));

        first.World.PublishLeader(WorldFixture.LeaderIdentity() with { X = 9, Y = 9 });
        Assert.Equal(1200, second.World.Leader.X);
        Assert.Equal(1200, second.Exploration.Current.Leader.X);

        var copy = first.World.CreateIsolatedCopy();
        Assert.Equal(first.World.SceneScripts[13], copy.SceneScripts[13]);
        Assert.Equal(first.World.ObjectScripts[(7, 0)], copy.ObjectScripts[(7, 0)]);
        Assert.Equal(Words(first.World, 6), Words(copy, 6));
    }

    [Fact]
    public void Unsupported_scene_or_object_closure_rejects_fail_closed_without_a_default_scene()
    {
        var fixture = new WorldFixture();
        var roles = PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent);

        var wrongScene = fixture.WorldContent with { SceneId = 78 };
        Assert.StartsWith("$.world.sceneId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, wrongScene, roles)).Message);

        var unknownObject = new WorldFixture(WorldFixture.WorldWithObjects(
            WorldFixture.SavedObject(5), WorldFixture.SavedObject(6),
            new PlayerSaveObject(99, 10, 10, 0, 0, 1, 0, 0, 0, 0, 0, 0)));
        Assert.StartsWith("$.world.objects.objectId", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildWorld(unknownObject.Save, unknownObject.WorldContent,
                PlayerSaveRestorePlan.Build(unknownObject.Save, unknownObject.RoleContent))).Message);

        var noCurrentRow = new WorldFixture(WorldFixture.WorldWithoutCurrentSceneRow());
        Assert.StartsWith("$.world.sceneScripts", Assert.Throws<InvalidDataException>(() =>
            PlayerSaveWorldRestorePlan.BuildWorld(noCurrentRow.Save, noCurrentRow.WorldContent,
                PlayerSaveRestorePlan.Build(noCurrentRow.Save, noCurrentRow.RoleContent))).Message);
    }

    [Fact]
    public void A_consumed_auto_entry_resumes_from_the_saved_address_not_the_authored_one()
    {
        var world = new PlayerSaveWorld(77,
            new PlayerSaveLeader(1200, 800, 3, 1, 2),
            new PlayerSaveObject[]
            {
                new(5, 1250, 850, 2, 1, 2, 0, 1, 1, 0, 0, 0),
                new(6, 1210, 830, 3, 1, 1, 0, 0, 0, 16, 2, 0),
            },
            new PlayerSaveSceneScript[] { new(77, 1, 40, 0) },
            Array.Empty<PlayerSaveObjectScript>(), 3, null,
            0, 0, 0, 1, 0, false, Array.Empty<int>(), WorldFixture.DefaultTrail());
        var fixture = new WorldFixture(world);
        var candidate = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent,
            PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent));

        var events = Events();
        var session = new DynamicEventSession(
            WorldFixture.Rules().WithObjects(candidate.Exploration.Objects),
            candidate.World.Leader, events, Language(), events.GetEntry("scene", "npc"), 77, 40, 0);
        var restored6 = candidate.World.Objects.Single(o => o.Id == 6);
        Assert.Equal((16, 2, 3, 1), (restored6.AutoEntry, restored6.AutoIdleCount, restored6.Direction, restored6.State));
        var obj6 = session.World.Objects.Single(o => o.Id == 6);
        Assert.Equal((16, 3), (obj6.AutoEntry, obj6.Direction));

        Assert.True(session.Update(100));
        Assert.Equal(2, obj6.Direction);
        Assert.Equal(0, obj6.CurrentFrame);
        Assert.Equal(17, obj6.AutoEntry);
    }

    [Fact]
    public void A_restored_trigger_idle_counter_resumes_the_owners_gate_instead_of_restarting_at_zero()
    {
        var world = new PlayerSaveWorld(77,
            new PlayerSaveLeader(1200, 800, 3, 1, 2),
            new PlayerSaveObject[]
            {
                new(5, 1250, 850, 2, 1, 2, 0, 1, 392, 0, 4, 1),
                new(6, 1210, 830, 1, 2, -2, 800, 0, 0, 16, 3, 65535),
            },
            new PlayerSaveSceneScript[] { new(77, 1, 40, 0) },
            Array.Empty<PlayerSaveObjectScript>(), 3, null,
            0, 0, 0, 1, 0, false, Array.Empty<int>(), WorldFixture.DefaultTrail());
        var fixture = new WorldFixture(world);
        var candidate = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent,
            PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent));

        Assert.Equal(1, candidate.World.Objects.Single(o => o.Id == 5).TriggerIdleCount);
        Assert.Equal(4, candidate.World.Objects.Single(o => o.Id == 5).AutoIdleCount);
        Assert.Equal(65535, candidate.World.Objects.Single(o => o.Id == 6).TriggerIdleCount);
        Assert.Equal(3, candidate.World.Objects.Single(o => o.Id == 6).AutoIdleCount);

        var script = new TriggerScriptSession(CountedTriggerEvents(), Language(), candidate.World);
        script.Start("shared", "npc", 5);
        Assert.Equal(TriggerScriptPhase.Completed, script.Phase);
        Assert.Equal(new TriggerPosition("shared", "L0002", 2), script.CurrentPosition);
        Assert.Equal(0, candidate.World.Objects.Single(o => o.Id == 5).TriggerIdleCount);
        Assert.Equal(4, candidate.World.Objects.Single(o => o.Id == 5).AutoIdleCount);
        Assert.Equal(65535, candidate.World.Objects.Single(o => o.Id == 6).TriggerIdleCount);
        Assert.Equal(3, candidate.World.Objects.Single(o => o.Id == 6).AutoIdleCount);
    }

    [Fact]
    public void A_world_saved_before_the_first_setMusic_restores_a_null_music_state()
    {
        var fixture = new WorldFixture(WorldFixture.DefaultWorld(null));
        var candidate = PlayerSaveWorldRestorePlan.BuildWorld(fixture.Save, fixture.WorldContent,
            PlayerSaveRestorePlan.Build(fixture.Save, fixture.RoleContent));
        Assert.Null(candidate.Music);
    }

    private static (int X, int Y, int Direction, int CurrentFrame, int State, int VanishTime,
        int TriggerMode, int TriggerEntry, int AutoEntry, int AutoIdleCount, int TriggerIdleCount) Words(DynamicEventWorld world, int objectId)
    {
        var obj = world.Objects.Single(o => o.Id == objectId);
        return (obj.X, obj.Y, obj.Direction, obj.CurrentFrame, obj.State, obj.VanishTime,
            obj.TriggerMode, obj.TriggerEntry, obj.AutoEntry, obj.AutoIdleCount, obj.TriggerIdleCount);
    }

    private static DialogueLanguagePackage Language() =>
        new("en", [new DialogueMessageBlock(61, 61, [DialogueMessagePart.FromText("A")])]);

    private static TriggerEventCollection Events() => TriggerEventCollection.Parse("""
        {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":18,"byteLength":144,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["scene"]}
        """, new Dictionary<string, string>
        {
            ["scene"] = """
            {"formatVersion":1,"profile":"faithful","fileId":"scene","entries":[
              {"id":"npc","owner":{"type":"eventObject","id":5},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}],
            "commands":[
              {"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,0,0]}},
              {"label":"L0001","op":"end","mode":"keep","next":"L0002","source":{"index":1,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0002","op":"raw","next":"L0003","source":{"index":2,"opcode":139,"operands":[0,0,0]}},
              {"label":"L0003","op":"raw","next":"L0004","source":{"index":3,"opcode":140,"operands":[0,0,0]}},
              {"label":"L0004","op":"raw","next":"L0005","source":{"index":4,"opcode":141,"operands":[0,0,0]}},
              {"label":"L0005","op":"raw","next":"L0006","source":{"index":5,"opcode":142,"operands":[0,0,0]}},
              {"label":"L0006","op":"raw","next":"L0007","source":{"index":6,"opcode":143,"operands":[0,0,0]}},
              {"label":"L0007","op":"raw","next":"L0008","source":{"index":7,"opcode":134,"operands":[0,0,0]}},
              {"label":"L0008","op":"raw","next":"L0009","source":{"index":8,"opcode":139,"operands":[0,0,0]}},
              {"label":"L0009","op":"raw","next":"L0010","source":{"index":9,"opcode":140,"operands":[0,0,0]}},
              {"label":"L0010","op":"raw","next":"L0011","source":{"index":10,"opcode":141,"operands":[0,0,0]}},
              {"label":"L0011","op":"raw","next":"L0012","source":{"index":11,"opcode":142,"operands":[0,0,0]}},
              {"label":"L0012","op":"raw","next":"L0013","source":{"index":12,"opcode":143,"operands":[0,0,0]}},
              {"label":"L0013","op":"raw","next":"L0014","source":{"index":13,"opcode":134,"operands":[0,0,0]}},
              {"label":"L0014","op":"raw","next":"L0015","source":{"index":14,"opcode":139,"operands":[0,0,0]}},
              {"label":"L0015","op":"face","direction":1,"frame":0,"next":"L0016","source":{"index":15,"opcode":15,"operands":[1,0,0]}},
              {"label":"L0016","op":"face","direction":2,"frame":0,"next":"L0017","source":{"index":16,"opcode":15,"operands":[2,0,0]}},
              {"label":"L0017","op":"end","mode":"keep","next":null,"source":{"index":17,"opcode":0,"operands":[0,0,0]}}]}
            """,
        });

    private static TriggerEventCollection CountedTriggerEvents()
    {
        var fixture = new EventFixture();
        fixture.Index["source"]!["instructionCount"] = 4;
        fixture.Index["source"]!["byteLength"] = 32;
        fixture.Commands.Clear();
        fixture.Commands.Add(TriggerScriptControlFlowTests.Command(0, 134, """{"op":"raw"}""", 3));
        fixture.Commands.Add(TriggerScriptControlFlowTests.Command(1, 3, """{"op":"goto","to":"L0003","limit":2}""", 3));
        fixture.Commands.Add(TriggerScriptControlFlowTests.Command(2, 0, """{"op":"end","mode":"keep"}""", 3));
        fixture.Commands.Add(TriggerScriptControlFlowTests.Command(3, 0, """{"op":"end","mode":"keep"}""", 3));
        fixture.Entry["owner"]!["id"] = 5;
        fixture.Entry["target"] = "L0001";
        fixture.Entry["sourceAddress"] = 1;
        return fixture.Load();
    }

    internal static class CampaignFixture
    {
        public static SceneMap Map(int mapId) => new(mapId, new uint[16384], [new SceneFrame(0, 32, 15)]);

        public static CampaignWorldDefinition Definition()
        {
            var scenes = new[]
            {
                new CampaignSceneDefinition(SceneId: 1, MapId: 101, OnEnter: 1, OnTeleport: 2, EventObjectStartIndex: 0, EventObjectEndIndex: 2),
                new CampaignSceneDefinition(SceneId: 2, MapId: 102, OnEnter: 3, OnTeleport: 4, EventObjectStartIndex: 2, EventObjectEndIndex: 4),
            };
            var allObjects = new[]
            {
                new SceneObject(1, 100, 100, 1, 0, 0, 42, 3, 0, 0, WorldFixture.ObjectSprite),
                new SceneObject(2, 200, 120, 2, 0, 1, 42, 3, 1, 0, WorldFixture.ObjectSprite),
                new SceneObject(3, 150, 150, 1, 0, 0, 42, 3, 2, 0, WorldFixture.ObjectSprite),
                new SceneObject(4, 250, 160, 1, 0, 0, 42, 3, 3, 0, WorldFixture.ObjectSprite),
            };
            var roles = Enumerable.Range(0, 6).Select(id => new BattleRoleSnapshot(
                id, 1, 100, 100, 50, 50,
                new BattleExperienceSnapshot(0, 1, 0),
                new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
                new int[6], [], new int[9], 0)).ToArray();
            return new CampaignWorldDefinition(scenes, allObjects, roles, WorldFixture.LeaderSprite,
                MinimalRules: new StaticSceneRules(Map(101), allObjects.Take(2).ToArray()));
        }

        public static PlayerSaveV2 Save(
            int sceneId = 2,
            IReadOnlyList<PlayerSaveObject>? objects = null,
            IReadOnlyList<PlayerSaveSceneScript>? sceneScripts = null,
            IReadOnlyList<int>? followers = null)
        {
            var roles = Enumerable.Range(0, 6).Select(id => new PlayerSaveRole(
                id, 3, 44, 44, 7, 20,
                new PlayerSaveExperience(30, 3, 1), new Dictionary<string, PlayerSaveExperience>(),
                new int[6], Array.Empty<int>(), 0, 20, 19, 18, 17, 16)).ToArray();
            var world = new PlayerSaveWorld(
                sceneId,
                new PlayerSaveLeader(320, 240, 2, 0, 1),
                objects ?? new PlayerSaveObject[]
                {
                    new(1, 555, 666, 1, 0, -1, 120, 0, 0, 0, 0, 0),
                    new(4, 777, 888, 3, 0, 3, 0, 0, 0, 0, 0, 9),
                },
                sceneScripts ?? new PlayerSaveSceneScript[]
                {
                    new(1, 101, 50, 60),
                    new(2, 202, 70, 80),
                },
                Array.Empty<PlayerSaveObjectScript>(),
                battlefield: 5,
                music: new PlayerSaveMusic(4, 1),
                battleMusic: 19,
                collectValue: 45,
                screenWave: 4,
                chaseRange: 3,
                chaseSpeedChangeCycles: 25,
                nightPalette: true,
                followers: followers ?? new[] { 12, 34 },
                trail: new PlayerSaveTrailSlot[]
                {
                    new(320, 240, 2), new(304, 232, 2), new(288, 224, 1), new(272, 216, 0), new(256, 208, 3),
                });
            return new PlayerSaveV2(2, 1, 3, "campaign/m8@sha256:abcd", roles, [0], Array.Empty<PlayerSaveInventorySlot>(), 500u, world);
        }

        public static TriggerEventCollection MutationEvents() => TriggerEventCollection.Parse("""
            {"formatVersion":1,"profile":"faithful","source":{"archive":"SSS.MKF","chunk":4,"byteOrder":"little","instructionCount":5,"byteLength":40,"sha256":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"},"files":["campaign"]}
            """, new Dictionary<string, string>
            {
                ["campaign"] = """
                {"formatVersion":1,"profile":"faithful","fileId":"campaign","entries":[
                  {"id":"mutate","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}],
                "commands":[
                  {"label":"L0000","op":"raw","next":"L0001","source":{"index":0,"opcode":134,"operands":[0,0,0]}},
                  {"label":"L0001","op":"setState","eventObjectId":1,"state":9,"next":"L0002","source":{"index":1,"opcode":73,"operands":[1,9,0]}},
                  {"label":"L0002","op":"end","mode":"keep","next":"L0003","source":{"index":2,"opcode":0,"operands":[0,0,0]}},
                  {"label":"L0003","op":"setFollower","spriteNum0":0,"spriteNum1":34,"next":"L0004","source":{"index":3,"opcode":152,"operands":[0,34,0]}},
                  {"label":"L0004","op":"end","mode":"keep","next":null,"source":{"index":4,"opcode":0,"operands":[0,0,0]}}]}
                """,
            });

        public static PlayerSaveRestoreContent RoleContent() =>
            new(new Dictionary<int, BattleEquipmentObject>(), new HashSet<int>(), new HashSet<int>(), new Dictionary<int, int>());

        public static Pal.Core.Menu.ExplorationMenuSession SystemSaveMenu(RoleLiveState roles)
        {
            var menu = new Pal.Core.Menu.ExplorationMenuSession(
                [new Pal.Core.Menu.ExplorationMenuEntry(Pal.Core.Menu.ExplorationMenuPage.System, Pal.Core.Menu.ExplorationMenuSession.SystemEntryWord)],
                [new Pal.Core.Menu.ExplorationMenuMember(0, 60100, false, 1, 1, 1, 1, 1)],
                roles,
                BattleEquipmentState.Initialize(Enumerable.Range(0, 6).Select(_ => (IReadOnlyList<int>)[0, 0, 0, 0, 0, 0]).ToArray(), new Dictionary<int, BattleEquipmentObject>()),
                new Dictionary<int, ClassicBattleGrowthData> { [0] = new(Enumerable.Repeat(100, 100).ToArray(), []) },
                new Dictionary<int, string>
                {
                    [Pal.Core.Menu.ExplorationMenuSession.SystemEntryWord] = "系统",
                    [Pal.Core.Menu.ExplorationMenuSession.SaveItemWord] = "存档",
                    [Pal.Core.Menu.ExplorationMenuSession.LoadItemWord] = "读取",
                    [60100] = "李逍遥",
                });
            menu.Open();
            menu.Press(Pal.Core.Menu.ExplorationMenuKey.Confirm);
            menu.Press(Pal.Core.Menu.ExplorationMenuKey.Confirm);
            return menu;
        }
    }

    internal sealed class WorldFixture
    {
        internal static readonly SceneSprite LeaderSprite =
            new(41, Enumerable.Range(0, 16).Select(i => new SceneFrame(i, 20, 30)));
        internal static readonly SceneSprite ObjectSprite =
            new(42, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));

        public PlayerSaveV2 Save { get; }
        public PlayerSaveRestoreContent RoleContent { get; }
        public PlayerSaveWorldRestoreContent WorldContent { get; }

        public WorldFixture(PlayerSaveWorld? world = null)
        {
            Save = new PlayerSaveV2(PlayerSaveContract.CurrentVersion, saveSlot: 2, savedTimes: 5,
                "story/scene77@sha256:33cc44dd",
                new PlayerSaveRole[] { Role(0), Role(1), Role(2), Role(3), Role(4), Role(5) },
                [2, 4, 0],
                new PlayerSaveInventorySlot[] { new(7, 3, 2) },
                12345u,
                world ?? DefaultWorld(new PlayerSaveMusic(3, 1)));
            RoleContent = new(new Dictionary<int, BattleEquipmentObject>(), new HashSet<int>(),
                new HashSet<int> { 7 }, new Dictionary<int, int>());
            WorldContent = new(77, Rules(), LeaderIdentity());
        }

        public static IReadOnlyList<PlayerSaveTrailSlot> DefaultTrail() => new PlayerSaveTrailSlot[]
        {
            new(1200, 800, 3), new(1184, 792, 3), new(1168, 784, 2), new(1152, 776, 1), new(1136, 768, 0),
        };

        public static PlayerSaveWorld DefaultWorld(PlayerSaveMusic? music) => new(77,
            new PlayerSaveLeader(1200, 800, 3, 1, 2),
            new PlayerSaveObject[]
            {
                // Sparse delta: objects 5 and 6 are modified; object 7 is intentionally omitted!
                SavedObject(5), SavedObject(6),
            },
            new PlayerSaveSceneScript[] { new(77, 1, 40, 0), new(13, 0, 0, 3) },
            new PlayerSaveObjectScript[] { new(5, 2, 328), new(7, 0, 77) },
            3, music,
            battleMusic: 19, collectValue: 45, screenWave: 4, chaseRange: 3,
            chaseSpeedChangeCycles: 25, nightPalette: true, followers: new[] { 12, 34 },
            trail: DefaultTrail());

        internal static PlayerSaveObject SavedObject(int objectId) => objectId switch
        {
            5 => new(5, 1250, 850, 2, 1, 2, 0, 1, 392, 0, 0, 65535),
            6 => new(6, 1210, 830, 1, 2, -2, 800, 0, 0, 16, 3, 17),
            _ => new(7, 1300, 870, 0, 0, 3, 0, 2, 200, 0, 0, 0),
        };

        public static PlayerSaveWorld WorldWithObjects(params PlayerSaveObject[] objects)
        {
            var def = DefaultWorld(new PlayerSaveMusic(3, 1));
            return new(77, def.Leader, objects, def.SceneScripts, def.ObjectScripts, 3, def.Music,
                def.BattleMusic, def.CollectValue, def.ScreenWave, def.ChaseRange, def.ChaseSpeedChangeCycles,
                def.NightPalette, def.Followers, def.Trail);
        }

        public static PlayerSaveWorld WorldWithoutCurrentSceneRow()
        {
            var def = DefaultWorld(new PlayerSaveMusic(3, 1));
            return new(77, def.Leader, def.Objects, new PlayerSaveSceneScript[] { new(13, 0, 0, 3) },
                def.ObjectScripts, 3, def.Music,
                def.BattleMusic, def.CollectValue, def.ScreenWave, def.ChaseRange, def.ChaseSpeedChangeCycles,
                def.NightPalette, def.Followers, def.Trail);
        }

        public static StaticSceneRules Rules() => new(
            new SceneMap(1, new uint[16384], [new SceneFrame(0, 32, 15)]),
        [
            new SceneObject(5, 304, 328, 2, 0, 0, 42, 3, 0, 0, ObjectSprite) { TriggerMode = 1, TriggerEntry = 1 },
            new SceneObject(6, 352, 320, 0, 0, 0, 42, 3, 0, 0, ObjectSprite) { TriggerMode = 0, AutoEntry = 15 },
            new SceneObject(7, 400, 340, 1, 0, 0, 42, 3, 3, 2, ObjectSprite) { TriggerMode = 2, TriggerEntry = 200 },
        ]);

        public static StaticLeader LeaderIdentity() => new(320, 320, 0, 0, 0, 3, LeaderSprite);

        private static PlayerSaveRole Role(int roleId) => new(roleId, 3, 44, 44, 7, 20,
            new PlayerSaveExperience(30, 3, 1), new Dictionary<string, PlayerSaveExperience>(),
            new int[PlayerSaveContract.EquipmentSlotCount], Array.Empty<int>(), 0, 20, 19, 18, 17, 16);
    }
}
