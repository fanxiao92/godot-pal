using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldManifest : Resource
{
    [Export] public int FormatVersion { get; set; } = 1;
    [Export] public string BundleSha256 { get; set; } = "";
    [Export] public string ScenesSelection { get; set; } = "";
    [Export] public int TotalSceneCount { get; set; } = 0;
    [Export] public int[] SelectedSceneIds { get; set; } = System.Array.Empty<int>();
    [Export] public int DefaultPaletteId { get; set; } = 0;
    [Export] public string DefaultLighting { get; set; } = "day";
    [Export] public Godot.Collections.Array<PalWorldSceneRecord> Scenes { get; set; } = new();
    [Export] public Godot.Collections.Array<PalWorldMapRecord> Maps { get; set; } = new();
    [Export] public Dictionary<int, string> SpriteUris { get; set; } = new();
    [Export] public Dictionary<int, string> PaletteUris { get; set; } = new();
    [Export] public Dictionary<int, string> NightPaletteUris { get; set; } = new();
    [Export] public int[] PartyRoleSpriteIds { get; set; } = System.Array.Empty<int>();
    [Export] public int[] PartyRoleWalkFrames { get; set; } = System.Array.Empty<int>();
    [Export] public int[] PartyRoleNameWords { get; set; } = System.Array.Empty<int>();
    [Export] public int[] FollowerSpriteIds { get; set; } = System.Array.Empty<int>();
    [Export] public string GlobalEventObjectsUri { get; set; } = "";
    [Export] public string EventArchiveUri { get; set; } = "";
    [Export] public PalWorldNewGameBaseline NewGameBaseline { get; set; } = null!;
    [Export] public Godot.Collections.Array<Dictionary> ArchiveSources { get; set; } = new();
}
