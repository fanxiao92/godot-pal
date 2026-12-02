using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignStore : Resource
{
    [Export] public int StoreId { get; set; }
    [Export] public int[] Items { get; set; } = System.Array.Empty<int>();
}
