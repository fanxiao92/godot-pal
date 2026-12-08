using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalBattleRole : Resource
{
    [Export] public int RoleId { get; set; }
    [Export] public int Level { get; set; }
    [Export] public int Hp { get; set; }
    [Export] public int MaxHp { get; set; }
    [Export] public int Mp { get; set; }
    [Export] public int MaxMp { get; set; }
    [Export] public PalBattleExperience? PrimaryExperience { get; set; }
    [Export] public PalBattleHiddenExperience? HiddenExperience { get; set; }
    [Export] public int[] Equipment { get; set; } = [];
    [Export] public int[] Magics { get; set; } = [];
    [Export] public int[] Statuses { get; set; } = [];
    [Export] public int CoveredByRoleId { get; set; }
    [Export] public int Attack { get; set; }
    [Export] public int MagicPower { get; set; }
    [Export] public int Defense { get; set; }
    [Export] public int Dexterity { get; set; }
    [Export] public int FleeRate { get; set; }
    [Export] public bool PanelDeclared { get; set; }
    [Export] public int Avatar { get; set; }
    [Export] public int BattleSprite { get; set; }
    [Export] public int SpriteNum { get; set; }
    [Export] public int NameWord { get; set; }
    [Export] public int AttackAll { get; set; }
    [Export] public int PoisonResistance { get; set; }
    [Export] public int[] ElementalResistance { get; set; } = new int[5];
    [Export] public int WalkFrames { get; set; }
    [Export] public int CooperativeMagic { get; set; }
}
