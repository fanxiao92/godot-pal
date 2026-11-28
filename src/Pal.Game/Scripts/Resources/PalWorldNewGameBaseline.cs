using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalWorldNewGameBaseline : Resource
{
    [Export] public int FormatVersion { get; set; } = 1;
    [Export] public int SceneId { get; set; } = 1;
    [Export] public bool EnteringScene { get; set; } = true;
    [Export] public int ViewportX { get; set; } = 0;
    [Export] public int ViewportY { get; set; } = 0;
    [Export] public int PartyOffsetX { get; set; } = 160;
    [Export] public int PartyOffsetY { get; set; } = 112;
    [Export] public int Layer { get; set; } = 0;
    [Export] public int PartyDirection { get; set; } = 0;
    [Export] public int Cash { get; set; } = 0;
    [Export] public int MusicId { get; set; } = 0;
    [Export] public int PaletteId { get; set; } = 0;
    [Export] public bool NightPalette { get; set; } = false;
    [Export] public int CollectValue { get; set; } = 0;
    [Export] public int ChaseRange { get; set; } = 1;
    [Export] public int ChaseSpeedChangeCycles { get; set; } = 0;
    [Export] public int BattleMusicId { get; set; } = 0;
    [Export] public int BattleFieldId { get; set; } = 0;
    [Export] public int ScreenWave { get; set; } = 0;
    [Export] public int MaxPartyMemberIndex { get; set; } = 0;
    [Export] public int[] PartyRoleIds { get; set; } = [0];
    [Export] public int FollowerCount { get; set; } = 0;
    [Export] public int[] Followers { get; set; } = System.Array.Empty<int>();
    [Export] public Godot.Collections.Array<PalWorldRoleBaseline> Roles { get; set; } = new();
}
