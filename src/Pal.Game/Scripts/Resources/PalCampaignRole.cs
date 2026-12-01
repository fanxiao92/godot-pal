using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignRole : Resource
{
    [Export] public int RoleId { get; set; }
    [Export] public int Avatar { get; set; }
    [Export] public int BattleSprite { get; set; }
    [Export] public int SpriteNum { get; set; }
    [Export] public int NameWord { get; set; }
    [Export] public int AttackAll { get; set; }
    [Export] public int Level { get; set; }
    [Export] public int MaxHp { get; set; }
    [Export] public int MaxMp { get; set; }
    [Export] public int Hp { get; set; }
    [Export] public int Mp { get; set; }
    [Export] public int[] Equipment { get; set; } = System.Array.Empty<int>();
    [Export] public int AttackStrength { get; set; }
    [Export] public int MagicStrength { get; set; }
    [Export] public int Defense { get; set; }
    [Export] public int Dexterity { get; set; }
    [Export] public int FleeRate { get; set; }
    [Export] public int PoisonResistance { get; set; }
    [Export] public int[] ElementalResistance { get; set; } = System.Array.Empty<int>();
    [Export] public int CoveredBy { get; set; }
    [Export] public int[] Magics { get; set; } = System.Array.Empty<int>();
    [Export] public int WalkFrames { get; set; }
    [Export] public int CooperativeMagic { get; set; }
    [Export] public int DeathSound { get; set; }
    [Export] public int AttackSound { get; set; }
    [Export] public int WeaponSound { get; set; }
    [Export] public int CriticalSound { get; set; }
    [Export] public int MagicSound { get; set; }
    [Export] public int CoverSound { get; set; }
    [Export] public int DyingSound { get; set; }
    [Export] public int[] LevelUpMagicLevels { get; set; } = System.Array.Empty<int>();
    [Export] public int[] LevelUpMagicIds { get; set; } = System.Array.Empty<int>();
}
