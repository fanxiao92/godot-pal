using System;
using Godot;

namespace Pal.Game.Resources;

[GlobalClass]
public partial class PalCampaignObject : Resource
{
    [Export] public int ObjectId { get; set; }
    [Export] public string View { get; set; } = "undetermined";
    [Export] public int[] RawWords { get; set; } = System.Array.Empty<int>();

    public int WordAt(int index) =>
        index >= 0 && index < RawWords.Length ? RawWords[index] : 0;

    // Convenience non-exported union accessors (Win95 7-word / DOS 6-word layout, reference/sdlpal/global.h).
    public int ItemBitmap => WordAt(0);
    public int ItemPrice => WordAt(1);
    public int ItemScriptOnUse => WordAt(2);
    public int ItemScriptOnEquip => WordAt(3);
    public int ItemScriptOnThrow => WordAt(4);
    public int ItemScriptDesc => RawWords.Length >= 7 ? WordAt(5) : 0;
    public int ItemFlags => RawWords.Length > 0 ? RawWords[^1] : 0;

    public int MagicNumber => WordAt(0);
    public int MagicScriptOnSuccess => WordAt(2);
    public int MagicScriptOnUse => WordAt(3);
    public int MagicScriptDesc => RawWords.Length >= 7 ? WordAt(4) : 0;
    public int MagicFlags => RawWords.Length > 0 ? RawWords[^1] : 0;

    public int EnemyId => WordAt(0);
    public int EnemyResistanceToSorcery => WordAt(1);
    public int EnemyScriptOnTurnStart => WordAt(2);
    public int EnemyScriptOnBattleEnd => WordAt(3);
    public int EnemyScriptOnReady => WordAt(4);

    public int PlayerScriptOnFriendDeath => WordAt(2);
    public int PlayerScriptOnDying => WordAt(3);

    public int PoisonLevel => WordAt(0);
    public int PoisonColor => WordAt(1);
    public int PoisonPlayerScript => WordAt(2);
    public int PoisonEnemyScript => WordAt(4);
}
