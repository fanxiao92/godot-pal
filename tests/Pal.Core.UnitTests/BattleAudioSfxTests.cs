using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.Menu;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class BattleAudioSfxTests
{
    private sealed class FixedBattleRandom(params int[] ints) : IBattleRandom
    {
        private int index;
        public int NextInclusive(int from, int to)
        {
            if (from == to) return from;
            int raw = index < ints.Length ? ints[index++] : from;
            return Math.Clamp(raw, from, to);
        }
        public float NextInclusive(float from, float to) => from;
    }

    private static ClassicBattlePlayer MakePlayer(int roleId = 0, int hp = 100, int maxHp = 100,
        int attack = 80, int defense = 20, int dex = 50, int flee = 100, int? coveredBy = null) =>
        new(roleId, hp, maxHp, attack, defense, dex)
        {
            FleeRate = flee,
            CoveredByRoleId = coveredBy,
            AttackSound = 101,
            CriticalSound = 102,
            WeaponSound = 103,
            MagicSound = 104,
            CoverSound = 105,
            DyingSound = 106,
            DeathSound = 107
        };

    private static ClassicBattleEnemy MakeEnemy(int id = 1, int hp = 20, int attack = 30, int defense = 5, int dex = 10, int exp = 100) =>
        new(id, Level: 1, Hp: hp, Attack: attack, Defense: defense, Dexterity: dex, PhysicalResistance: 0)
        {
            ObjectId = id,
            Experience = exp,
            Cash = 50,
            AttackSound = 201,
            ActionSound = 202,
            MagicSound = 203,
            DeathSound = 204,
            CallSound = 205
        };

    [Fact]
    public void Player_attack_critical_weapon_enemy_death_and_cleared_emit_expected_sfx()
    {
        // 2-player party so CancelSelection can revert player 0 before round commits.
        var rng = new FixedBattleRandom(5, 0, 0, 0, 1);
        var player0 = MakePlayer(roleId: 0, attack: 120, dex: 80);
        var player1 = MakePlayer(roleId: 1, attack: 80, dex: 10);
        var enemy = MakeEnemy(id: 10, hp: 10, defense: 0, dex: 1);
        var session = new ClassicBattleSession(new([player0, player1], [enemy]), rng);
        var audio = new AudioStateMachine();
        session.AttachAudio(audio);

        session.NotifyMenuMove();
        session.NotifyPlayerReady(0);
        session.SelectAttack(0, 0);
        Assert.True(session.CancelSelection());
        session.SelectAttack(0, 0);
        session.SelectDefend(1);

        Assert.True(session.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Won, session.Current.Phase);

        var sfx = session.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MenuMove);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.BattleUiReady && e.SoundId == 78);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MenuConfirm);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MenuCancel);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.PlayerCritical && e.SoundId == 102);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.PlayerWeapon && e.SoundId == 103);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemyDeath && e.SoundId == 204);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemiesCleared && e.SoundId == 0);

        // Attached AudioStateMachine also received the battle SFX events.
        var audioEvents = audio.DrainSounds();
        Assert.Contains(audioEvents, e => e.SoundId == 78 && e.Source == AudioSoundSource.Battle);
        Assert.Contains(audioEvents, e => e.SoundId == 102 && e.Source == AudioSoundSource.Battle);
        Assert.Contains(audioEvents, e => e.SoundId == 103 && e.Source == AudioSoundSource.Battle);
        Assert.Contains(audioEvents, e => e.SoundId == 204 && e.Source == AudioSoundSource.Battle);
    }

    [Fact]
    public void Normal_attack_defend_enemy_hit_cover_evade_dying_and_death_emit_expected_sfx()
    {
        // Enemy faster than player; enemy attacks player 0 who is dying (10/100) and covered by player 1.
        // BuildQueue uses float draws; int draws are: target (0 = p0), evade (12 >= 10 -> covered!), then p1 attack additive (1) + crit (3 != 0).
        var coverRng = new FixedBattleRandom(0, 12, 1, 3);
        var p0 = MakePlayer(roleId: 0, hp: 10, maxHp: 100, dex: 1, coveredBy: 1);
        var p1 = MakePlayer(roleId: 1, hp: 100, maxHp: 100, dex: 1) with { CoverSound = 155 };
        var enemy = MakeEnemy(id: 11, hp: 500, attack: 60, dex: 80);
        var coverSession = new ClassicBattleSession(new([p0, p1], [enemy]), coverRng);

        coverSession.SelectDefend(0);
        coverSession.SelectAttack(1, 0);
        Assert.True(coverSession.ResolveNextAction()); // Enemy acts first

        var coverSfx = coverSession.DrainSfxEvents();
        Assert.Contains(coverSfx, e => e.Kind == BattleSfxKind.EnemyAttack && e.SoundId == 201);
        Assert.Contains(coverSfx, e => e.Kind == BattleSfxKind.EnemyAction && e.SoundId == 202);
        Assert.Contains(coverSfx, e => e.Kind == BattleSfxKind.PlayerCover && e.SoundId == 155);

        // Next action: p0 defends (PlayerDefend), p1 normal attacks (non-crit: roll 3 != 0).
        Assert.True(coverSession.ResolveNextAction());
        Assert.True(coverSession.ResolveNextAction());
        var followSfx = coverSession.DrainSfxEvents();
        Assert.Contains(followSfx, e => e.Kind == BattleSfxKind.PlayerDefend && e.SoundId == 105);
        Assert.Contains(followSfx, e => e.Kind == BattleSfxKind.PlayerAttack && e.SoundId == 101);

        // Plain evade (auto-defend) when healthy player evades enemy strike (1 player -> target draw skipped; evade = 12).
        var evadeRng = new FixedBattleRandom(12);
        var healthy = MakePlayer(roleId: 0, hp: 100, maxHp: 100, dex: 1);
        var evadeSession = new ClassicBattleSession(new([healthy], [enemy]), evadeRng);
        evadeSession.SelectAttack(0, 0);
        Assert.True(evadeSession.ResolveNextAction());
        var evadeSfx = evadeSession.DrainSfxEvents();
        Assert.Contains(evadeSfx, e => e.Kind == BattleSfxKind.PlayerAutoDefend && e.SoundId == 105);

        // Lethal enemy hit emits EnemyCall + PlayerDeath.
        var lethalRng = new FixedBattleRandom(0, 5, 0, 0, 0, 0, 1);
        var fragile = MakePlayer(roleId: 0, hp: 5, maxHp: 100, defense: 0, dex: 1);
        var lethalSession = new ClassicBattleSession(new([fragile], [enemy]), lethalRng);
        lethalSession.SelectAttack(0, 0);
        Assert.True(lethalSession.ResolveNextAction());
        var lethalSfx = lethalSession.DrainSfxEvents();
        Assert.Contains(lethalSfx, e => e.Kind == BattleSfxKind.EnemyCall && e.SoundId == 205);
        Assert.Contains(lethalSfx, e => e.Kind == BattleSfxKind.PlayerDeath && e.SoundId == 107);

        // Non-lethal hit dropping below dying threshold (hp < min(100, MaxHp/5)) emits PlayerDying.
        var dyingRng = new FixedBattleRandom(0);
        var nearDying = MakePlayer(roleId: 0, hp: 40, maxHp: 200, defense: 120, dex: 1);
        var weakEnemy = MakeEnemy(id: 12, hp: 100, attack: 10, dex: 80) with { DualMove = 1 };
        var dyingSession = ClassicBattleSession.CreateWithCombatScripts(new([nearDying], [weakEnemy]), dyingRng);
        dyingSession.SelectAttack(0, 0);
        Assert.True(dyingSession.ResolveNextAction());
        Assert.Equal(39, dyingSession.Current.PlayerHp);
        var dyingSfx = dyingSession.DrainSfxEvents();
        Assert.Equal(106, Assert.Single(dyingSfx, e => e.Kind == BattleSfxKind.PlayerDying).SoundId);
        Assert.True(dyingSession.ResolveNextAction());
        Assert.Equal(38, dyingSession.Current.PlayerHp);
        Assert.DoesNotContain(dyingSession.DrainSfxEvents(), e => e.Kind == BattleSfxKind.PlayerDying);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void Only_story_auto_battle_suppresses_dying_and_friend_death_hooks(bool story, bool lethal)
    {
        var target = MakePlayer(hp: lethal ? 1 : 20, defense: 120, dex: 1, coveredBy: 1) with { DyingScript = 11 };
        var coverer = MakePlayer(roleId: 1, dex: 1) with { FriendDeathScript = 12 };
        var session = new ClassicBattleSession(new([target, coverer], [MakeEnemy(attack: 10, dex: 80)]), new FixedBattleRandom());
        if (story) session.EnableAutoBattle();
        else session.SelectAutoBattle();

        Assert.True(session.ResolveNextAction());
        Assert.Equal(lethal ? 0 : 19, session.Current.PlayerHp);
        ClassicBattleRoleHook? expected = story ? null : lethal
            ? new(ClassicBattleHookKind.FriendDeath, 1, 1, 12)
            : new(ClassicBattleHookKind.Dying, 0, 0, 11);
        Assert.Equal(expected, session.Current.PendingRoleHook);
        var sounds = session.DrainSfxEvents();
        Assert.Equal(!story && !lethal, sounds.Any(e => e.Kind == BattleSfxKind.PlayerDying));
        Assert.Equal(lethal, sounds.Any(e => e.Kind == BattleSfxKind.PlayerDeath));
    }

    [Theory]
    [InlineData(null, false, true)]
    [InlineData(BattleStatus.Sleep, false, false)]
    [InlineData(BattleStatus.Confused, false, false)]
    [InlineData(null, true, false)]
    public void Enemy_spell_crossing_the_dying_line_respects_status_and_story_auto_battle(
        BattleStatus? status, bool story, bool expectVoice)
    {
        var target = MakePlayer(hp: 20, defense: 120, dex: 1);
        var enemy = MakeEnemy(hp: 100, dex: 80) with { MagicId = 60, MagicRate = 10 };
        var battle = new ClassicBattleSession(new([target], [enemy]), new FixedBattleRandom(0, 1));
        battle.BindMagicContext(null, new BattleMagicTable([new(60, 2)]));
        if (story) battle.EnableAutoBattle();
        else battle.SelectAutoBattle();
        if (status is { } effect) Assert.True(battle.TrySetPlayerStatus(0, (int)effect, 2));

        Assert.True(battle.ResolveNextAction());
        Assert.Equal(60, battle.Current.LastAction?.MagicObjectId);
        Assert.Equal(18, battle.Current.PlayerHp);
        var voices = battle.DrainSfxEvents().Where(e => e.Kind == BattleSfxKind.PlayerDying);
        if (expectVoice) Assert.Equal(new BattleSfxEvent(BattleSfxKind.PlayerDying, 106, 0, 0), Assert.Single(voices));
        else Assert.Empty(voices);
    }

    [Fact]
    public void Escape_summon_transform_magic_coop_gather_and_poison_emit_expected_sfx()
    {
        // Player escape -> sound 45.
        var fleeRng = new FixedBattleRandom(5, 0, 0);
        var fleeSession = new ClassicBattleSession(new([MakePlayer(flee: 200, dex: 80)], [MakeEnemy(dex: 1)]), fleeRng);
        fleeSession.SelectFlee(0);
        Assert.True(fleeSession.ResolveNextAction());
        Assert.Equal(ClassicBattlePhase.Escaped, fleeSession.Current.Phase);
        Assert.Contains(fleeSession.DrainSfxEvents(), e => e.Kind == BattleSfxKind.PlayerEscape && e.SoundId == 45);

        // Enemy summon (212), transform (47), enemy escape (45), magic/coop (28), gather (29), poison.
        var enemy = MakeEnemy(id: 15, hp: 100);
        var emptySlot = new ClassicBattleEnemy(0, 0, 0, 0, 0, 0, 0) { IsEmpty = true };
        var session = new ClassicBattleSession(new([MakePlayer()], [enemy, emptySlot]), new FixedBattleRandom(0));
        var templates = new BattleEnemyTemplateTable([enemy, MakeEnemy(id: 16, hp: 120)]);
        var magicTable = new BattleMagicTable([new BattleMagicRecord(5, baseDamage: 30, soundId: 88)]);

        Assert.True(session.TrySummonEnemy(0, 15, 1, enemyTemplates: templates));
        Assert.True(session.TryTransformEnemy(0, 16, enemyTemplates: templates));
        session.ApplyPoisonToEnemy(scope: 0, callerSlot: 0, poisonId: 3);
        session.NotifyPlayerMagicCast(0, magicSoundId: 88);
        session.NotifyCooperativeMagic(0, magicSoundId: 89);
        session.NotifyEnemyMagicCast(0, magicSoundId: 90);
        session.NotifyGatherPower(0);
        session.SimulateMagic(0, magicObjectId: 5, baseDamage: 10, magicTable: magicTable);
        session.EnemyEscape();

        var sfx = session.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemySummon && e.SoundId == 212);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemyTransform && e.SoundId == 47);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.PoisonTick);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.PlayerMagicCast && e.SoundId == 104);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.MagicEffect && e.SoundId == 88);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.CooperativeMagic && e.SoundId == 28);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemyMagicCast && e.SoundId == 203);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.GatherPower && e.SoundId == 29);
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.EnemyEscape && e.SoundId == 45);
    }

    [Fact]
    public void Lifecycle_victory_emits_level_up_sfx_and_drives_battle_bgm_state_machine()
    {
        var role = new BattleRoleSnapshot(
            0, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal)
            {
                ["health"] = new(0, 1, 0),
                ["magic"] = new(0, 1, 0),
                ["attack"] = new(0, 1, 0),
                ["magicPower"] = new(0, 1, 0),
                ["defense"] = new(0, 1, 0),
                ["dexterity"] = new(0, 1, 0),
                ["flee"] = new(0, 1, 0),
            },
            [0, 0, 0, 0, 0, 0],
            new int[32],
            [0, 0, 0, 0, 0, 0, 0, 0, 0],
            0);

        int[] levelExp = Enumerable.Range(0, 100).Select(i => Math.Max(1, i * 50)).ToArray();
        var growth = new ClassicBattleGrowthData(levelExp, []);
        var player = MakePlayer(roleId: 0, attack: 120, dex: 80);
        var enemy = MakeEnemy(id: 20, hp: 10, defense: 0, dex: 1, exp: 120);

        var audio = new AudioStateMachine();
        audio.ApplySetMusic(15, 0);
        audio.ApplySetBattleMusic(33);

        var lifecycle = new ClassicBattleLifecycleSession(role, player, enemy, growth, new FixedBattleRandom(5, 0, 0, 1));
        lifecycle.AttachAudio(audio);
        Assert.Equal(33, audio.MusicId); // Battle BGM started.

        lifecycle.SelectAttack(0, 0);
        Assert.True(lifecycle.ResolveNextAction());

        Assert.Equal(ClassicBattlePhase.Won, lifecycle.Current.Combat.Phase);
        Assert.Equal(AudioStateMachine.NormalBattleWinMusicId, audio.MusicId);
        Assert.False(audio.Loop);

        var sfx = lifecycle.DrainSfxEvents();
        Assert.Contains(sfx, e => e.Kind == BattleSfxKind.LevelUp);

        lifecycle.NotifyBattleExited();
        audio.Advance(1.0);
        Assert.Equal(15, audio.MusicId); // World BGM restored.
    }

    [Fact]
    public void Exploration_menu_stays_silent_per_original()
    {
        var role = new BattleRoleSnapshot(
            0, 1, 100, 100, 50, 50,
            new BattleExperienceSnapshot(0, 1, 0),
            new Dictionary<string, BattleExperienceSnapshot>(StringComparer.Ordinal),
            [0, 0, 0, 0, 0, 0],
            [],
            [0, 0, 0, 0, 0, 0, 0, 0, 0],
            0);
        var roles = new RoleLiveState([role]);
        var growth = new Dictionary<int, ClassicBattleGrowthData>
        {
            [0] = new(Enumerable.Range(0, 100).Select(i => i * 50).ToArray(), [])
        };
        var equipment = BattleEquipmentState.Initialize(
            [
                [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0],
                [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0], [0, 0, 0, 0, 0, 0],
            ],
            new Dictionary<int, BattleEquipmentObject>());
        var words = new Dictionary<int, string>
        {
            [ExplorationMenuSession.HpWord] = "生命",
            [ExplorationMenuSession.ExperienceWord] = "经验",
            [ExplorationMenuSession.StatusEntryWord] = "状态",
            [ExplorationMenuSession.LevelWord] = "等级",
            [ExplorationMenuSession.MpWord] = "法力",
            [ExplorationMenuSession.AttackPowerWord] = "攻击力",
            [ExplorationMenuSession.MagicPowerWord] = "灵力",
            [ExplorationMenuSession.DefenseWord] = "防御",
            [ExplorationMenuSession.DexterityWord] = "身法",
            [ExplorationMenuSession.FleeRateWord] = "吉运",
            [60100] = "大侠",
        };
        var menu = new ExplorationMenuSession(
            [new ExplorationMenuEntry(ExplorationMenuPage.Status, ExplorationMenuSession.StatusEntryWord)],
            [new ExplorationMenuMember(0, 60100, false, 40, 6, 20, 100, 3)],
            roles,
            equipment,
            growth,
            words);

        menu.Open();
        menu.Press(ExplorationMenuKey.Down);
        menu.Press(ExplorationMenuKey.Cancel);

        // ExplorationMenuSession has no audio/SFX emission API or side effects by design.
        Assert.Equal(ExplorationMenuMode.Closed, menu.Mode);
    }
}
