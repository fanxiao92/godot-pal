using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldRoleBaseline : Resource
{
    [Export] public int RoleId { get; set; } = 0;
    [Export] public int Avatar { get; set; } = 0;
    [Export] public int BattleSprite { get; set; } = 0;
    [Export] public int SpriteNum { get; set; } = 0;
    [Export] public int NameWord { get; set; } = 0;
    [Export] public int AttackAll { get; set; } = 0;
    [Export] public int Level { get; set; } = 0;
    [Export] public int MaxHp { get; set; } = 0;
    [Export] public int MaxMp { get; set; } = 0;
    [Export] public int Hp { get; set; } = 0;
    [Export] public int Mp { get; set; } = 0;
    [Export] public int[] Equipment { get; set; } = System.Array.Empty<int>();
    [Export] public int AttackStrength { get; set; } = 0;
    [Export] public int MagicStrength { get; set; } = 0;
    [Export] public int Defense { get; set; } = 0;
    [Export] public int Dexterity { get; set; } = 0;
    [Export] public int FleeRate { get; set; } = 0;
    [Export] public int PoisonResistance { get; set; } = 0;
    [Export] public int[] ElementalResistance { get; set; } = System.Array.Empty<int>();
    [Export] public int CoveredBy { get; set; } = 0;
    [Export] public int[] Magic { get; set; } = System.Array.Empty<int>();
    [Export] public int WalkFrames { get; set; } = 0;
    [Export] public int CooperativeMagic { get; set; } = 0;
}
