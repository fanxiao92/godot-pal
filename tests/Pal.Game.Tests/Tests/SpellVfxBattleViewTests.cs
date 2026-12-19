using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using GdUnit4;
using Godot;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Core.State;
using Pal.Game.Audio;
using Pal.Game.Battle;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

/// <summary>M9-10 (#315) synthetic runtime integration tests covering:
/// 1. All MAGIC_TYPE bottom-center anchors (player/coop &amp; enemy) with signed XOffset/YOffset
/// 2. Unified sortY = pos.Y + sLayerOffset Y-Sort occlusion, X tie-break, and two-pass color shift
/// 3. StoryBattlePoseClock variable frame-rate (wSpeed + 5) * 10 ms and 16ms battle fade-in
/// 4. wKeepEffect == 0xFFFF persistent background bake (and wScreenWave >= 9 suppression)
/// 5. DrawSnapshot &amp; Route C PalOffscreenCompositor color shift (0..10 &amp; sBackgroundColorShift),
///    battle wave, tail screen shake, fade-in, and M9-5 PalAudioHost frame-0 SFX trigger
/// 6. Summon chained FollowUpVisual playback (brighten -> backup/fade -> summon -> follow-up)
/// 7. Full 0x0092 showMagicCastAnimation Core -> StoryBattleMagicCastDriver -> AcknowledgeTransition
///    -> ActiveBattle.FightersUpdateCount roundtrip.</summary>
[TestSuite, RequireGodotRuntime]
[TestCategory("Battle")]
public class SpellVfxBattleViewTests
{
    private sealed class FixedRandom : IBattleRandom
    {
        public int NextInclusive(int from, int to) => from;
        public float NextInclusive(float from, float to) => from;
    }

    [TestCase(Timeout = 30000)]
    public void StoryBattlePoseClock_supports_variable_magic_speed_and_16ms_fade_in()
    {
        // wSpeed = -5 -> 0ms (immediate), wSpeed = 0 -> 50ms, wSpeed = 5 -> 100ms, wSpeed = 10 -> 150ms
        var zeroClock = StoryBattlePoseClock.StartForMagicSpeed(1000u, -5);
        AssertThat(zeroClock.FrameDurationMs).IsEqual(0);
        AssertThat(zeroClock.Advance(1000u).Pose).IsEqual(1);

        var speed0 = StoryBattlePoseClock.StartForMagicSpeed(1000u, 0);
        AssertThat(speed0.FrameDurationMs).IsEqual(50);
        AssertThat(speed0.Advance(1049u).Pose).IsEqual(0);
        AssertThat(speed0.Advance(1050u).Pose).IsEqual(1);

        var speed5 = StoryBattlePoseClock.StartForMagicSpeed(2000u, 5);
        AssertThat(speed5.FrameDurationMs).IsEqual(100);
        AssertThat(speed5.Advance(2099u).Pose).IsEqual(0);
        AssertThat(speed5.Advance(2100u).Pose).IsEqual(1);

        var fadeClock = StoryBattlePoseClock.StartForBattleFade(3000u);
        AssertThat(fadeClock.FrameDurationMs).IsEqual(16);
        AssertThat(fadeClock.Advance(3015u).Pose).IsEqual(0);
        AssertThat(fadeClock.Advance(3016u).Pose).IsEqual(1);
    }

    [TestCase(Timeout = 30000)]
    public void MagicAnchors_resolve_all_MAGIC_TYPE_variants_for_player_and_enemy()
    {
        Vector2[] players = [new(180, 180), new(234, 170), new(270, 146)];
        Vector2[] enemies = [new(90, 120), new(130, 105)];

        BattleMagicVisualSpec Make(BattleMagicType type, short xOff = 0, short yOff = 0) =>
            new(100, 10, type, 5, xOff, yOff, 0, 1, 0, 0, 0, 0, 0, 0, 0);

        // Normal (player -> enemy[1], enemy -> player[2])
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.Normal, 4, -6), true, 1, players, enemies))
            .ContainsExactly(new Vector2(134, 99));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.Normal, -3, 5), false, 2, players, enemies))
            .ContainsExactly(new Vector2(267, 151));

        // AttackAll (player: 3 enemy-side anchors, enemy: 3 party-side anchors)
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackAll, 2, -2), true, -1, players, enemies))
            .ContainsExactly(new Vector2(72, 138), new Vector2(102, 108), new Vector2(162, 98));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackAll, 1, 1), false, -1, players, enemies))
            .ContainsExactly(new Vector2(181, 181), new Vector2(235, 171), new Vector2(271, 147));

        // AttackWhole (player: 120,100; enemy: 240,150)
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackWhole, -5, 10), true, -1, players, enemies))
            .ContainsExactly(new Vector2(115, 110));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackWhole, 5, -10), false, -1, players, enemies))
            .ContainsExactly(new Vector2(245, 140));

        // AttackField (both: 160,200)
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackField, 0, -4), true, -1, players, enemies))
            .ContainsExactly(new Vector2(160, 196));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.AttackField, 0, -4), false, -1, players, enemies))
            .ContainsExactly(new Vector2(160, 196));

        // ApplyToPlayer & ApplyToParty
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.ApplyToPlayer, 0, -8), true, 1, players, enemies))
            .ContainsExactly(new Vector2(234, 162));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.ApplyToParty, 2, 0), true, -1, players, enemies))
            .ContainsExactly(new Vector2(182, 180), new Vector2(236, 170), new Vector2(272, 146));

        // Trance & Summon
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.Trance, 0, 0), true, 0, players, enemies))
            .ContainsExactly(new Vector2(180, 180));
        AssertThat(StoryBattleMagicAnchors.Resolve(Make(BattleMagicType.Summon, -10, 5), true, -1, players, enemies))
            .ContainsExactly(new Vector2(230, 170));
    }

    [TestCase(Timeout = 30000)]
    public void PalStoryBattleView_ysort_color_shift_wave_shake_and_frame0_sfx_wire_to_route_c_and_audio()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var checkedVisual = fixture.Load();
        int teamId = checkedVisual.Teams.Keys.First();

        var audioMachine = new AudioStateMachine();
        var audioHost = new PalAudioHost();
        var view = new PalStoryBattleView();
        try
        {
            audioHost.Bind(audioMachine);
            view.AttachAudio(audioMachine);
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100], checkedVisual, teamId, ["P1"]);

            var player = new ClassicBattlePlayer(0, 100, 100, 40, 20, 20);
            var enemy = new ClassicBattleEnemy(7, 2, 90, 15, 10, 12, 1) { ObjectId = 200, MaxHealth = 90 };
            var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), new FixedRandom());
            var idle = new[] { new StoryEnemyIdleState(0, 0) };

            Vector2[] playerPositions = [checkedVisual.Players[0].PlayerPosition];
            Vector2[] enemyPositions = [checkedVisual.Teams[teamId].EnemySlots[0].EnemyPosition];

            // Offensive Normal magic with negative LayerOffset (-30 -> behind enemy), Wave=4, Shake=2, SoundId=77, Speed=5 (100ms/frame)
            var specBehind = new BattleMagicVisualSpec(
                MagicObjectId: 300, MagicNumber: 30, Type: BattleMagicType.Normal, Effect: 3,
                XOffset: 0, YOffset: 0, LayerOffset: -30, SummonEffect: 0, Speed: 5,
                KeepEffect: 0, FireDelay: 0, EffectTimes: 0, Shake: 2, Wave: 4, SoundId: 77);
            var driver = new StoryBattleSpellPresentation(specBehind, true, 0, spriteFrameCount: 2, playerPositions, enemyPositions, startedAtMs: 1000u);

            // Frame 0: SoundId 77 triggers once, WaveLevel == 4, Magic draws BEFORE Enemy due to SortY = enemyY - 30 < enemyY
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: driver.Current, wavePhase: 7);
            audioHost.Sync(0.0);

            var snap0 = view.DrawSnapshot;
            AssertThat(snap0.ActiveSfxId).IsEqual(77);
            AssertThat(snap0.DispatchedSfxIds).ContainsExactly(77);
            AssertThat(audioHost.GetSnapshot().TotalSfxDispatched).IsEqual(1L);
            AssertThat(audioHost.GetSnapshot().RecentSfxEvents[0].SoundId).IsEqual(77);
            AssertThat(snap0.WaveLevel).IsEqual(4);
            AssertThat(snap0.WavePhase).IsEqual(7);
            AssertThat(view.Compositor!.WaveLevel).IsEqual(4);
            AssertThat(view.Compositor.WavePhase).IsEqual(7);
            AssertThat(snap0.ShakeOffsetY).IsEqual(0);

            int magicIdx = Array.FindIndex(snap0.SortedSprites.ToArray(), s => s.Kind == StoryBattleSpriteKind.Magic);
            int enemyIdx = Array.FindIndex(snap0.SortedSprites.ToArray(), s => s.Kind == StoryBattleSpriteKind.Enemy);
            AssertThat(magicIdx).IsGreaterEqual(0);
            AssertThat(enemyIdx).IsGreater(magicIdx); // negative sLayerOffset sorts magic behind enemy

            // Advance 100ms -> frame 1 (no duplicate SFX)
            driver.Advance(1100u);
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: driver.Current);
            AssertThat(view.DrawSnapshot.ActiveSfxId).IsNull();
            AssertThat(view.DrawSnapshot.DispatchedSfxIds.Count).IsEqual(1);

            // Advance 100ms -> shake tail step 2 (ShakeOffsetY != 0)
            driver.Advance(1200u);
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: driver.Current);
            AssertThat(view.DrawSnapshot.ShakeOffsetY).IsNotEqual(0);
            AssertThat(view.Compositor.ShakeOffsetY).IsEqual(view.DrawSnapshot.ShakeOffsetY);

            // Positive LayerOffset (+120 -> in front of both enemy and player)
            var specFront = specBehind with { LayerOffset = 120, SoundId = 0 };
            var driverFront = new StoryBattleSpellPresentation(specFront, true, 0, spriteFrameCount: 1, playerPositions, enemyPositions, startedAtMs: 2000u);
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: driverFront.Current);
            var frontSprites = view.DrawSnapshot.SortedSprites.ToArray();
            int frontMagicIdx = Array.FindIndex(frontSprites, s => s.Kind == StoryBattleSpriteKind.Magic);
            int frontPlayerIdx = Array.FindIndex(frontSprites, s => s.Kind == StoryBattleSpriteKind.Player);
            AssertThat(frontMagicIdx).IsGreater(frontPlayerIdx);

            // Dynamic color shift 0..10 and sBackgroundColorShift via Summon presentation
            var followUp = new BattleMagicVisualSpec(302, 32, BattleMagicType.AttackField, 7, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
            var summonSpec = new BattleMagicVisualSpec(
                MagicObjectId: 301, MagicNumber: 31, Type: BattleMagicType.Summon, Effect: 32,
                XOffset: 0, YOffset: 0, LayerOffset: 0, SummonEffect: 1, Speed: 0,
                KeepEffect: 0, FireDelay: 0, EffectTimes: -4, Shake: 0, Wave: 0, SoundId: 88,
                FollowUpEffectObjectId: 302, FollowUpVisual: followUp);
            var summonDriver = new StoryBattleSpellPresentation(
                summonSpec, true, -1, spriteFrameCount: 3, playerPositions, enemyPositions, startedAtMs: 3000u);

            // Step through 10 brighten frames (1..10)
            uint t = 3000u;
            for (int expectedShift = 1; expectedShift <= 10; expectedShift++)
            {
                view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: summonDriver.Current);
                AssertThat(view.DrawSnapshot.PlayerColorShift).IsEqual(expectedShift);
                t += 40u;
                summonDriver.Advance(t);
            }
            // Now in SummonFadeIn: BackupScreen requested, BackgroundColorShift == -4, FadeStep == 0
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: summonDriver.Current);
            AssertThat(view.DrawSnapshot.BackgroundColorShift).IsEqual(-4);
            AssertThat(view.Compositor.BackgroundColorShift).IsEqual(-4);
            AssertThat(view.Compositor.BackupCount).IsEqual(1);
            AssertThat(view.DrawSnapshot.FadeStep).IsEqual(0);
            AssertThat(view.Compositor.FadeStep).IsEqual(0);
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
            audioHost.Free();
        }
    }

    [TestCase(Timeout = 10000)]
    public void Zero_frame_fire_effect_completes_immediately_without_drawing_magic_sprite()
    {
        // fight.c:2480-2484 / 2642-2646 / 2877-2881: empty fire.mkf chunk (0 frames) skips fire animation immediately.
        var spec = new BattleMagicVisualSpec(
            MagicObjectId: 394, MagicNumber: 100, Type: BattleMagicType.Normal, Effect: 0,
            XOffset: 0, YOffset: 0, LayerOffset: 0, SummonEffect: 0, Speed: 5,
            KeepEffect: 0, FireDelay: 0, EffectTimes: 0, Shake: 0, Wave: 0, SoundId: 0);
        Vector2[] players = [new(200, 160)];
        Vector2[] enemies = [new(100, 120)];
        var driver = new StoryBattleSpellPresentation(spec, true, 0, spriteFrameCount: 0, players, enemies, startedAtMs: 1000u);
        AssertThat(driver.IsCompleted).IsTrue();
        AssertThat(driver.Current.FireEffectId).IsEqual(-1);
    }

    [TestCase(Timeout = 30000)]
    public void PersistentBackgroundBake_bakes_last_frame_when_KeepEffect_0xFFFF_and_wave_lt_9_and_skips_when_wave_ge_9()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var baseVisual = fixture.Load();
        int teamId = baseVisual.Teams.Keys.First();

        // Build synthetic 2x2 FIRE sprite with palette index 99
        var fireSprite = new PalSprite
        {
            SpriteId = 5,
            DecodedByteLength = 16,
            FrameCount = 1,
            Frames =
            [
                new PalFrame
                {
                    Index = 0, SourceOffset = 0, Width = 2, Height = 2,
                    Indices = [99, 99, 99, 99], Alpha = [255, 255, 255, 255],
                }
            ]
        };
        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100], baseVisual, teamId, ["P1"]);
            view.RegisterFireEffectSprite(5, fireSprite);
            var player = new ClassicBattlePlayer(0, 100, 100, 40, 20, 20);
            var enemy = new ClassicBattleEnemy(7, 2, 90, 15, 10, 12, 1) { ObjectId = 200, MaxHealth = 90 };
            var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), new FixedRandom());
            var idle = new[] { new StoryEnemyIdleState(0, 0) };
            Vector2[] playerPositions = [baseVisual.Players[0].PlayerPosition];
            Vector2[] enemyPositions = [baseVisual.Teams[teamId].EnemySlots[0].EnemyPosition];

            // Case 1: wKeepEffect == 0xFFFF with wScreenWave == 9 -> must NOT bake
            var specHighWave = new BattleMagicVisualSpec(
                400, 40, BattleMagicType.AttackWhole, 5, 0, 0, 0, 0, 0,
                KeepEffect: 0xFFFF, FireDelay: 0, EffectTimes: 0, Shake: 0, Wave: 9, SoundId: 0);
            var highWaveDriver = new StoryBattleSpellPresentation(specHighWave, true, -1, 1, playerPositions, enemyPositions, 1000u);
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: highWaveDriver.Current);
            AssertThat(view.PersistentBackgroundBakeCount).IsEqual(0);

            // Case 2: wKeepEffect == 0xFFFF with wScreenWave == 2 (< 9) -> bakes last frame at (120, 100) bottom-center
            var specBake = specHighWave with { Wave = 2 };
            var bakeDriver = new StoryBattleSpellPresentation(specBake, true, -1, 1, playerPositions, enemyPositions, 2000u);
            view.Present(battle.Current, StoryBattlePresentation.Feedback, idle, spellPresentation: bakeDriver.Current);
            AssertThat(view.PersistentBackgroundBakeCount).IsEqual(1);
            AssertThat(view.DrawSnapshot.PersistentBackgroundBakeCount).IsEqual(1);
            // Bottom-center (120, 100) with 2x2 frame -> top-left (119, 98), pixel (119, 98) == 99
            int bakedOffset = 98 * 320 + 119;
            AssertThat((int)view.PersistentBackgroundIndices[bakedOffset]).IsEqual(99);
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }
    }

    [TestCase(Timeout = 30000)]
    public void Opcode_0x0092_MagicCastSegment_drives_17_premagic_5_colorshift_72_fade_and_acknowledges_Core()
    {
        using var fixture = new NativeBattleVisualProfileFixture();
        fixture.AddUiSprite();
        var checkedVisual = fixture.Load();
        int teamId = checkedVisual.Teams.Keys.First();

        // Build minimal battle script invoking 0x0092 (showMagicCastAnimation) with 1-based party slot 1
        var file = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["fileId"] = "cast92",
            ["entries"] = JsonNode.Parse("""[{"id":"run","owner":{"type":"eventObject","id":1},"slot":"wTriggerScript","kind":"trigger","target":"L0001","sourceAddress":1}]""")!,
            ["commands"] = new JsonArray(
                JsonNode.Parse("""{"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}}""")!,
                JsonNode.Parse("""{"label":"L0001","op":"showMagicCastAnimation","playerOperand":1,"next":"L0002","source":{"index":1,"opcode":146,"operands":[1,0,0]}}""")!,
                JsonNode.Parse("""{"label":"L0002","op":"end","mode":"keep","next":null,"source":{"index":2,"opcode":0,"operands":[0,0,0]}}""")!)
        };
        var index = new JsonObject
        {
            ["formatVersion"] = 1,
            ["profile"] = "faithful",
            ["source"] = new JsonObject
            {
                ["archive"] = "SSS.MKF", ["chunk"] = 4, ["byteOrder"] = "little",
                ["instructionCount"] = 3, ["byteLength"] = 24,
                ["sha256"] = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb"
            },
            ["files"] = new JsonArray("cast92")
        };
        var events = TriggerEventCollection.Parse(index.ToJsonString(), new Dictionary<string, string> { ["cast92"] = file.ToJsonString() });
        var lang = new DialogueLanguagePackage("en", [new DialogueMessageBlock(1, 1, [DialogueMessagePart.FromText("OK")])]);

        var player = new ClassicBattlePlayer(0, 100, 100, 40, 20, 20) { MagicSound = 55 };
        var enemy = new ClassicBattleEnemy(7, 2, 90, 15, 10, 12, 1) { ObjectId = 200, MaxHealth = 90 };
        var battle = ClassicBattleSession.CreateWithCombatScripts(new([player], [enemy]), new FixedRandom());

        var scriptSession = new TriggerScriptSession(events, lang, random: new FixedRandom());
        scriptSession.BindBattle(battle);
        scriptSession.StartAtAddress(1, 0);

        // Core must suspend in WaitingForTransition with MagicCastSegment
        AssertThat(scriptSession.Phase).IsEqual(TriggerScriptPhase.WaitingForTransition);
        AssertThat(scriptSession.PendingTransition).IsNotNull();
        AssertThat(scriptSession.PendingTransition!.MagicCastSegment).IsNotNull();
        AssertThat(battle.FightersUpdateCount).IsEqual(0);

        var view = new PalStoryBattleView();
        try
        {
            view.Initialize(fixture.StoryPalette, SyntheticFont.Create(), new Dictionary<int, string>(), [100], checkedVisual, teamId, ["P1"]);
            var idle = new[] { new StoryEnemyIdleState(0, 0) };

            var transition = scriptSession.PendingTransition;
            var driver = new StoryBattleMagicCastDriver(transition.Id, transition.MagicCastSegment!, 1, startedAtMs: 5000u);
            uint now = 5000u;

            // 17 pre-magic frames (40ms each)
            int preMagicFramesSeen = 0;
            bool sawPreMagicSfx = false;
            while (driver.Phase == StoryBattleCastSegmentPhase.PreMagic)
            {
                view.Present(battle.Current, StoryBattlePresentation.HookDialogue, idle, castSegmentPresentation: driver.Current);
                if (view.DrawSnapshot.ActiveSfxId == 55) sawPreMagicSfx = true;
                preMagicFramesSeen++;
                now += 40u;
                driver.Advance(now);
            }
            AssertThat(preMagicFramesSeen).IsEqual(17);
            AssertThat(sawPreMagicSfx).IsTrue();

            // 5 party color shift frames: [0, 2, 4, 6, 8]
            var observedShifts = new List<int>();
            while (driver.Phase == StoryBattleCastSegmentPhase.PartyColorShift)
            {
                view.Present(battle.Current, StoryBattlePresentation.HookDialogue, idle, castSegmentPresentation: driver.Current);
                observedShifts.Add(view.DrawSnapshot.PlayerColorShift);
                AssertThat(view.DrawSnapshot.PlayerFrame).IsEqual(6);
                now += 40u;
                driver.Advance(now);
            }
            AssertThat(observedShifts).ContainsExactly(0, 2, 4, 6, 8);

            // 72 battle fade-in steps at 16ms each (with BackupScreen on step 0)
            int fadeStepsSeen = 0;
            while (driver.Phase == StoryBattleCastSegmentPhase.BattleFadeIn)
            {
                view.Present(battle.Current, StoryBattlePresentation.HookDialogue, idle, castSegmentPresentation: driver.Current);
                fadeStepsSeen++;
                now += 16u;
                driver.Advance(now);
            }
            AssertThat(fadeStepsSeen).IsEqual(72);
            AssertThat(view.Compositor!.BackupCount).IsEqual(1);
            AssertThat(driver.IsCompleted).IsTrue();

            // Present final completed frame -> FadeStep resets to -1
            view.Present(battle.Current, StoryBattlePresentation.HookDialogue, idle, castSegmentPresentation: driver.Current);
            AssertThat(view.Compositor.FadeStep).IsEqual(-1);

            // Acknowledge Core at completion boundary -> FightersUpdateCount increments and script completes!
            AssertThat(scriptSession.AcknowledgeTransition(transition.Id)).IsTrue();
            AssertThat(battle.FightersUpdateCount).IsEqual(1);
            AssertThat(scriptSession.Phase).IsEqual(TriggerScriptPhase.Completed);
        }
        finally
        {
            view.ReleaseTextures();
            view.Free();
        }
    }

    [TestCase(Timeout = 30000)]
    public async Task Live_battle_magic_turn_drives_StoryBattleSpellPresentation_to_completion_in_Main()
    {
        const int coopMagicObjectId = 300;
        const int coopMagicNumber = 30;
        string commandsJson = """
            [
              {"label":"L0000","op":"end","mode":"keep","next":"L0001","source":{"index":0,"opcode":0,"operands":[0,0,0]}},
              {"label":"L0001","op":"setParty","roleId0":1,"roleId1":2,"roleId2":0,"next":"L0002","source":{"index":1,"opcode":117,"operands":[1,2,0]}},
              {"label":"L0002","op":"startBattle","enemyTeamId":1,"lossTarget":null,"isBoss":true,"fleeTarget":null,"next":"L0003","source":{"index":2,"opcode":7,"operands":[1,0,0]}},
              {"label":"L0003","op":"end","mode":"keep","next":null,"source":{"index":3,"opcode":0,"operands":[0,0,0]}}
            ]
            """;

        using var fixture = SyntheticCampaignFixture.Create()
            .WithCommandsJson(commandsJson)
            .WithEventObject1Trigger(1)
            .WithFireEffects(3)
            .WithSfxTracks(77)
            .WithRoles(roles =>
            {
                roles[0].CooperativeMagic = coopMagicObjectId;
                roles[0].AttackStrength = 20;
            })
            .WithEnemies(enemies => enemies[0].Health = 200)
            .WithObjects(objects =>
            {
                objects.Add(new PalCampaignObject
                {
                    ObjectId = coopMagicObjectId,
                    View = "magic",
                    RawWords = [coopMagicNumber, 0, 0, 0, 0, 0, 0],
                });
            })
            .WithMagics(magics =>
            {
                magics.Add(new PalCampaignMagic
                {
                    MagicId = coopMagicNumber,
                    BaseDamage = 25,
                    Elemental = 0,
                    CostMp = 0,
                    Sound = 77,
                    Effect = 3,
                    Type = (int)BattleMagicType.Normal,
                    EffectTimes = 2,
                    Shake = 1,
                    Wave = 3,
                });
            })
            .Build();
        var selection = fixture.CreateConfiguration(language: "en", battleSeed: 1);

        var main = new Main();
        main.Configure(selection);
        bool sawActiveSpell = false;
        int observedSpellWave = 0;
        int observedMagicObjectId = 0;
        void OnUpdated()
        {
            if (main.WorldBattleSpellSnapshot is { IsCompleted: false } spell)
            {
                sawActiveSpell = true;
                observedSpellWave = Math.Max(observedSpellWave, spell.AddedWave);
                observedMagicObjectId = spell.MagicObjectId;
            }
        }
        main.UpdateCompleted += OnUpdated;
        ISceneRunner? runner = null;
        try
        {
            runner = ISceneRunner.Load(main, autoFree: true);
            AssertThat(main.Failure).IsNull();

            // Start the world NPC interaction -> live battle
            await runner.SimulateFrames(2, 20);
            SceneRunnerInput.Send(runner, Key.Enter, pressed: true);
            SceneRunnerInput.Send(runner, Key.Enter, pressed: false);
            uint deadline = unchecked((uint)Time.GetTicksMsec()) + 10000u;
            while (main.WorldBattle is null)
            {
                AssertThat(main.Failure).IsNull();
                AssertThat(unchecked((int)(deadline - (uint)Time.GetTicksMsec()))).IsGreater(0);
                await runner.SimulateFrames(2, 20);
            }
            while (main.WorldBattleMode != StoryBattlePresentation.AttackMenu)
            {
                AssertThat(main.Failure).IsNull();
                AssertThat(unchecked((int)(deadline - (uint)Time.GetTicksMsec()))).IsGreater(0);
                await runner.SimulateFrames(2, 20);
            }
            // Commit cooperative magic turn in the live battle; formal World battle host must instantiate and step StoryBattleSpellPresentation!
            main.WorldBattle.SelectCooperativeMagic(0, 0);
            AssertThat(main.WorldBattle.Current.SelectingPlayerIndex.HasValue).IsFalse();
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(0);

            uint spellDeadline = unchecked((uint)Time.GetTicksMsec()) + 10000u;
            while (main.WorldBattleSpellCompletions < 1)
            {
                AssertThat(main.Failure).IsNull();
                AssertThat(unchecked((int)(spellDeadline - (uint)Time.GetTicksMsec()))).IsGreater(0);
                await runner.SimulateFrames(2, 25);
            }

            AssertThat(sawActiveSpell).IsTrue();
            AssertThat(observedMagicObjectId).IsEqual(coopMagicObjectId);
            AssertThat(observedSpellWave).IsEqual(3);
            AssertThat(main.WorldBattleSpellCompletions).IsEqual(1);
            AssertThat(main.WorldBattleSpellSnapshot).IsNull();
            AssertThat(main.Failure).IsNull();
        }
        finally
        {
            main.UpdateCompleted -= OnUpdated;
            runner?.Dispose();
        }
    }
}
