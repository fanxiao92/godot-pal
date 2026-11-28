using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalObjectScriptEntry : Resource
{
    [Export] public string Id { get; set; } = "";
    [Export] public int ObjectId { get; set; } = 0;
    [Export] public string View { get; set; } = "";
    [Export] public string Slot { get; set; } = "";
    [Export] public string Kind { get; set; } = "";
    [Export] public int SourceAddress { get; set; } = 0;
    [Export] public string Target { get; set; } = "";
}
