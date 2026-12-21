using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Core.State;
using Xunit;

namespace Pal.Core.Tests;

public sealed class BattleTerminalSoundTests
{
    [Theory]
    [InlineData(ClassicBattlePhase.Won)]
    [InlineData(ClassicBattlePhase.Lost)]
    [InlineData(ClassicBattlePhase.Escaped)]
    public void Releasing_combat_keeps_the_terminal_events_once_without_replaying_attached_audio(ClassicBattlePhase outcome)
    {
        var hidden = new[] { "health", "magic", "attack", "magicPower", "defense", "dexterity", "flee" }
            .ToDictionary(name => name, _ => new BattleExperienceSnapshot(0, 1, 0));
        var role = new BattleRoleSnapshot(1, 1, 100, 100, 20, 20, new(0, 1, 0), hidden,
            new int[6], new int[32], new int[9], 0);
        using var random = new OriginalBattleRandom(1);
        var battle = new ClassicBattleLifecycleSession(role,
            new(1, 100, 100, 45, 0, 100) { FleeRate = 25, DeathSound = 28 },
            new(7, 0, 1, 100, 0, outcome == ClassicBattlePhase.Lost ? 200 : 0, 1)
                { DeathSound = 29, Experience = 100 }, new(Enumerable.Repeat(100, 100).ToArray(), []), random);
        var audio = new AudioStateMachine();
        battle.AttachAudio(audio);
        if (outcome == ClassicBattlePhase.Escaped) battle.SelectFlee(0);
        else battle.SelectAttack(7);
        battle.DrainSfxEvents(); // selection is already consumed
        Assert.True(battle.ResolveNextAction());
        Assert.Equal(outcome, battle.Completion!.Outcome);
        BattleSfxKind[] expected = outcome switch
        {
            ClassicBattlePhase.Won => [BattleSfxKind.PlayerAttack, BattleSfxKind.PlayerWeapon,
                BattleSfxKind.EnemyDeath, BattleSfxKind.EnemiesCleared, BattleSfxKind.LevelUp],
            ClassicBattlePhase.Lost => [BattleSfxKind.EnemyAttack, BattleSfxKind.EnemyAction,
                BattleSfxKind.EnemyCall, BattleSfxKind.PlayerDeath],
            _ => [BattleSfxKind.PlayerEscape]
        };
        Assert.Equal(expected, battle.DrainSfxEvents().Select(e => e.Kind));
        Assert.Empty(battle.DrainSfxEvents());
        int[] playable = outcome switch
        {
            ClassicBattlePhase.Won => [29, 0], ClassicBattlePhase.Lost => [28], _ => [45]
        };
        Assert.Equal(playable, audio.DrainSounds().Select(s => s.SoundId));
    }
}
