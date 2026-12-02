using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignEnemy : Resource
{
    [Export] public int EnemyId { get; set; }
    [Export] public int IdleFrames { get; set; }
    [Export] public int MagicFrames { get; set; }
    [Export] public int AttackFrames { get; set; }
    [Export] public int IdleAnimSpeed { get; set; }
    [Export] public int ActWaitFrames { get; set; }
    [Export] public int YPosOffset { get; set; }
    [Export] public int AttackSound { get; set; }
    [Export] public int ActionSound { get; set; }
    [Export] public int MagicSound { get; set; }
    [Export] public int DeathSound { get; set; }
    [Export] public int CallSound { get; set; }
    [Export] public int Health { get; set; }
    [Export] public int Exp { get; set; }
    [Export] public int Cash { get; set; }
    [Export] public int Level { get; set; }
    [Export] public int MagicId { get; set; }
    [Export] public int MagicRate { get; set; }
    [Export] public int AttackEquivItemId { get; set; }
    [Export] public int AttackEquivItemRate { get; set; }
    [Export] public int StealItemId { get; set; }
    [Export] public int StealItemCount { get; set; }
    [Export] public int AttackStrength { get; set; }
    [Export] public int MagicStrength { get; set; }
    [Export] public int Defense { get; set; }
    [Export] public int Dexterity { get; set; }
    [Export] public int FleeRate { get; set; }
    [Export] public int PoisonResistance { get; set; }
    [Export] public int[] ElementalResistance { get; set; } = System.Array.Empty<int>();
    [Export] public int PhysicalResistance { get; set; }
    [Export] public int DualMove { get; set; }
    [Export] public int CollectValue { get; set; }
}
