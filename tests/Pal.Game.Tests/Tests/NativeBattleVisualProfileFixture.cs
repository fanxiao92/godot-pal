using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Battle;
using Pal.Game.Profiles;
using Pal.Game.Resources;
using Pal.Game.Tests.Synthetic;

namespace Pal.Game.Tests;

internal sealed class NativeBattleVisualProfileFixture : IDisposable
{
    public bool Party { get; }
    public string Root { get; }
    public string Uri => Root + "/Visual.tres";
    public PalBattleVisualProfile Profile { get; }
    public PalBattleVisualTeam Team => Profile.Teams[0];
    public PalSprite Player { get; } = Sprite(41, 10);
    // Distinct second member sprite: role1 draws its own frames, never the head's.
    public PalSprite SecondPlayer { get; } = Sprite(42, 10);
    public PalSprite Enemy { get; } = Sprite(97, 3);
    public PalPalette Palette { get; } = SyntheticPalette.CreateResource(0, "day");
    public IReadOnlyList<Color> StoryPalette { get; } = SyntheticPalette.CreateColors(0);
    public PalDialogueIndexedImage Background { get; } = new()
    {
        SourceIdentity = "authored synthetic background",
        Width = 320,
        Height = 200,
        PaletteIndices = new byte[64000],
        Alpha = Enumerable.Repeat((byte)255, 64000).ToArray(),
    };
    public string[] ExpectedPaths { get; }
    public int[] PartyRoleIds { get; }
    public IReadOnlyDictionary<int, IReadOnlyList<ClassicBattleEnemy>> EnemyTeams { get; }
    public int[] RequirementTeamIds { get; } = [18];

    public NativeBattleVisualProfileFixture(bool party = false, bool fiveEnemies = false, bool emptySlots = false)
    {
        Party = party;
        if (emptySlots && fiveEnemies)
            throw new ArgumentException("The empty-slot visual variant is its own three-slot team.", nameof(emptySlots));

        Root = $"res://{SyntheticCampaignFixture.RuntimeCampaignRelativeRoot}/bvf-{Guid.NewGuid():N}";
        Directory.CreateDirectory(ProjectSettings.GlobalizePath(Root));

        PartyRoleIds = party ? [0, 1] : [0];
        var team = new PalBattleVisualTeam { TeamId = 18, BackgroundUri = Root + "/Background.tres" };
        ClassicBattleEnemy MakeEnemy(int id) => new(id, 1, 20, 5, 1, 1, 1);

        IReadOnlyList<ClassicBattleEnemy> coreEnemies;
        if (fiveEnemies)
        {
            // #210 five authored slot positions; resources may be shared, slot identity is not.
            team.EnemySlots =
            [
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(100, 120) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(128, 104) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(156, 88) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(184, 72) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(212, 56) }
            ];
            coreEnemies = Enumerable.Range(0, 5).Select(_ => MakeEnemy(7)).ToArray();
        }
        else if (emptySlots)
        {
            // #141 mixed runtime slots: the numeric empty slot keeps an overlay binding
            // (TargetId 0, authored position, slot order) and declares no sprite or frames.
            team.EnemySlots =
            [
                new PalBattleVisualEnemySlot { TargetId = 0, EnemyPosition = new(72, 136) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(100, 120) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(128, 104) }
            ];
            coreEnemies = [MakeEnemy(0) with { IsEmpty = true }, MakeEnemy(7), MakeEnemy(7)];
        }
        else if (party)
        {
            // Two story enemy slots share enemy definition id 7; positions use distinct authored slots.
            team.EnemySlots =
            [
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(100, 120) },
                new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(128, 104) }
            ];
            coreEnemies = [MakeEnemy(7), MakeEnemy(7)];
        }
        else
        {
            team.EnemySlots = [new PalBattleVisualEnemySlot { TargetId = 7, EnemyPosition = new(100, 120) }];
            coreEnemies = [MakeEnemy(7)];
        }
        EnemyTeams = new Dictionary<int, IReadOnlyList<ClassicBattleEnemy>> { [18] = coreEnemies };

        // Loaded slots keep strict sprite/frame bindings; the #141 empty slot stays declaration-free.
        foreach (var slot in team.EnemySlots.Where(slot => slot.TargetId != 0))
        {
            slot.EnemySpriteUri = Root + "/Enemy.tres";
            slot.IdleFrames = 1; slot.IdleAnimSpeed = 0; slot.MagicFrames = 1;
            slot.AttackFrames = 1; slot.ActWaitFrames = 0;
        }
        Profile = new PalBattleVisualProfile
        {
            FormatVersion = 2,
            SourceIdentity = "literal synthetic visuals; no provenance authentication",
            Players = party
                ? [PlayerEntry(0, Root + "/Player.tres", new(200, 176)), PlayerEntry(1, Root + "/Player2.tres", new(256, 152))]
                : [PlayerEntry(0, Root + "/Player.tres", new(240, 170))],
            PaletteUri = Root + "/BattlePalette.tres",
            Teams = [team]
        };
        ExpectedPaths = (party ? new[] { "Player.tres", "Player2.tres" } : new[] { "Player.tres" })
            .Concat(new[] { "Enemy.tres", "BattlePalette.tres", "Background.tres" }).Select(x => Root + "/" + x).ToArray();
        SaveLeaves();
        RefreshHashes();
        Save();
    }

    public void SaveLeaf(Resource resource, string relativeName) => SaveResource(resource, Root + "/" + relativeName);
    public void Save(Resource resource, string relativeName) => SaveLeaf(resource, relativeName);
    public string Read(string relativeName) => File.ReadAllText(ProjectSettings.GlobalizePath(Root + "/" + relativeName));
    public void Write(string relativeName, string content) => File.WriteAllText(ProjectSettings.GlobalizePath(Root + "/" + relativeName), content);

    public void SaveLeaves()
    {
        SaveLeaf(Player, "Player.tres");
        if (Party) SaveLeaf(SecondPlayer, "Player2.tres");
        SaveLeaf(Enemy, "Enemy.tres");
        SaveLeaf(Palette, "BattlePalette.tres");
        SaveLeaf(Background, "Background.tres");
    }

    public void RefreshHashes()
    {
        Profile.ResourceSha256.Clear();
        foreach (string path in ExpectedPaths) Profile.ResourceSha256.Add(path, Godot.FileAccess.GetSha256(path));
    }

    public void Save() => SaveResource(Profile, Uri);

    public CheckedBattleVisualProfile Load() =>
        NativeBattleVisualProfile.Load(Uri, PartyRoleIds, EnemyTeams, RequirementTeamIds, StoryPalette);

    public void AddUiSprite()
    {
        var sprite = new PalSprite
        {
            SpriteId = 9,
            FrameCount = 71,
            DecodedByteLength = 71 * 2,
            Source = new Godot.Collections.Dictionary { ["archive"] = "synthetic 71-frame UI sprite", ["chunk"] = 9 }
        };
        for (int index = 0; index < 71; index++)
            sprite.Frames.Add(new PalFrame
            {
                Index = index,
                SourceOffset = index * 4,
                Width = 2,
                Height = 1,
                Indices = [(byte)index, 79],
                Alpha = [17, 255]
            });
        SaveLeaf(sprite, "UiSprite.tres");
        Profile.UiSpriteUri = Root + "/UiSprite.tres";
        Profile.ResourceSha256.Add(Profile.UiSpriteUri, Godot.FileAccess.GetSha256(Profile.UiSpriteUri));
        Save();
    }

    public static void SaveResource(Resource resource, string uri)
    {
        string disk = ProjectSettings.GlobalizePath(uri);
        Directory.CreateDirectory(Path.GetDirectoryName(disk)!);
        Error err = ResourceSaver.Save(resource, uri);
        if (err != Error.Ok)
            throw new InvalidOperationException($"Failed to save synthetic test resource '{uri}': {err}");
    }

    private static PalBattleVisualPlayer PlayerEntry(int roleId, string uri, Vector2I position) =>
        new() { RoleId = roleId, PlayerSpriteUri = uri, PlayerPosition = position };

    private static PalSprite Sprite(int id, int count)
    {
        var sprite = new PalSprite
        {
            SpriteId = id,
            FrameCount = count,
            DecodedByteLength = 200,
            Source = new Godot.Collections.Dictionary { ["archive"] = "synthetic indexed frames", ["chunk"] = id }
        };
        for (int i = 0; i < count; i++)
            sprite.Frames.Add(new PalFrame
            {
                Index = i,
                SourceOffset = 2 + i * 4,
                Width = 2,
                Height = 1,
                Indices = [4, 19],
                Alpha = [0, 255]
            });
        return sprite;
    }

    public void Dispose()
    {
        string disk = ProjectSettings.GlobalizePath(Root);
        if (Directory.Exists(disk))
            Directory.Delete(disk, recursive: true);
    }
}
