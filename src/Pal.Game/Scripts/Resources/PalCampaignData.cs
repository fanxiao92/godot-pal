using Godot;
using Godot.Collections;

namespace Pal.Game.Resources;

/// <summary>Independent full-campaign Godot native Resource carrier (M10-A1).
/// Covers all 6 roles (0..5, including role 5 and non-zero initial equipment), level-up exp and magics,
/// stores (including store 0 for 0x0034 alchemy), enemies, enemy teams, magics, battlefields,
/// battle effect indices, enemy formation positions, full object union records, and vocabulary tables.</summary>
[GlobalClass]
public partial class PalCampaignData : Resource
{
    [Export] public int FormatVersion { get; set; }
    [Export] public string Profile { get; set; } = "";
    [Export] public string ObjectVariant { get; set; } = "";
    [Export] public string SourceSha256 { get; set; } = "";
    [Export] public string[] SourceFiles { get; set; } = System.Array.Empty<string>();
    [Export] public string[] SourceHashes { get; set; } = System.Array.Empty<string>();

    [Export] public Godot.Collections.Array<PalCampaignRole> Roles { get; set; } = new();
    [Export] public int[] LevelUpExp { get; set; } = System.Array.Empty<int>();
    [Export] public Godot.Collections.Array<PalCampaignStore> Stores { get; set; } = new();
    [Export] public Godot.Collections.Array<PalCampaignEnemy> Enemies { get; set; } = new();
    [Export] public Godot.Collections.Array<PalCampaignEnemyTeam> EnemyTeams { get; set; } = new();
    [Export] public Godot.Collections.Array<PalCampaignMagic> Magics { get; set; } = new();
    [Export] public Godot.Collections.Array<PalCampaignBattleField> BattleFields { get; set; } = new();
    [Export] public int[] BattleEffectPreMagicIndices { get; set; } = System.Array.Empty<int>();
    [Export] public int[] BattleEffectAttackIndices { get; set; } = System.Array.Empty<int>();
    [Export] public int[] EnemyPosX { get; set; } = System.Array.Empty<int>();
    [Export] public int[] EnemyPosY { get; set; } = System.Array.Empty<int>();
    [Export] public Godot.Collections.Array<PalCampaignObject> Objects { get; set; } = new();

    [Export] public Dictionary<int, string> WordsZhHans { get; set; } = new();
    [Export] public Dictionary<int, string> WordsEn { get; set; } = new();
    [Export] public Dictionary<int, string> WordsDat { get; set; } = new();
    [Export] public Dictionary<int, string> WordsDatRawHex { get; set; } = new();

    internal void ValidateEnemyTeamObjectReferences()
    {
        // Exported teams name OBJECT records, never direct enemy templates with the same number.
        if (Profile != "faithful-campaign" || EnemyTeams is null) return;
        var objectIds = new System.Collections.Generic.HashSet<int>();
        if (Objects is not null)
            foreach (var obj in Objects)
                if (obj is not null) objectIds.Add(obj.ObjectId);

        foreach (var team in EnemyTeams)
        {
            if (team?.Enemies is null) continue;
            for (int slot = 0; slot < team.Enemies.Length; slot++)
            {
                int id = team.Enemies[slot];
                if (id is 0 or 0xFFFF || objectIds.Contains(id)) continue;
                throw new System.IO.InvalidDataException($"Enemy team {team.TeamId} slot {slot} references missing object {id}.");
            }
        }
    }

    public Vector2I GetEnemyPosition(int slot, int maxEnemyIndex)
    {
        int index = slot * 5 + maxEnemyIndex;
        if (slot < 0 || slot >= 5 || maxEnemyIndex < 0 || maxEnemyIndex >= 5
            || index >= EnemyPosX.Length || index >= EnemyPosY.Length)
            return Vector2I.Zero;
        return new Vector2I(EnemyPosX[index], EnemyPosY[index]);
    }

    public int[] GetAlchemyItems() =>
        Stores.Count > 0 && Stores[0] is not null ? Stores[0].Items : System.Array.Empty<int>();

    public string GetWord(int wordId, string language = "zh-Hans")
    {
        if (string.Equals(language, "en", System.StringComparison.OrdinalIgnoreCase))
        {
            if (WordsEn.TryGetValue(wordId, out string? enText)) return enText;
        }
        else if (WordsZhHans.TryGetValue(wordId, out string? zhText))
        {
            return zhText;
        }
        if (WordsDat.TryGetValue(wordId, out string? datText) && datText.Length > 0)
            return datText;
        return "";
    }
}
