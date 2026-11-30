using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalBattleVisualProfile : Resource
{
    [Export] public int FormatVersion { get; set; } = -1;
    [Export] public string SourceIdentity { get; set; } = "";
    // #209 unified per-role bindings in party order: party index -> RoleId -> own battle
    // sprite/effect/position. The legacy scalar single-player declaration is removed with the
    // FormatVersion bump; old shared-sprite resources are re-prepared, never dual-loaded.
    [Export] public PalBattleVisualPlayer[] Players { get; set; } = [];
    [Export] public string NumberSpriteUri { get; set; } = "";
    [Export] public string PaletteUri { get; set; } = "";
    [Export] public PalBattleVisualTeam[] Teams { get; set; } = [];
    // #315 M9-10 purely additive spell VFX bindings (empty defaults preserve existing .tres compatibility):
    // DATA.MKF chunk 10 (lpEffectSprite), FIRE.MKF chunk -> PalSprite URI, F.MKF summon chunk
    // (wSummonEffect + 10) -> PalSprite URI, and full MAGIC visual metadata.
    [Export] public string EffectSpriteUri { get; set; } = "";
    [Export] public Godot.Collections.Dictionary<int, string> FireEffectSpriteUris { get; set; } = new();
    [Export] public Godot.Collections.Dictionary<int, string> SummonSpriteUris { get; set; } = new();
    [Export] public PalBattleMagicVisual[] MagicVisuals { get; set; } = [];
    [Export] public Godot.Collections.Dictionary<string, string> ResourceSha256 { get; set; } = new();
}
