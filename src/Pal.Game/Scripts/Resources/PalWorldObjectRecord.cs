using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldObjectRecord : Resource
{
    [Export] public int ObjectId { get; set; } = 0;
    [Export] public string View { get; set; } = "";
    [Export] public Dictionary Fields { get; set; } = new();
}
