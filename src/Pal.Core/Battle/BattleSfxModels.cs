namespace Pal.Core.Battle;

/// <summary>Implicit battle sound-effect trigger categories projected from original battle.c / fight.c / uibattle.c / script.c.</summary>
public enum BattleSfxKind
{
    BattleUiReady,
    MenuMove,
    MenuConfirm,
    MenuCancel,
    PlayerAttack,
    PlayerCritical,
    PlayerWeapon,
    PlayerDefend,
    PlayerCover,
    PlayerAutoDefend,
    PlayerDying,
    PlayerDeath,
    PlayerMagicCast,
    CooperativeMagic,
    GatherPower,
    MagicEffect,
    PlayerEscape,
    EnemyEscape,
    EnemyAttack,
    EnemyAction,
    EnemyCall,
    EnemyMagicCast,
    EnemyDeath,
    EnemySummon,
    EnemyTransform,
    EnemiesCleared,
    PoisonTick,
    LevelUp
}

/// <summary>One implicit battle SFX event projected by ClassicBattleSession or ClassicBattleLifecycleSession.</summary>
public sealed record BattleSfxEvent(
    BattleSfxKind Kind,
    int SoundId,
    int ActorIndex = -1,
    int TargetIndex = -1);

/// <summary>Canonical fixed sound IDs from original battle.c / fight.c / uibattle.c / script.c.</summary>
public static class BattleSfxIds
{
    /// <summary>fight.c:1122 all enemies cleared.</summary>
    public const int EnemiesCleared = 0;
    /// <summary>fight.c:2300 cooperative magic cast.</summary>
    public const int CooperativeMagic = 28;
    /// <summary>fight.c:3875 gather / throw power.</summary>
    public const int GatherPower = 29;
    /// <summary>battle.c:1397,1459 enemy or player escape.</summary>
    public const int Escape = 45;
    /// <summary>script.c:2982 0x009F enemyTransform.</summary>
    public const int EnemyTransform = 47;
    /// <summary>uibattle.c:618 player ready chime.</summary>
    public const int BattleUiReady = 78;
    /// <summary>script.c:2939 0x009E enemySummon.</summary>
    public const int EnemySummon = 212;
}
