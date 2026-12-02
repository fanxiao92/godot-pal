using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignBattleField : Resource
{
    [Export] public int BattleFieldId { get; set; }
    [Export] public int ScreenWave { get; set; }
    [Export] public int[] MagicEffect { get; set; } = System.Array.Empty<int>();
}
