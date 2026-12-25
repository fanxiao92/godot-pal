using Pal.Core;
using Xunit;
using Pal.Core.Exploration;
using Pal.Core.Events;

namespace Pal.Core.Tests;

public class StaticSceneRulesTests
{
    [Theory]
    [InlineData(0u, 0, -1, 0, 0, false)]
    [InlineData(0x03022500u, 0, 1, 5, 3, true)]
    [InlineData(0x07012401u, 1, 0, 4, 7, true)]
    [InlineData(0x0B030901u, 1, 2, 9, 11, false)]
    [InlineData(0x12051304u, 260, 260, 3, 2, false)]
    [InlineData(0x83022500u, 0, 1, 5, 3, true)]
    [InlineData(0x80000F01u, 1, -1, 15, 0, false)]
    [InlineData(0xFFFFFFFFu, 511, 510, 15, 15, true)]
    public void SceneMapCell_decodes_both_layers_and_blocking_from_the_original_DWORD(
        uint raw, int bottom, int top, int bottomHeight, int topHeight, bool blocked)
    {
        var cell = new SceneMapCell(raw);
        Assert.Equal((bottom, top, bottomHeight, topHeight, blocked),
            (cell.BottomFrame, cell.TopFrame, cell.BottomHeight, cell.TopHeight, cell.Blocked));
    }

    [Fact]
    public void Static_leader_uses_standing_frame_camera_and_party_anchor_without_advancing_phase()
    {
        var sprite = new SceneSprite(2, [new SceneFrame(6, 21, 30)]);
        var leader = new StaticLeader(192, 128, 2, 8, 3, 0, sprite);
        var scene = new StaticSceneRules(DrawMap());

        var plan = scene.BuildPlan(leader);

        Assert.Equal((32, 16, 6, 3), (plan.CameraX, plan.CameraY, plan.LeaderFrameIndex, plan.StepPhase));
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 2, 6, 150, 86, 130, 14),
            Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Leader));
    }

    [Fact]
    public void Collision_uses_raw_object_coordinates_state_and_global_self_id_not_visibility()
    {
        var blocker = new SceneObject(93, 175, 112, 2, 9, -3, 0, 3, 1, 2);
        var scene = new StaticSceneRules(new SceneMap(12, new uint[16384]), [blocker]);
        Assert.True(scene.IsBlocked(160, 112));
        Assert.False(scene.IsBlocked(160, 112, selfObjectId: 93));
        Assert.True(scene.IsBlocked(160, 112, selfObjectId: 1));
        Assert.False(scene.IsBlocked(160, 112, checkObjects: false));
        Assert.False(new StaticSceneRules(new SceneMap(12, new uint[16384]),
            [blocker with { X = 176 }]).IsBlocked(160, 112));
        Assert.True(new StaticSceneRules(new SceneMap(12, new uint[16384]),
            [blocker with { X = 160, Y = 119 }]).IsBlocked(160, 112));
        Assert.False(new StaticSceneRules(new SceneMap(12, new uint[16384]),
            [blocker with { X = 160, Y = 120 }]).IsBlocked(160, 112));
        Assert.False(new StaticSceneRules(new SceneMap(12, new uint[16384]),
            [blocker with { State = 1 }]).IsBlocked(160, 112));
        Assert.False(new StaticSceneRules(new SceneMap(12, new uint[16384]),
            [blocker with { X = 65535, Y = 0 }]).IsBlocked(-1, 0, checkRange: false));
    }

    [Theory]
    [InlineData(0, 0, false, false)]
    [InlineData(-1, -1, false, false)]
    [InlineData(-31, -15, false, false)]
    [InlineData(-32, 0, false, true)]
    [InlineData(0, -16, false, true)]
    [InlineData(8192, 0, false, false)]
    [InlineData(65536, 65536, false, false)]
    [InlineData(160, 4208, true, false)]
    [InlineData(160, 32640, true, true)]
    [InlineData(160, 112, true, false)]
    [InlineData(159, 112, true, true)]
    [InlineData(1856, 112, true, true)]
    [InlineData(2048, 0, false, true)]
    [InlineData(0, 2048, false, true)]
    public void Collision_preserves_signed_packing_c_division_byte_wrap_and_reference_range(int x, int y, bool range, bool expected)
    {
        var scene = new StaticSceneRules(new SceneMap(12, new uint[16384]));
        Assert.Equal(expected, scene.IsBlocked(x, y, checkRange: range));
    }

    [Fact]
    public void Objects_use_three_frame_mapping_distinct_anchors_and_stable_layer_sort_without_mutation()
    {
        var sprite = new SceneSprite(7, [new SceneFrame(3, 21, 30), new SceneFrame(5, 40, 50)]);
        var first = new SceneObject(93, 160, 112, 1, 0, 1, 7, 3, 1, 2, sprite);
        var objects = new[] { first, first with { Id = 94, CurrentFrame = 3, Layer = 0 },
            first with { Id = 95 }, first with { Id = 96, State = 0 },
            first with { Id = 97, State = -1 }, first with { Id = 98, VanishTime = 1 },
            first with { Id = 99, Sprite = null } };
        var before = objects.ToArray();
        var scene = new StaticSceneRules(DrawMap(), objects);
        var plan = scene.BuildPlan(new StaticLeader(160, 112, 0, 0, 2, 3,
            new SceneSprite(2, [new SceneFrame(0, 20, 30)])));
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Object, 7, 5, 140, 69, 121, 2, 94),
            new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 3, 150, 89, 129, 10, 93),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 3, 150, 89, 129, 10, 95)
        }, plan.Commands.Where(c => c.Source != SceneDrawSource.Background));
        Assert.Equal(before, scene.Objects);
        Assert.Equal(plan.Commands, scene.BuildPlan(new StaticLeader(160, 112, 0, 0, 2, 3,
            new SceneSprite(2, [new SceneFrame(0, 20, 30)]))).Commands);
    }

    [Fact]
    public void Background_draws_complete_bottom_then_top_with_byte_query_fallback_and_no_height_shift()
    {
        var cells = new uint[16384];
        cells[0] = 0x00030401; // bottom frame1 height4, top frame2 height0
        var scene = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 23), new SceneFrame(2, 17, 19)]));
        var plan = scene.BuildPlan(Leader());
        var background = plan.Commands.Where(c => c.Source == SceneDrawSource.Background).ToArray();
        Assert.Equal(391, background.Length);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Background, 12, 1, -48, -24, -24, 0), background[0]);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Background, 12, 0, 352, 208, 208, 0), background[389]);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Background, 12, 2, -16, -8, -8, 1), background[390]);
        Assert.Equal(SceneDrawSource.Leader, plan.Commands[^1].Source);
    }

    [Fact]
    public void Cover_scans_both_layers_includes_height_equality_and_preserves_duplicate_candidates()
    {
        var cells = new uint[16384];
        cells[130] = 0x01030101; // (1,1,0): frame1/2, height1 in both layers
        cells[128] = 0x00030001; // (0,1,0): both bitmaps present but height0
        var sprite = new SceneSprite(7, [new SceneFrame(0, 20, 30)]);
        var obj = new SceneObject(93, 32, 25, 1, 0, 0, 7, 1, 0, 0, sprite);
        var scene = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15), new SceneFrame(2, 17, 19)]),
            [obj, obj with { Id = 94 }]);
        var plan = scene.BuildPlan(Leader());
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 16, 8, 31, 8),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 16, 8, 31, 8),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 2, 16, 4, 32, 9),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 2, 16, 4, 32, 9),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 22, 2, 34, 2, 93),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 22, 2, 34, 2, 94),
            new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6)
        }, plan.Commands.Where(c => c.Source != SceneDrawSource.Background));
    }

    [Fact]
    public void Sprite_list_accepts_2048_entries_and_fails_explicitly_before_a_2049th_entry()
    {
        var sprite = new SceneSprite(7, [new SceneFrame(0, 20, 30)]);
        var objects = Enumerable.Range(1, 2048).Select(id =>
            new SceneObject((ushort)id, 160, 112, 1, 0, 0, 7, 1, 0, 0, sprite)).ToArray();
        var allowed = new StaticSceneRules(DrawMap(), objects.Take(2047)).BuildPlan(Leader());
        Assert.Equal(2048, allowed.Commands.Count(c => c.Source != SceneDrawSource.Background));
        var error = Assert.Throws<InvalidOperationException>(() =>
            new StaticSceneRules(DrawMap(), objects).BuildPlan(Leader()));
        Assert.Contains("2048", error.Message);
    }

    [Theory]
    [InlineData(0, 2, 6, 0)]
    [InlineData(4, 3, 12, 1)]
    [InlineData(5, 2, 10, 2)]
    [InlineData(65535, 3, 65533, 3)]
    public void Standing_uses_raw_stride_word_assignment_and_preserves_each_initial_phase(int word, int direction, int frame, int phase)
    {
        var leader = new StaticLeader(160, 112, direction, 65535, phase, (ushort)word,
            new SceneSprite(2, [new SceneFrame(frame, 20, 30)]));
        var plan = new StaticSceneRules(DrawMap()).BuildPlan(leader);
        Assert.Equal(frame, plan.LeaderFrameIndex);
        Assert.Equal(phase, plan.StepPhase);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 2, frame, 150, 86, 121, 65541),
            Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Leader));
    }

    [Fact]
    public void Negative_cover_scan_uses_c_truncation_and_null_queries_not_background_fallback()
    {
        var cells = new uint[16384];
        cells[0] = 0x01020100;
        var scene = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 23)]));
        var plan = scene.BuildPlan(Leader() with { X = 0, Y = 0 });
        Assert.Equal((-160, -112), (plan.CameraX, plan.CameraY));
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 0, 144, 104, 127, 8),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 144, 96, 128, 9)
        }, plan.Commands.Where(c => c.Source == SceneDrawSource.Cover));
    }

    [Fact]
    public void Object_coordinates_and_sort_keys_unpack_signed_shorts_before_stable_sort_and_final_top_packing()
    {
        var sprite = new SceneSprite(7, [new SceneFrame(0, 20, 30)]);
        var obj = new SceneObject(93, 65535, 112, 1, 0, 4096, 7, 1, 0, 0, sprite);
        var plan = new StaticSceneRules(DrawMap(), [obj, obj with { Id = 94, X = 160, Layer = -4096 }]).BuildPlan(Leader());
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, -11, 89, -32647, 32770, 93),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 150, 89, -32647, -32766, 94),
            new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6)
        }, plan.Commands.Where(c => c.Source != SceneDrawSource.Background));
    }

    [Fact]
    public void Missing_required_frames_fail_explicitly_but_hidden_vanished_and_spriteless_objects_stay_unmodified()
    {
        var sprite = new SceneSprite(7, []);
        var obj = new SceneObject(93, 65000, 65000, 1, 0, 0, 7, 3, 1, 3, sprite);
        var error = Assert.Throws<MissingSceneObjectFrameException>(() => new StaticSceneRules(DrawMap(), [obj]).BuildPlan(Leader()));
        Assert.Contains("Object 93 sprite 7 is missing frame 5", error.Message);
        Assert.Throws<InvalidOperationException>(() => new StaticSceneRules(DrawMap()).BuildPlan(
            Leader() with { Sprite = new SceneSprite(2, []) }));
        Assert.Throws<InvalidOperationException>(() => new StaticSceneRules(new SceneMap(12, new uint[16384])).BuildPlan(Leader()));
        var hidden = new[] { obj with { State = 0 }, obj with { Id = 94, State = -1 },
            obj with { Id = 95, VanishTime = 1 }, obj with { Id = 96, Sprite = null } };
        var scene = new StaticSceneRules(DrawMap(), hidden);
        var plan = scene.BuildPlan(Leader());
        Assert.DoesNotContain(plan.Commands, c => c.Source == SceneDrawSource.Object);
        Assert.Equal(hidden, scene.Objects);
    }

    [Theory]
    [InlineData(15, 0, 0)]
    [InlineData(16, 0, 1)]
    [InlineData(31, 7, 2)]
    [InlineData(31, 8, 1)]
    [InlineData(31, 9, 130)]
    [InlineData(0, 8, 128)]
    [InlineData(0, 7, 0)]
    [InlineData(16, 16, 129)]
    [InlineData(-1, 9, 128)]
    [InlineData(-1, 8, 0)]
    public void Collision_diamond_boundary_hits_the_literal_raw_cell(int x, int y, int blockedIndex)
    {
        var cells = new uint[16384];
        cells[blockedIndex] = 0x2000;
        Assert.True(new StaticSceneRules(new SceneMap(12, cells)).IsBlocked(x, y, checkRange: false));
        Assert.False(new StaticSceneRules(new SceneMap(12, new uint[16384])).IsBlocked(x, y, checkRange: false));
    }

    [Fact]
    public void Cover_queries_wrap_to_byte_but_positions_keep_unwrapped_candidate_coordinates()
    {
        var cells = new uint[16384];
        cells[778] = 0x0201; // (5,6,0), frame1 height2
        var scene = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15)]));
        var plan = scene.BuildPlan(Leader() with { X = -32609 });
        Assert.Equal(32767, plan.CameraX);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 145, 88, 119, 16),
            Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Cover));
    }

    private static StaticSceneRules SceneWithObjectAndCoverAtEqualDepth()
    {
        var cells = new uint[16384];
        cells[778] = 0x0201;
        var obj = new SceneObject(93, 160, 110, 1, 0, 0, 7, 1, 0, 0,
            new SceneSprite(7, [new SceneFrame(0, 20, 30)]));
        return new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15)]), [obj]);
    }

    [Fact]
    public void Equal_sort_keys_keep_leader_cover_then_object_then_its_cover_in_insertion_order()
    {
        var plan = SceneWithObjectAndCoverAtEqualDepth().BuildPlan(Leader());
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 144, 88, 119, 16),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 150, 87, 119, 2, 93),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 144, 88, 119, 16),
            new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6)
        }, plan.Commands.Where(c => c.Source != SceneDrawSource.Background));
    }

    [Fact]
    public void Wide_actor_cover_positions_pack_signed_shorts_and_keep_each_byte_wrapped_candidate()
    {
        var cells = new uint[16384];
        cells[896] = 0x0101; // (0,7,0), frame1 height1
        var plan = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15)])).BuildPlan(
            Leader() with { Sprite = new SceneSprite(2, [new SceneFrame(0, 65535, 1)]) });
        var covers = plan.Commands.Where(c => c.Source == SceneDrawSource.Cover).ToArray();
        Assert.Equal(new[] { 8176, 16368, 24560, 32752, -24592, -16400, -8208, -16 }, covers.Select(c => c.Left));
        Assert.All(covers, c => Assert.Equal((104, 127, 8, 1), (c.Top, c.SortY, c.Layer, c.FrameIndex)));
    }

    [Fact]
    public void Zero_half_scan_continues_with_only_the_two_right_candidates_for_subsequent_columns()
    {
        var cells = new uint[16384];
        cells[132] = 0x0101; // (2,1,0)
        cells[129] = 0x0102; // (0,1,1)
        cells[131] = 0x0103; // (1,1,1)
        var obj = new SceneObject(93, 43, 25, 1, 0, 0, 7, 1, 0, 0,
            new SceneSprite(7, [new SceneFrame(0, 20, 30)]));
        var plan = new StaticSceneRules(new SceneMap(12, cells,
            [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15),
             new SceneFrame(2, 32, 15), new SceneFrame(3, 32, 15)]), [obj]).BuildPlan(Leader());
        Assert.Equal(new[] {
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 48, 8, 31, 8),
            new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 33, 2, 34, 2, 93),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 2, 0, 16, 39, 8),
            new SceneDrawCommand(SceneDrawSource.Cover, 12, 3, 32, 16, 39, 8),
            new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6)
        }, plan.Commands.Where(c => c.Source != SceneDrawSource.Background));
    }

    [Fact]
    public void Scene_snapshot_owns_immutable_copies_and_rejects_conflicting_object_sprite_identity()
    {
        var cells = new uint[16384];
        var frames = new[] { new SceneFrame(0, 20, 30) };
        var sprite = new SceneSprite(7, frames);
        var objects = new[] { new SceneObject(93, 160, 112, 2, 0, 0, 7, 1, 0, 0, sprite) };
        var scene = new StaticSceneRules(new SceneMap(12, cells, [new SceneFrame(0, 32, 15)]), objects);
        cells[0] = 0x2000;
        frames[0] = new SceneFrame(0, 50, 60);
        objects[0] = objects[0] with { State = 0 };
        Assert.False(scene.IsBlocked(0, 0, checkRange: false));
        Assert.True(scene.IsBlocked(160, 112));
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 150, 89, 121, 2, 93),
            Assert.Single(scene.BuildPlan(Leader()).Commands, c => c.Source == SceneDrawSource.Object));
        Assert.Throws<ArgumentException>(() => new StaticSceneRules(DrawMap(),
            [objects[0] with { SpriteNumber = 8 }]));
    }

    [Theory]
    [InlineData(65526, 112, true)]
    [InlineData(65525, 112, false)]
    [InlineData(329, 112, true)]
    [InlineData(330, 112, false)]
    [InlineData(160, 65525, true)]
    [InlineData(160, 65524, false)]
    [InlineData(160, 218, true)]
    [InlineData(160, 219, false)]
    public void Object_culling_uses_reference_vy_and_real_frame_size(int x, int y, bool visible)
    {
        var obj = new SceneObject(93, (ushort)x, (ushort)y, 1, 0, 9, 7, 1, 0, 0,
            new SceneSprite(7, [new SceneFrame(0, 20, 30)]));
        var plan = new StaticSceneRules(DrawMap(), [obj]).BuildPlan(Leader());
        Assert.Equal(visible, plan.Commands.Any(c => c.Source == SceneDrawSource.Object));
    }

    [Fact]
    public void Sprite_list_limit_also_counts_every_cover_and_not_background_commands()
    {
        var cells = new uint[16384];
        cells[778] = 0x0201;
        var map = new SceneMap(12, cells, [new SceneFrame(0, 32, 15), new SceneFrame(1, 32, 15)]);
        var sprite = new SceneSprite(7, [new SceneFrame(0, 20, 30)]);
        var objects = Enumerable.Range(1, 1024).Select(id =>
            new SceneObject((ushort)id, 160, 110, 1, 0, 0, 7, 1, 0, 0, sprite)).ToArray();
        var allowed = new StaticSceneRules(map, objects.Take(1023)).BuildPlan(Leader());
        Assert.Equal(2048, allowed.Commands.Count(c => c.Source != SceneDrawSource.Background));
        Assert.Throws<InvalidOperationException>(() => new StaticSceneRules(map, objects).BuildPlan(Leader()));
    }

    [Fact]
    public void Invalid_metadata_and_unvalidated_direction_or_phase_fail_explicitly()
    {
        Assert.Throws<ArgumentException>(() => new SceneMap(12, new uint[1]));
        Assert.Throws<ArgumentException>(() => new SceneSprite(2, [new SceneFrame(0, 0, 30)]));
        Assert.Throws<ArgumentException>(() => new SceneSprite(2, [new SceneFrame(0, 20, 65536)]));
        Assert.Throws<ArgumentException>(() => new SceneSprite(2, [new SceneFrame(-1, 20, 30)]));
        Assert.Throws<ArgumentException>(() => new SceneSprite(2, [new SceneFrame(0, 20, 30), new SceneFrame(0, 20, 30)]));
        var obj = new SceneObject(1, 160, 112, 2, 0, 0, 0, 0, 0, 0);
        Assert.Throws<ArgumentException>(() => new StaticSceneRules(DrawMap(), [obj with { Id = 0 }]));
        Assert.Throws<ArgumentException>(() => new StaticSceneRules(DrawMap(), [obj, obj]));
        var scene = new StaticSceneRules(DrawMap());
        Assert.Throws<ArgumentOutOfRangeException>(() => scene.BuildPlan(Leader() with { Direction = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => scene.BuildPlan(Leader() with { Direction = 4 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => scene.BuildPlan(Leader() with { StepPhase = -1 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => scene.BuildPlan(Leader() with { StepPhase = 4 }));
    }

    private static SceneMap DrawMap() => new(12, new uint[16384], [new SceneFrame(0, 32, 15)]);
    private static StaticLeader Leader() => new(160, 112, 0, 0, 0, 3,
        new SceneSprite(2, [new SceneFrame(0, 20, 30)]));

    [Fact]
    public void Collision_uses_the_diamond_half_row_blocking_bit()
    {
        var cells = new uint[64 * 128 * 2];
        cells[1] = 0x2000;
        var scene = new StaticSceneRules(new SceneMap(12, cells));

        Assert.False(scene.IsBlocked(0, 0, checkRange: false));
        Assert.True(scene.IsBlocked(16, 0, checkRange: false));
    }

    [Theory]
    [InlineData(58, 169, 117, 135, 115)]
    [InlineData(67, 171, 117, 133, 115)]
    [InlineData(75, 172, 118, 132, 114)]
    public void Smooth_roof_covers_the_visible_overlap_through_the_column_boundary(int ms, int x, int y, int left, int top)
    {
        var cells = new uint[16384];
        cells[(8 * 64 + 5) * 2] = 0x01020000;
        var rules = new StaticSceneRules(new SceneMap(12, cells, [new(0, 32, 15), new(1, 32, 15)]));
        var sprite = new SceneSprite(2, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24)));
        var leader = Leader() with { Sprite = sprite };
        var session = new DynamicEventSession(rules, leader, new DynamicEventSessionTests.DynamicFixture().Load(),
            new("en", []), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        session.Update((uint)ms);
        var pose = session.SampleLeader((uint)ms);
        Assert.Equal((x, y), (pose.X, pose.Y));
        Assert.Equal((160, 112), (session.World.Leader.X, session.World.Leader.Y));
        int frame = pose.GestureFrame(3, walking: true);
        var plan = session.World.ActiveRules!.BuildPlan(pose, frame);
        Assert.Equal((x - 160, y - 112), (plan.CameraX, plan.CameraY));
        var roof = Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Background && c.Layer == 1);
        Assert.Equal((left, top), (roof.Left, roof.Top));
        var actor = Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Leader);
        Assert.Equal((152, 92, 122), (actor.Left, actor.Top, actor.SortY));
        // Screen pixel (152,115) is inside both opaque frames at all three samples.
        Assert.InRange(152 - roof.Left, 0, 31);
        Assert.InRange(115 - roof.Top, 0, 14);
        var cover = Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Cover);
        Assert.Equal((left, top, 1), (cover.Left, cover.Top, cover.FrameIndex));
        Assert.True(cover.SortY > actor.SortY);
        Assert.Equal(cover, plan.Commands[^1]);
        session.Release(ExplorationKey.EastPrimary);
        session.Update(100);
        Assert.Equal((176, 120), (session.World.Leader.X, session.World.Leader.Y));
    }

    [Theory]
    [InlineData(ExplorationKey.NorthPrimary, 176, 120, 119, 118, 118)]
    [InlineData(ExplorationKey.EastPrimary, 176, 120, 121, 122, 122)]
    [InlineData(ExplorationKey.SouthPrimary, 192, 112, 119, 118, 118)]
    [InlineData(ExplorationKey.WestPrimary, 192, 128, 121, 122, 122)]
    public void Smooth_right_half_roof_stays_in_front_across_the_column_boundary(
        ExplorationKey direction, int startX, int startY, int firstY, int middleY, int lastY)
    {
        var session = StartRightHalfRoofStep(direction, startX, startY, 32, 0, 0x01020000);
        var rules = session.World.ActiveRules!;
        var leader = session.World.Leader;

        int CoverCount(uint ms, int x, int y, int classicCount)
        {
            var pose = session.SampleLeader(startX == 176 ? ms : 100 - ms);
            Assert.Equal((x, y), (pose.X, pose.Y));
            int frame = pose.GestureFrame(3, walking: true);
            var classic = leader with { X = pose.X, Y = pose.Y, Direction = pose.Direction, StepPhase = pose.StepPhase };
            var original = rules.BuildPlan(classic, frame);
            Assert.Equal(classicCount, original.Commands.Count(c => c.Source == SceneDrawSource.Cover));
            var plan = rules.BuildPlan(pose, frame, [], previousPlan: original);
            var actor = Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Leader);
            var roof = Assert.Single(plan.Commands, c => c.Source == SceneDrawSource.Background && c.Layer == 1);
            Assert.Equal((144, 92, 122), (actor.Left, actor.Top, actor.SortY));
            // The roof starts at (192,112) in world space. Pixel (174,114) is inside both frames.
            Assert.Equal((352 - x, 224 - y), (roof.Left, roof.Top));
            Assert.InRange(174 - roof.Left, 0, 31);
            Assert.InRange(114 - roof.Top, 0, 14);
            var covers = plan.Commands.Where(c => c.Source == SceneDrawSource.Cover).ToArray();
            foreach (var cover in covers)
            {
                Assert.Equal((roof.Left, roof.Top, 1, roof.Top + 24), (cover.Left, cover.Top, cover.FrameIndex, cover.SortY));
                Assert.True(cover.SortY > actor.SortY);
                Assert.Equal(cover, plan.Commands[^1]);
            }
            return covers.Length;
        }

        Assert.Equal(new[] { 1, 1, 1 }, new[]
        {
            CoverCount(12, 178, firstY, 1), CoverCount(19, 179, middleY, 0), CoverCount(25, 180, lastY, 1)
        });
    }

    [Theory]
    [InlineData(29, 0, 6, 0x01020000, false)] // Right edge at 192: touching only.
    [InlineData(30, 0, 12, 0x01020000, true)] // One pixel of overlap.
    [InlineData(32, 8, 44, 0x01020000, false)] // Previous row, roof sorts behind the raised actor.
    [InlineData(32, 8, 44, 0x02020000, true)] // Same intersection, taller roof sorts in front.
    public void Smooth_right_half_roof_requires_visible_overlap_and_depth(int width, int layer, int ms, int cell, bool covered)
    {
        var session = StartRightHalfRoofStep(ExplorationKey.EastPrimary, 176, 120, width, layer, (uint)cell);
        var pose = session.SampleLeader((uint)ms);
        var plan = session.World.ActiveRules!.BuildPlan(pose, pose.GestureFrame(3, walking: true));
        Assert.Equal(covered ? 1 : 0, plan.Commands.Count(c => c.Source == SceneDrawSource.Cover));
    }

    [Theory]
    [InlineData(ExplorationKey.EastPrimary, 0x02020000, 144, 1, 0)]
    [InlineData(ExplorationKey.WestPrimary, 0x02020000, 144, 1, 0)]
    [InlineData(ExplorationKey.EastPrimary, 0x03020000, 152, 0, 1)] // Greater depth wins over row order.
    public void Smooth_right_half_roof_preserves_painter_order_across_the_column_boundary(
        ExplorationKey direction, int halfCell, int halfDepth, int firstFrame, int topFrame)
    {
        bool east = direction == ExplorationKey.EastPrimary;
        var session = StartRightHalfRoofStep(direction, east ? 176 : 192, east ? 120 : 128,
            32, 8, (uint)halfCell, nextRowCell: 0x01010000);
        StaticScenePlan? previous = null;

        (int First, int Top) Draw(uint ms, int x, int y)
        {
            var pose = session.SampleLeader(ms);
            Assert.Equal((x, y), (pose.X, pose.Y));
            var plan = session.World.ActiveRules!.BuildPlan(pose, pose.GestureFrame(3, walking: true), [], previousPlan: previous);
            previous = plan;
            Assert.Equal((x - 160, y - 112), (plan.CameraX, plan.CameraY));
            var foreground = plan.Commands.Where(c => c.Source != SceneDrawSource.Background).ToArray();
            Assert.Equal(3, foreground.Length);
            Assert.Equal(SceneDrawSource.Leader, foreground[0].Source);
            var half = Assert.Single(foreground, c => c.Source == SceneDrawSource.Cover && c.FrameIndex == 1);
            var whole = Assert.Single(foreground, c => c.Source == SceneDrawSource.Cover && c.FrameIndex == 0);
            Assert.Equal((192, 112, halfDepth), (half.Left + plan.CameraX, half.Top + plan.CameraY, half.SortY + plan.CameraY));
            Assert.Equal((176, 120, 144), (whole.Left + plan.CameraX, whole.Top + plan.CameraY, whole.SortY + plan.CameraY));

            // Both opaque roofs and the actor cover world pixel (194,122), so the last draw wins there.
            foreach (var command in foreground)
            {
                Assert.InRange(194 - plan.CameraX - command.Left, 0, 31);
                Assert.InRange(122 - plan.CameraY - command.Top, 0, command.Source == SceneDrawSource.Leader ? 23 : 14);
            }
            return (foreground[1].FrameIndex, foreground[2].FrameIndex);
        }

        var actual = east
            ? new[] { Draw(38, 182, 123), Draw(44, 183, 124), Draw(50, 184, 124) }
            : new[] { Draw(50, 184, 124), Draw(56, 183, 124), Draw(62, 182, 123) };
        var expected = (firstFrame, topFrame);
        Assert.Equal(new[] { expected, expected, expected }, actual);
    }

    private static DynamicEventSession StartRightHalfRoofStep(ExplorationKey direction, int startX, int startY,
        int width, int layer, uint cell, uint nextRowCell = 0)
    {
        var cells = new uint[16384];
        cells[(7 * 64 + 6) * 2 + 1] = cell;
        cells[(8 * 64 + 6) * 2] = nextRowCell;
        var rules = new StaticSceneRules(new SceneMap(12, cells, [new(0, 32, 15), new(1, 32, 15)]));
        var leader = Leader() with { X = (short)startX, Y = (short)startY, Layer = (ushort)layer,
            Sprite = new SceneSprite(2, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, width, 24))) };
        var session = new DynamicEventSession(rules, leader, new DynamicEventSessionTests.DynamicFixture().Load(),
            new("en", []), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Press(direction);
        session.Update(0);
        return session;
    }

    [Theory]
    [InlineData(112, 0, true)]
    [InlineData(111, 0, false)] // Actor bottom abuts the tile without overlapping.
    [InlineData(112, 64, false)] // Raised actor sorts in front.
    public void Smooth_roof_supplement_requires_overlap_depth_and_an_intermediate_pose(int startY, int layer, bool covered)
    {
        var cells = new uint[16384];
        cells[(8 * 64 + 6) * 2] = 0x01020000;
        var rules = new StaticSceneRules(new SceneMap(12, cells, [new(0, 32, 15), new(1, 32, 15)]));
        var leader = Leader() with { X = 192, Y = (short)startY, Layer = (ushort)layer,
            Sprite = new SceneSprite(2, Enumerable.Range(0, 12).Select(i => new SceneFrame(i, 16, 24))) };
        var session = new DynamicEventSession(rules, leader, new DynamicEventSessionTests.DynamicFixture().Load(),
            new("en", []), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);
        var pose = session.SampleLeader(67);
        Assert.Equal(203, pose.X);
        var classic = leader with { X = pose.X, Y = pose.Y, Direction = pose.Direction, StepPhase = pose.StepPhase };
        var original = rules.BuildPlan(classic, 0);
        Assert.DoesNotContain(original.Commands, c => c.Source == SceneDrawSource.Cover);
        var sampled = rules.BuildPlan(pose, 0, [], previousPlan: original);
        Assert.Equal(covered, sampled.Commands.Any(c => c.Source == SceneDrawSource.Cover));
        Assert.Same(sampled.Commands, rules.BuildPlan(session.SampleLeader(68), 0, [], previousPlan: sampled).Commands);
        Assert.Equal(original.Commands.ToArray(), rules.BuildPlan(classic, 0, [], previousPlan: sampled).Commands.ToArray());
    }

    [Fact]
    public void BuildPlan_reuses_the_complete_batch_for_equal_integer_samples_of_a_smooth_step()
    {
        var rules = SceneWithObjectAndCoverAtEqualDepth();
        var leader = DynamicEventSessionTests.DynamicFixture.Leader() with { X = 160, Y = 112 };
        var session = new DynamicEventSession(rules, leader, new DynamicEventSessionTests.DynamicFixture().Load(),
            new("en", []), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Press(ExplorationKey.EastPrimary);
        session.Update(0);

        StaticScenePlan Sample(uint now, StaticScenePlan? previous)
        {
            session.Update(now);
            Assert.True(session.IsStepping);
            var pose = session.SampleLeader(now);
            Assert.Equal((168, 116), (pose.X, pose.Y));
            return session.World.ActiveRules!.BuildPlan(pose, pose.GestureFrame(3, walking: true), [], previousPlan: previous);
        }

        var first = Sample(50, null);
        var second = Sample(51, first);
        Assert.Equal((8, 4), (second.CameraX, second.CameraY));
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 142, 83, 115, 2, 93),
            Assert.Single(second.Commands, c => c.Source == SceneDrawSource.Object));
        Assert.Same(first.Commands, second.Commands);
    }

    [Fact]
    public void BuildPlan_reuses_smooth_step_commands_when_only_the_auto_script_address_advances()
    {
        var scene = SceneWithObjectAndCoverAtEqualDepth();
        var rules = scene.WithObjects([scene.Objects[0] with { AutoEntry = 6 }]);
        var leader = DynamicEventSessionTests.DynamicFixture.Leader() with { X = 160, Y = 112 };
        var session = new DynamicEventSession(rules, leader, new DynamicEventSessionTests.DynamicFixture().Load(),
            new("en", []), 1, 0, 0) { MovementMode = ExplorationMovementMode.Smooth };
        session.Update(0);
        session.Press(ExplorationKey.EastPrimary);
        session.Update(50);

        session.Update(97);
        Assert.True(session.IsStepping);
        var world = session.World;
        Assert.Equal((1u, 7), (world.FrameNumber, world.Objects[0].AutoEntry));
        var before = world.ActiveRules!;
        var pose = session.SampleLeader(97);
        Assert.Equal((168, 116), (pose.X, pose.Y));
        var first = before.BuildPlan(pose, pose.GestureFrame(3, walking: true));

        session.Update(101);
        Assert.True(session.IsStepping);
        Assert.Equal((2u, 8), (world.FrameNumber, world.Objects[0].AutoEntry));
        var after = world.ActiveRules!;
        Assert.Equal(7, before.Objects[0].AutoEntry);
        Assert.Equal(before.Objects[0] with { AutoEntry = 8 }, after.Objects[0]);
        var nextPose = session.SampleLeader(101);
        Assert.Equal(pose, nextPose);
        var second = after.BuildPlan(nextPose, nextPose.GestureFrame(3, walking: true), [], previousPlan: first);
        Assert.NotSame(first, second);
        Assert.Equal((8, 4), (second.CameraX, second.CameraY));
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Object, 7, 0, 142, 83, 115, 2, 93),
            Assert.Single(second.Commands, c => c.Source == SceneDrawSource.Object));
        Assert.Equal(first.Commands.ToArray(), second.Commands.ToArray());
        Assert.Same(first.Commands, second.Commands);

        var hidden = after.WithObjects([after.Objects[0] with { State = 0 }]);
        var third = hidden.BuildPlan(nextPose, second.LeaderFrameIndex, [], previousPlan: second);
        Assert.DoesNotContain(third.Commands, c => c.Source == SceneDrawSource.Object);
    }

    [Fact]
    public void BuildPlan_at_fixed_camera_tracks_ordered_party_poses_frames_and_same_id_sprite_replacement()
    {
        var rules = new StaticSceneRules(DrawMap());
        var leader = Leader();
        var sprite = new SceneSprite(20, [new SceneFrame(0, 16, 24), new SceneFrame(1, 16, 24)]);
        var party = new[] { new PartyRenderActor(20, sprite, 176, 120, 0, 0, 0) };
        var first = rules.BuildPlan(leader, 0, party);
        var same = rules.BuildPlan(leader, 0, [party[0] with { }], previousPlan: first);
        Assert.Same(first.Commands, same.Commands);

        party[0] = party[0] with { Y = 104 };
        var moved = rules.BuildPlan(leader, 0, party, previousPlan: same);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 20, 0, 168, 84, 114, 6), moved.Commands[^2]);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 20, 0, 168, 100, 130, 6), first.Commands[^1]);
        party[0] = party[0] with { FrameIndex = 1 };
        var animated = rules.BuildPlan(leader, 0, party, previousPlan: moved);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 20, 1, 168, 84, 114, 6), animated.Commands[^2]);
        party[0] = party[0] with { Sprite = new SceneSprite(20, [new SceneFrame(1, 20, 30)]) };
        var replaced = rules.BuildPlan(leader, 0, party, previousPlan: animated);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Leader, 20, 1, 166, 78, 114, 6), replaced.Commands[^2]);
    }

    [Fact]
    public void BuildPlan_reuses_hidden_countdown_but_restores_the_object_and_its_cover_in_order()
    {
        var scene = SceneWithObjectAndCoverAtEqualDepth();
        var leader = Leader();
        StaticScenePlan Draw(short vanish, StaticScenePlan? previous) =>
            scene.WithObjects([scene.Objects[0] with { VanishTime = vanish }])
                .BuildPlan(leader, 0, [], previousPlan: previous);

        var hidden = Draw(5, null);
        var ticking = Draw(4, hidden);
        Assert.DoesNotContain(ticking.Commands, c => c.Source == SceneDrawSource.Object);
        Assert.Single(ticking.Commands, c => c.Source == SceneDrawSource.Cover);
        Assert.Same(hidden.Commands, ticking.Commands);

        var visible = Draw(0, ticking);
        Assert.Equal(new[] { SceneDrawSource.Cover, SceneDrawSource.Object, SceneDrawSource.Cover, SceneDrawSource.Leader },
            visible.Commands.Where(c => c.Source != SceneDrawSource.Background).Select(c => c.Source));
        Assert.Equal(93, Assert.Single(visible.Commands, c => c.Source == SceneDrawSource.Object).ObjectId);
        Assert.Equal(visible.Commands.ToArray(), Draw(-1, hidden).Commands.ToArray());
        Assert.Equal(hidden.Commands.ToArray(), Draw(1, visible).Commands.ToArray());
    }

    [Fact]
    public void BuildPlan_at_fixed_camera_refreshes_cover_when_an_object_vanishes_or_the_map_is_replaced()
    {
        var rules = SceneWithObjectAndCoverAtEqualDepth();
        var leader = Leader();
        var first = rules.BuildPlan(leader);
        var hidden = rules.WithObjects([rules.Objects[0] with { VanishTime = 1 }]);
        var vanished = hidden.BuildPlan(leader, 0, null, previousPlan: first);
        var standing = new SceneDrawCommand(SceneDrawSource.Leader, 2, 0, 150, 86, 122, 6);
        Assert.Equal(new[] { new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 144, 88, 119, 16), standing },
            vanished.Commands.Where(c => c.Source != SceneDrawSource.Background));
        var flat = new StaticSceneRules(DrawMap(), hidden.Objects).BuildPlan(leader, 0, null, previousPlan: vanished);
        Assert.Equal(standing, Assert.Single(flat.Commands, c => c.Source != SceneDrawSource.Background));
    }

    [Fact]
    public void BuildPlan_preserves_tile_coordinates_and_cover_order_when_scrolling_across_a_row_and_back()
    {
        var rules = SceneWithObjectAndCoverAtEqualDepth();
        var previous = rules.BuildPlan(Leader());
        foreach (var (x, y, count, reuse) in new[]
        {
            (8, 4, 390, true), (16, 8, 416, false), (20, 10, 416, true),
            (16, 8, 416, true), (8, 4, 390, false), (0, 0, 390, true)
        })
        {
            var leader = Leader() with { X = (short)(160 + x), Y = (short)(112 + y) };
            var plan = rules.BuildPlan(leader, 0, null, previousPlan: previous);
            var layers = Assert.IsType<SceneDrawLayers>(plan.Commands);
            Assert.Equal(reuse, ReferenceEquals(Assert.IsType<SceneDrawLayers>(previous.Commands).Background, layers.Background));
            Assert.Equal(count, layers.Background.Count);
            Assert.Equal(new SceneDrawCommand(SceneDrawSource.Background, 12, 0, -48 - x, -24 - y, -24 - y, 0), plan.Commands[0]);
            var actors = plan.Commands.Skip(count).ToArray();
            int npc = Array.FindIndex(actors, c => c.Source == SceneDrawSource.Object);
            Assert.True(npc >= 0);
            Assert.Equal(new SceneDrawCommand(SceneDrawSource.Cover, 12, 1, 144 - x, 88 - y, 119 - y, 16), actors[npc + 1]);
            Assert.Equal(rules.BuildPlan(leader).Commands.ToArray(), plan.Commands.ToArray());
            previous = plan;
        }
    }

    [Fact]
    public void Legacy_build_plan_method_group_preserves_anchors_and_default_camera()
    {
        var rules = new StaticSceneRules(DrawMap());
        Func<StaticLeader, int, IReadOnlyList<PartyRenderActor>?, int, int, StaticScenePlan> build = rules.BuildPlan;
        var custom = build(Leader(), 0, null, 152, 108);
        Assert.Equal((8, 4), (custom.CameraX, custom.CameraY));
        var standard = rules.BuildPlan(Leader(), 0, extraPartyActors: null);
        Assert.Equal((0, 0), (standard.CameraX, standard.CameraY));
    }

    [Fact]
    public void BuildPlan_draws_extra_party_members_and_followers_in_painter_order_with_custom_anchor()
    {
        var partnerSprite = new SceneSprite(3, [new SceneFrame(0, 20, 30)]);
        var followerSprite = new SceneSprite(20, [new SceneFrame(0, 16, 24)]);
        var extraActors = new[]
        {
            new PartyRenderActor(3, partnerSprite, X: 144, Y: 104, Direction: 0, Layer: 0, FrameIndex: 0),
            new PartyRenderActor(20, followerSprite, X: 176, Y: 120, Direction: 0, Layer: 0, FrameIndex: 0),
        };
        var scene = new StaticSceneRules(DrawMap());
        var plan = scene.BuildPlan(Leader(), leaderFrameIndex: 0, extraPartyActors: extraActors, anchorX: 160, anchorY: 112);

        var actors = plan.Commands.Where(c => c.Source == SceneDrawSource.Leader).ToArray();
        Assert.Equal(3, actors.Length);
        // Sorted by SortY: partner (Y=104 -> sortY=114), leader (Y=112 -> sortY=122), follower (Y=120 -> sortY=130)
        Assert.Equal(new[] { 3, 2, 20 }, actors.Select(a => a.ResourceId).ToArray());
        Assert.Equal((134, 78, 114), (actors[0].Left, actors[0].Top, actors[0].SortY));
        Assert.Equal((150, 86, 122), (actors[1].Left, actors[1].Top, actors[1].SortY));
        Assert.Equal((168, 100, 130), (actors[2].Left, actors[2].Top, actors[2].SortY));
    }
}
