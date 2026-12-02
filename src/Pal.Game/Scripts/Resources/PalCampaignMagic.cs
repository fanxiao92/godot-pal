using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignMagic : Resource
{
    [Export] public int MagicId { get; set; }
    [Export] public int Effect { get; set; }
    [Export] public int Type { get; set; }
    [Export] public int XOffset { get; set; }
    [Export] public int YOffset { get; set; }
    [Export] public int SummonEffect { get; set; }
    [Export] public int LayerOffset { get; set; }
    [Export] public int Speed { get; set; }
    [Export] public int KeepEffect { get; set; }
    [Export] public int FireDelay { get; set; }
    [Export] public int EffectTimes { get; set; }
    [Export] public int Shake { get; set; }
    [Export] public int Wave { get; set; }
    [Export] public int Unknown { get; set; }
    [Export] public int CostMp { get; set; }
    [Export] public int BaseDamage { get; set; }
    [Export] public int Elemental { get; set; }
    [Export] public int Sound { get; set; }
}
