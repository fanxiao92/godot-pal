using Godot;

namespace Pal.Game.Resources;

/// <summary>Native Godot metadata record for one prepared BGM or SFX binary AudioStreamWav (.res) track.</summary>
[GlobalClass]
public partial class PalAudioTrackRecord : Resource
{
    [Export] public int TrackId { get; set; }
    [Export] public string StreamUri { get; set; } = "";
    [Export] public int SampleRate { get; set; }
    [Export] public int SampleCount { get; set; }
    [Export] public bool LoopEnabled { get; set; }
    [Export] public int LoopBeginSample { get; set; }
    [Export] public int LoopEndSample { get; set; }
    [Export] public string SourceArchive { get; set; } = "";
    [Export] public string SourceSha256 { get; set; } = "";
    [Export] public string WavSha256 { get; set; } = "";
    [Export] public string Format { get; set; } = "";
}
