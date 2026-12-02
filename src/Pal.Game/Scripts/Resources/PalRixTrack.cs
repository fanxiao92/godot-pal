using Godot;

namespace Pal.Game.Resources;

/// <summary>Native compressed Godot resource storing one validated Softstar RIX OPL2 music track
/// for real-time synthesis via <see cref="Pal.Core.Audio.RixStreamPlayer"/> (ADR-0011).</summary>
[GlobalClass]
public partial class PalRixTrack : Resource
{
    // PAL0006: keep C# defaults at 0 / "" / empty array so Godot serialization always emits explicit keys.
    [Export] public int TrackId { get; set; }
    [Export] public int SampleRate { get; set; }
    [Export] public byte[] RixBytes { get; set; } = System.Array.Empty<byte>();
    [Export] public string SourceArchive { get; set; } = "";
    [Export] public string SourceSha256 { get; set; } = "";
}
