using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

/// <summary>Independent native audio manifest resource (PalAudioManifest.tres).
/// Completely separate from PalWorldManifest; maps BGM and SFX IDs to binary AudioStreamWav (.res) URIs.</summary>
[GlobalClass]
public partial class PalAudioManifest : Resource
{
    [Export] public int FormatVersion { get; set; } = 1;
    [Export] public string BundleSha256 { get; set; } = "";
    [Export] public Godot.Collections.Array<PalAudioTrackRecord> BgmTracks { get; set; } = new();
    [Export] public Godot.Collections.Array<PalAudioTrackRecord> SfxTracks { get; set; } = new();
    [Export] public Dictionary<int, string> BgmStreamUris { get; set; } = new();
    [Export] public Dictionary<int, string> SfxStreamUris { get; set; } = new();
    [Export] public int[] EmptyBgmIds { get; set; } = System.Array.Empty<int>();
    [Export] public int[] EmptySfxIds { get; set; } = System.Array.Empty<int>();
    [Export] public Godot.Collections.Array<Dictionary> ArchiveSources { get; set; } = new();
}
