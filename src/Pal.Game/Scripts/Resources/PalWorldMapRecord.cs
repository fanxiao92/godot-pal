using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldMapRecord : Resource
{
    [Export] public int MapId { get; set; } = 0;
    [Export] public string MapResourceUri { get; set; } = "";
    [Export] public string TilesResourceUri { get; set; } = "";
    [Export] public bool HasPreview { get; set; } = false;
}
