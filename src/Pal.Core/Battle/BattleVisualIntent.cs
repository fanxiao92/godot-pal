using Pal.Core.Events;
using Pal.Core.State;

namespace Pal.Core.Battle;

public enum BattleVisualIntentKind { Shake, Wave, Backup, Restore, BackupRng, RestoreRng, FadeToRed, Palette }

/// <summary>A deterministic presentation request. Actual pixels, frame uploads and playback
/// time remain outside the battle's numerical execution and event hash.</summary>
public sealed record BattleVisualIntent(BattleVisualIntentKind Kind, int Value = 0, int Parameter = 0,
    ScreenTransitionSpec? ScreenTransition = null, bool NightPalette = false)
{
    internal static BattleVisualIntent? FromCommand(TriggerCommand command, BattlePaletteState palette, bool playingRng) => command.Op switch
    {
        "shakeScreen" => new(BattleVisualIntentKind.Shake, command.Frames, command.Value),
        "waveScreen" => new(BattleVisualIntentKind.Wave, command.Value, command.Amount),
        "backupScreen" => new(BattleVisualIntentKind.Backup),
        "restoreScreen" => new(BattleVisualIntentKind.Restore),
        "setDialog" when command.RngWord != 0 && command.Box != "centerWindow" => new(BattleVisualIntentKind.BackupRng),
        "redraw" when playingRng => new(BattleVisualIntentKind.RestoreRng),
        "fadeToRed" => new(BattleVisualIntentKind.FadeToRed,
            ScreenTransition: ScreenTransitionSpec.FadeToRed(palette.PaletteId, palette.NightPalette)),
        "setPalette" when !palette.NeedToFadeIn => new(BattleVisualIntentKind.Palette, command.Value),
        "useDayPalette" or "useNightPalette" when !palette.NeedToFadeIn => new(BattleVisualIntentKind.Palette,
            palette.PaletteId, NightPalette: command.Op == "useNightPalette"),
        _ => null
    };
}
