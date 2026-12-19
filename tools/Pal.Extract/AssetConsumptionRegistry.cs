using System.Text;
using System.Text.RegularExpressions;

namespace Pal.Extract;

/// <summary>Consumption closure status for a Layer B asset consumption ledger entry (#420 / M14-9).</summary>
public enum AssetConsumptionStatus
{
    Consumed,
    PlaceholderExempt,
    ExcludedByBaseline,
}

/// <summary>Strongly typed Layer B asset consumption registry entry (zero copyrighted text/bytes/paths).</summary>
public sealed record AssetConsumptionEntry(
    string Id,
    string Domain,
    string ArchiveOrCategory,
    string DetailRange,
    AssetConsumptionStatus Status,
    string? SourceAnchorPath,
    string? SourceAnchorSymbol,
    string? TrackingIssue,
    string Rationale);

/// <summary>
/// Single static Layer B consumption registry &amp; copyright-free ledger exporter (#420 / M14-9).
/// Cross-checks 100% bidirectionally against <see cref="Win95AssetBaseline"/> (Layer A truth),
/// verifies every <see cref="AssetConsumptionStatus.Consumed"/> source anchor exists on disk,
/// enforces zero unresolved UI placeholder exemptions across all 7 UI views, and runs inside
/// <c>make check-ledger</c> and <c>make check-arch</c>.
/// </summary>
public static partial class AssetConsumptionRegistry
{
    public const int FormatVersion = 1;

    /// <summary>All 7 formal UI views that must be <see cref="AssetConsumptionStatus.Consumed"/> after U1–U3 closure.</summary>
    public static IReadOnlyList<string> RequiredUiViewIds { get; } =
    [
        "ui.view.title-menu",
        "ui.view.confirm-dialog",
        "ui.view.dialogue-display",
        "ui.view.battle-hud",
        "ui.view.battle-scene",
        "ui.view.exploration-menu",
        "ui.view.shop",
    ];

    public static IReadOnlyList<AssetConsumptionEntry> Entries { get; } = BuildEntries();

    private static IReadOnlyList<AssetConsumptionEntry> BuildEntries()
    {
        var list = new List<AssetConsumptionEntry>();

        // 1. All 98 WIN95 registered raw archives & companion files (100% bidirectional with Win95AssetBaseline)
        foreach (var reg in Win95AssetBaseline.RegisteredRawArchives)
        {
            string id = $"archive.{reg.FileName.ToLowerInvariant()}";
            if (reg.Kind == RawArchiveKind.DosExempt)
            {
                list.Add(new AssetConsumptionEntry(
                    Id: id,
                    Domain: "Archive",
                    ArchiveOrCategory: reg.FileName,
                    DetailRange: "DOS-exempt",
                    Status: AssetConsumptionStatus.ExcludedByBaseline,
                    SourceAnchorPath: "tools/Pal.Extract/Win95AssetBaseline.cs",
                    SourceAnchorSymbol: "RegisteredRawArchives",
                    TrackingIssue: null,
                    Rationale: reg.ExemptReason ?? reg.Role));
                continue;
            }

            (string anchorPath, string anchorSymbol) = ResolveArchiveConsumerAnchor(reg.FileName);
            list.Add(new AssetConsumptionEntry(
                Id: id,
                Domain: "Archive",
                ArchiveOrCategory: reg.FileName,
                DetailRange: reg.Kind.ToString(),
                Status: AssetConsumptionStatus.Consumed,
                SourceAnchorPath: anchorPath,
                SourceAnchorSymbol: anchorSymbol,
                TrackingIssue: null,
                Rationale: reg.Role));
        }

        // 2. Fine-grained slice ranges: gpSpriteUI (DATA.MKF #9, frames 0..70)
        list.AddRange(
        [
            new("slice.ui.box-style0", "UiSlice", "DATA.MKF#9", "0..8", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "BoxStyle0Start", null, "Classic nine-slice panel style 0"),
            new("slice.ui.box-style1", "UiSlice", "DATA.MKF#9", "9..17", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "BoxStyle1Start", null, "Classic nine-slice list panel style 1"),
            new("slice.ui.battle-info-box", "UiSlice", "DATA.MKF#9", "18", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs", "SpritePlayerInfoBox", null, "Battle party status info box"),
            new("slice.ui.digits-yellow", "UiSlice", "DATA.MKF#9", "19..28", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "YellowDigitsStart", null, "Yellow HUD/menu/shop/save digits 0..9"),
            new("slice.ui.digits-blue", "UiSlice", "DATA.MKF#9", "29..38", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "BlueDigitsStart", null, "Blue status HP/MP maximum digits 0..9"),
            new("slice.ui.slash", "UiSlice", "DATA.MKF#9", "39", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs", "SpriteSlash", null, "HP/MP/EXP fraction slash"),
            new("slice.ui.battle-icons", "UiSlice", "DATA.MKF#9", "40..43", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs", "SpriteBattleIconAttack", null, "Battle 4-quadrant command icons"),
            new("slice.ui.single-line-box", "UiSlice", "DATA.MKF#9", "44..46", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "SingleLineLeft", null, "Single-line box left/mid/right"),
            new("slice.ui.level-up-arrow", "UiSlice", "DATA.MKF#9", "47", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "LevelUpArrow", null, "Battle settlement level-up/boost arrow"),
            new("slice.ui.battle-faces", "UiSlice", "DATA.MKF#9", "48..53", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs", "SpritePlayerFaceFirst", null, "Battle party portraits with mono_color_index tint"),
            new("slice.ui.digits-cyan", "UiSlice", "DATA.MKF#9", "56..65", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "CyanDigitsStart", null, "Cyan next-level experience, inventory, equipment and magic digits 0..9"),
            new("slice.ui.target-arrows-and-cursors", "UiSlice", "DATA.MKF#9", "66..69", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "BattleTargetArrowStart", null, "Battle overhead target arrows & menu cursors 67/69"),
            new("slice.ui.item-preview-box", "UiSlice", "DATA.MKF#9", "70", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Rendering/PalUiSpriteSheet.cs", "ItemPreviewBox", null, "Item/shop BALL preview frame"),
        ]);

        // 3. DATA.MKF #10 (battle effects including confused friendly-fire 9..11) & #12 (dialogue prompt 0..2)
        list.AddRange(
        [
            new("slice.battle-fx.confused-hit", "BattleEffect", "DATA.MKF#10", "9..11", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs", "ConfusedHitEffect", null, "Enemy confused friendly-fire strike overlay"),
            new("slice.dialogue.prompts", "DialoguePrompt", "DATA.MKF#12", "0..2", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs", "PalDialogueDisplay", null, "Dialogue wait/prompt cursor frames"),
        ]);

        // 4. Hardcoded global asset families (FBP / PAT / BGM / SFX / RNG / MGO)
        list.AddRange(
        [
            new("hardcoded.fbp.ui-0-1-2", "HardcodedGlobal", "FBP.MKF", "0,1,2", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/UI/PalMenuView.cs", "ActiveFullscreenFbpId", null, "Status(0), Equip(1), MainMenu(2) fullscreen FBP"),
            new("hardcoded.fbp.cutscene", "HardcodedGlobal", "FBP.MKF", "3..4,59..77", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedFbpIds", null, "Title splash and ending fullscreen FBPs"),
            new("hardcoded.pat", "HardcodedGlobal", "PAT.MKF", "0,1,3,4,5,8", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedPaletteIds", null, "Engine-hardcoded intro and ending palettes"),
            new("hardcoded.bgm", "HardcodedGlobal", "MUS.MKF", "2,3,4,5,9,17,25,26", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedBgmIds", null, "Engine-hardcoded victory/title/ending BGMs"),
            new("hardcoded.sfx", "HardcodedGlobal", "SOUNDS.MKF", "0,28,29,45,47,78,86", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedSfxIds", null, "Engine-hardcoded battle/UI/transition SFXs"),
            new("hardcoded.rng", "HardcodedGlobal", "RNG.MKF", "6,10,11", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedRngIds", null, "Trademark splash and ending RNG movies"),
            new("hardcoded.mgo", "HardcodedGlobal", "MGO.MKF", "71,73,571,572,635", AssetConsumptionStatus.Consumed,
                "tools/Pal.Extract/Win95AssetBaseline.cs", "HardcodedMgoIds", null, "Title logo/crane and ending MGO sprites"),
        ]);

        // 5. All 7 formal UI views (post U1–U3 closure: 100% Consumed, zero PlaceholderExempt)
        list.AddRange(
        [
            new("ui.view.title-menu", "UiView", "U1", "TitleMainMenu+LoadSlots", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Cutscene/PalTitleMenuOverlay.cs", "PalTitleMenuOverlay", null, "Route C title overlay with 44..46 slots, 19..28 digits, 0xF9..0xFE blink"),
            new("ui.view.confirm-dialog", "UiView", "U1", "ConfirmNoYes", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/UI/PalConfirmDialogView.cs", "PalConfirmDialogView", null, "Route C side-by-side 44..46 confirm boxes with 6px shadow"),
            new("ui.view.dialogue-display", "UiView", "U1", "Upper+Lower+Center+CenterWindow", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Dialogue/PalDialogueDisplay.cs", "PalDialogueDisplay", null, "Route C RG8 dialogue with 44..46 centerWindow and lower right portrait"),
            new("ui.view.battle-hud", "UiView", "U2", "Command+Status+Submenu+Feedback+Settlement", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalBattleHudRenderer.cs", "PalBattleHudLayer", null, "Route C battle HUD with 0..8, 44..46, 47, mono_color_index tint, fail-closed"),
            new("ui.view.battle-scene", "UiView", "U2", "Battlefield+Arrows+Numbers+Summon+Wave", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/Battle/PalStoryBattleView.cs", "PalStoryBattleView", null, "Route C battle view with 66..69 overhead arrows, RG8 numbers, wave, summon"),
            new("ui.view.exploration-menu", "UiView", "U3", "Main+Status+Equip+Items+Magic+System", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/UI/PalMenuView.cs", "PalMenuView", null, "Route C exploration menu with FBP 0/1, ScriptDesc, zero fallback font"),
            new("ui.view.shop", "UiView", "U3", "Buy+Sell+Preview70+Confirm", AssetConsumptionStatus.Consumed,
                "src/Pal.Game/Scripts/UI/PalShopView.cs", "PalShopView", null, "Route C shop view with 9..17 list, 69 cursor, 44..46 boxes, 70 preview"),
        ]);

        return list;
    }

    private static (string Path, string Symbol) ResolveArchiveConsumerAnchor(string fileName) =>
        fileName.ToUpperInvariant() switch
        {
            "DATA.MKF" => ("tools/Pal.Extract/Win95AssetBaseline.cs", "DataArchive"),
            "SSS.MKF" => ("tools/Pal.Extract/Win95AssetBaseline.cs", "SssArchive"),
            "PAT.MKF" => ("tools/Pal.Extract/Win95AssetBaseline.cs", "PatArchive"),
            "RNG.MKF" => ("tools/Pal.Extract/Win95AssetBaseline.cs", "RngArchive"),
            _ => ("tools/Pal.Extract/Win95AssetBaseline.cs", fileName),
        };

    private static readonly string[] ForbiddenConsumedAnchorSegments = ["Legacy", "Samples", "Editor"];

    /// <summary>Validates bidirectional alignment with <see cref="Win95AssetBaseline"/>, source anchor
    /// existence on disk, forbidden anchor path segments, tracking-issue requirements for exemptions, and zero unresolved UI view exemptions.</summary>
    public static IReadOnlyList<string> Validate(string repoRoot, IReadOnlyList<AssetConsumptionEntry>? entries = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(repoRoot);
        var active = entries ?? Entries;
        var errors = new List<string>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);

        // 1. Per-entry invariants
        foreach (var e in active)
        {
            if (!seenIds.Add(e.Id))
                errors.Add($"Duplicate consumption registry entry id: {e.Id}");

            if (e.Status == AssetConsumptionStatus.Consumed)
            {
                if (string.IsNullOrWhiteSpace(e.SourceAnchorPath) || string.IsNullOrWhiteSpace(e.SourceAnchorSymbol))
                {
                    errors.Add($"Consumed entry '{e.Id}' must declare both SourceAnchorPath and SourceAnchorSymbol.");
                }
                else
                {
                    string[] segments = e.SourceAnchorPath.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
                    string? forbiddenSeg = null;
                    for (int i = 0; i < segments.Length - 1; i++)
                    {
                        foreach (string forbidden in ForbiddenConsumedAnchorSegments)
                        {
                            if (string.Equals(segments[i], forbidden, StringComparison.OrdinalIgnoreCase))
                            {
                                forbiddenSeg = forbidden;
                                break;
                            }
                        }
                        if (forbiddenSeg is not null) break;
                    }

                    if (forbiddenSeg is not null)
                    {
                        errors.Add($"Consumed entry '{e.Id}' uses forbidden anchor path under '{forbiddenSeg}/': {e.SourceAnchorPath}");
                    }
                    else
                    {
                        string fullPath = Path.Combine(repoRoot, e.SourceAnchorPath.Replace('/', Path.DirectorySeparatorChar));
                        if (!File.Exists(fullPath))
                        {
                            errors.Add($"Consumed entry '{e.Id}' anchor file does not exist: {e.SourceAnchorPath}");
                        }
                        else
                        {
                            string content = File.ReadAllText(fullPath);
                            if (!content.Contains(e.SourceAnchorSymbol, StringComparison.Ordinal))
                                errors.Add($"Consumed entry '{e.Id}' anchor symbol '{e.SourceAnchorSymbol}' not found in {e.SourceAnchorPath}");
                        }
                    }
                }
            }
            else if (e.Status == AssetConsumptionStatus.PlaceholderExempt)
            {
                if (string.IsNullOrWhiteSpace(e.TrackingIssue) || !IssueRefRegex().IsMatch(e.TrackingIssue))
                    errors.Add($"PlaceholderExempt entry '{e.Id}' must reference a tracking issue (#123).");
            }
        }

        // 2. 100% bidirectional alignment with Win95AssetBaseline.RegisteredRawArchives
        var baselineNames = Win95AssetBaseline.RegisteredRawArchives
            .Select(r => r.FileName)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var archiveEntries = active
            .Where(e => string.Equals(e.Domain, "Archive", StringComparison.Ordinal))
            .Select(e => e.ArchiveOrCategory)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (string b in baselineNames)
        {
            if (!archiveEntries.Contains(b))
                errors.Add($"Win95AssetBaseline archive '{b}' is missing from AssetConsumptionRegistry.");
        }
        foreach (string a in archiveEntries)
        {
            if (!baselineNames.Contains(a))
                errors.Add($"AssetConsumptionRegistry archive '{a}' is not registered in Win95AssetBaseline.");
        }

        // 3. All 7 UI views must be Consumed with zero PlaceholderExempt
        foreach (string viewId in RequiredUiViewIds)
        {
            var match = active.FirstOrDefault(e => string.Equals(e.Id, viewId, StringComparison.Ordinal));
            if (match is null)
                errors.Add($"Required UI view '{viewId}' is missing from AssetConsumptionRegistry.");
            else if (match.Status != AssetConsumptionStatus.Consumed)
                errors.Add($"Required UI view '{viewId}' must be Consumed after U1-U3 closure (actual: {match.Status}).");
        }

        return errors;
    }

    /// <summary>Renders a deterministic LF copyright-free Markdown asset consumption ledger.</summary>
    public static string RenderMarkdown(IReadOnlyList<AssetConsumptionEntry>? entries = null)
    {
        var active = entries ?? Entries;
        int consumed = active.Count(e => e.Status == AssetConsumptionStatus.Consumed);
        int exempt = active.Count(e => e.Status == AssetConsumptionStatus.PlaceholderExempt);
        int excluded = active.Count(e => e.Status == AssetConsumptionStatus.ExcludedByBaseline);

        var sb = new StringBuilder();
        sb.Append("# Asset Consumption Ledger (Generated)\n\n");
        sb.Append($"- FormatVersion: `{FormatVersion}`\n");
        sb.Append($"- Total entries: `{active.Count}` (Consumed: `{consumed}`, PlaceholderExempt: `{exempt}`, ExcludedByBaseline: `{excluded}`)\n");
        sb.Append("- Copyright policy: zero retail strings, zero raw bytes, zero machine-local paths.\n\n");
        sb.Append("| ID | Domain | Archive / Category | Range | Status | Anchor | Tracking |\n");
        sb.Append("|---|---|---|---|---|---|---|\n");
        foreach (var e in active)
        {
            string anchor = string.IsNullOrWhiteSpace(e.SourceAnchorPath) ? "-" : $"`{e.SourceAnchorPath}` (`{e.SourceAnchorSymbol}`)";
            string tracking = string.IsNullOrWhiteSpace(e.TrackingIssue) ? "-" : e.TrackingIssue;
            sb.Append($"| `{e.Id}` | {e.Domain} | `{e.ArchiveOrCategory}` | `{e.DetailRange}` | `{e.Status}` | {anchor} | {tracking} |\n");
        }
        return sb.ToString();
    }

    [GeneratedRegex(@"^#\d+$", RegexOptions.CultureInvariant)]
    private static partial Regex IssueRefRegex();
}
