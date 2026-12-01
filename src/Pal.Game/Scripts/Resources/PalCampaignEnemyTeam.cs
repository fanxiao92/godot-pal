using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignEnemyTeam : Resource
{
    [Export] public int TeamId { get; set; }
    [Export] public int[] Enemies { get; set; } = System.Array.Empty<int>();
}
