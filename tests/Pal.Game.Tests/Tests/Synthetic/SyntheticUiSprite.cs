using Pal.Game.Battle;
using Pal.Game.Resources;
using Pal.Game.Rendering;

namespace Pal.Game.Tests.Synthetic;

/// <summary>Pure C# copyright-free 71-frame UI sprite sheet (<c>DATA.MKF #9</c> contract)
/// satisfying <see cref="PalBattleHudLayer.ValidateRequiredBattleUiSlices"/> and all formal UI views
/// (<see cref="Pal.Game.UI.PalMenuView"/>, <see cref="Pal.Game.UI.PalShopView"/>,
/// <see cref="Pal.Game.UI.PalConfirmDialogView"/>, <see cref="Pal.Game.Cutscene.PalTitleMenuOverlay"/>).</summary>
public static class SyntheticUiSprite
{
    public const int UiSpriteId = 9;
    public const int CanonicalFrameCount = 71;

    public static PalSprite Create(int frameCount = CanonicalFrameCount)
    {
        var sprite = new PalSprite
        {
            SpriteId = UiSpriteId,
            FrameCount = frameCount,
        };
        int decodedBytes = 0;
        for (int f = 0; f < frameCount; f++)
        {
            (int w, int h) = DimensionsForFrame(f);
            byte colorIndex = (byte)(((f % 200) + 10));
            sprite.Frames.Add(SyntheticIndexedFrame.Create(f, w, h, colorIndex, alpha: 255, sourceOffset: f * 16));
            decodedBytes += w * h;
        }
        sprite.DecodedByteLength = decodedBytes;
        return sprite;
    }

    public static PalUiSpriteSheet CreateSheet(int frameCount = CanonicalFrameCount) =>
        new(Create(frameCount));

    private static (int Width, int Height) DimensionsForFrame(int frameIndex) => frameIndex switch
    {
        <= 8 => (16, 16),          // 0..8: nine-slice submenu/dialog box corners & edges
        18 => (88, 36),            // 18: player battle info box
        >= 19 and <= 39 => (6, 8), // 19..39: battle HUD digits & slash
        >= 40 and <= 43 => (24, 24), // 40..43: battle command icons
        >= 44 and <= 46 => (16, 16), // 44..46: single-line box left/mid/right
        47 => (12, 12),            // 47: level-up arrow
        >= 48 and <= 53 => (32, 32), // 48..53: player battle faces
        >= 66 and <= 69 => (12, 12), // 66..69: target arrows
        _ => (16, 16),
    };
}
