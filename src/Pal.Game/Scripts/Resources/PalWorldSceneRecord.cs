using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldSceneRecord : Resource
{
    [Export] public int SceneId { get; set; } = 0;
    [Export] public int MapId { get; set; } = 0;
    [Export] public int WScriptOnEnter { get; set; } = 0;
    [Export] public int WScriptOnTeleport { get; set; } = 0;
    [Export] public int WEventObjectIndex { get; set; } = 0;
    [Export] public int NextEventObjectIndex { get; set; } = 0;
    [Export] public bool Selected { get; set; } = false;
    [Export] public int[] SpriteIds { get; set; } = System.Array.Empty<int>();
    [Export] public string SceneResourceUri { get; set; } = "";
}
