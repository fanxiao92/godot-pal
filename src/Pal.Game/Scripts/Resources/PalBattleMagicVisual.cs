using Godot;
using Pal.Core.Battle;

namespace Pal.Game.Resources;

/// <summary>Native Godot resource storing full DATA.MKF chunk 4 MAGIC visual &amp; timing metadata
/// (M9-10 #315). Purely additive; existing PalBattleVisualProfile .tres files omit MagicVisuals
/// and remain 100% compatible.</summary>
[GlobalClass]
public partial class PalBattleMagicVisual : Resource
{
    [Export] public int MagicObjectId { get; set; } = -1;
    [Export] public int MagicNumber { get; set; } = -1;
    [Export] public int MagicType { get; set; } = 0;
    [Export] public int Effect { get; set; } = 0;
    [Export] public int XOffset { get; set; } = 0;
    [Export] public int YOffset { get; set; } = 0;
    [Export] public int LayerOffset { get; set; } = 0;
    [Export] public int SummonEffect { get; set; } = 0;
    [Export] public int Speed { get; set; } = 0;
    [Export] public int KeepEffect { get; set; } = 0;
    [Export] public int FireDelay { get; set; } = 0;
    [Export] public int EffectTimes { get; set; } = 0;
    [Export] public int Shake { get; set; } = 0;
    [Export] public int Wave { get; set; } = 0;
    [Export] public int SoundId { get; set; } = 0;
    [Export] public int FollowUpEffectObjectId { get; set; } = -1;

    public BattleMagicVisualSpec ToCoreSpec(BattleMagicVisualSpec? followUpVisual = null) =>
        new(
            MagicObjectId: MagicObjectId,
            MagicNumber: MagicNumber,
            Type: (BattleMagicType)MagicType,
            Effect: Effect,
            XOffset: unchecked((short)XOffset),
            YOffset: unchecked((short)YOffset),
            LayerOffset: (BattleMagicType)MagicType == BattleMagicType.Summon ? (short)0 : unchecked((short)LayerOffset),
            SummonEffect: (BattleMagicType)MagicType == BattleMagicType.Summon ? unchecked((ushort)SummonEffect) : 0,
            Speed: unchecked((short)Speed),
            KeepEffect: unchecked((ushort)KeepEffect),
            FireDelay: unchecked((ushort)FireDelay),
            EffectTimes: unchecked((short)EffectTimes),
            Shake: unchecked((ushort)Shake),
            Wave: unchecked((ushort)Wave),
            SoundId: unchecked((short)SoundId),
            FollowUpEffectObjectId: FollowUpEffectObjectId >= 0 ? FollowUpEffectObjectId : null,
            FollowUpVisual: followUpVisual);
}
