using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

/// <summary>Independent native cutscene manifest resource (PalCutsceneManifest.tres).
/// Completely separate from PalWorldManifest; maps RNG movies, FBP 8-bit indexed images,
/// and MGO cutscene/title/ending sprites to binary native (.res) URIs (M9-9 #314).</summary>
[GlobalClass]
public partial class PalCutsceneManifest : Resource
{
    [Export] public int FormatVersion { get; set; } = 1;
    [Export] public string BundleSha256 { get; set; } = "";
    [Export] public Dictionary<int, string> RngMovieUris { get; set; } = new();
    [Export] public Dictionary<int, int> RngFrameCounts { get; set; } = new();
    [Export] public Dictionary<int, string> FbpImageUris { get; set; } = new();
    [Export] public Dictionary<int, string> MgoSpriteUris { get; set; } = new();
    [Export] public Dictionary<int, int> MgoFrameCounts { get; set; } = new();
    [Export] public int[] EmptyRngIds { get; set; } = System.Array.Empty<int>();
    [Export] public int[] EmptyFbpIds { get; set; } = System.Array.Empty<int>();
    [Export] public int[] EmptyMgoIds { get; set; } = System.Array.Empty<int>();
    [Export] public Godot.Collections.Array<Dictionary> ArchiveSources { get; set; } = new();
}
