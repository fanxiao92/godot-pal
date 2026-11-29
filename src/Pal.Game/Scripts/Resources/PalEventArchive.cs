using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalEventArchive : Resource
{
    [Export] public int FormatVersion { get; set; } = 1;
    [Export] public string SourceIdentity { get; set; } = "";
    [Export] public int InstructionCount { get; set; } = 0;
    [Export] public string IndexText { get; set; } = "";
    [Export] public Dictionary<string, string> EventFiles { get; set; } = new();
    [Export] public Godot.Collections.Array<PalObjectScriptEntry> ObjectScripts { get; set; } = new();
    [Export] public Godot.Collections.Array<PalWorldObjectRecord> ObjectRecords { get; set; } = new();
}
