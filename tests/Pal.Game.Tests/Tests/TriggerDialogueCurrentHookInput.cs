using System;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core.Battle;
using Pal.Core.Dialogue;
using Pal.Core.Events;
using Pal.Game.Profiles;
using Pal.Game.Resources;

namespace Pal.Game.Tests;

// Test input transport only. Narrow instances are never upgraded into Main inputs.
// All script/numeric constructors and opt-in edits are the existing positive-case literals.
internal sealed class TriggerDialogueCurrentHookInput : IDisposable
{
    internal bool First { get; }
    internal string Mode { get; }
    internal bool Seed => Mode is "absent-seed" or "live-zero";
    internal bool Zero => Mode == "live-zero";
    internal bool Friend => Mode == "friend-death";
    internal bool SecondOrder => Friend || Mode == "second-order-write";
    internal bool RandomBranch => Mode == "random-target";
    internal bool Title => Mode == "title";
    internal bool Future => Title || RandomBranch || SecondOrder || Mode is "future-write" or "warmup";
    internal int Dying => Mode switch
    {
        "live20" => 20, "absent-seed" => First ? 0xA96E : 40, "live-zero" => 0,
        "future-write" or "second-order-write" or "random-target" or "title" or "warmup" or "friend-death" => 24,
        _ => throw new ArgumentOutOfRangeException(nameof(Mode))
    };
    internal int Caller => First ? 28 : 60;
    internal int RootEntry => First ? 0x09C3 : 1;
    internal string FileId => First ? "story" : "shared";
    internal string EntryId => First ? "owner28" : "npc";
    internal int HookMessage => RandomBranch ? 67 : First ? Seed || Future ? 66 : 65 : 65 + (Future ? 1 : 0);
    internal string Prelude => First ? "FIGHT" : "A";
    internal string HookText => RandomBranch ? First ? "Z" : "G" : Seed || Future ? First ? "U" : "E" : First ? "FIGHT" : "B";
    internal string FriendText => First ? "Z" : "F";
    internal string Victory => First ? "WIN" : "B";
    internal NativeStoryProfileFixture? StoryFiles { get; }
    internal NativeBattleProfileFixture? StaticFiles { get; }
    internal SyntheticFirstBattleFixture? FirstFiles { get; }
    internal CheckedStoryProfile? Story { get; }
    internal CheckedFirstMandatoryBattleProfile? FirstProfile { get; }
    internal FirstBattleRealResources? FirstResources => FirstProfile?.Resources;
    internal TriggerEventCollection Events => FirstResources?.Events ?? Story!.Events;
    internal DialogueLanguagePackage Language => FirstResources?.English ?? Story!.Language;
    internal TriggerBattleContent Content => FirstResources?.BattleContent ?? Story!.BattleContent;
    internal PalDialogueFont Font => FirstResources?.Font ?? Story!.Font;
    internal string ProfileUri => FirstFiles?.ProfileUri ?? StoryFiles!.Uri;
    internal string? VisualUri { get; }
    internal uint ConfigurationSeed => Friend ? 759u : First ? RandomBranch ? 367u : 26u : 28u;
    internal OriginalBattleRandom CreateOriginal() => new(ConfigurationSeed);

    internal TriggerDialogueCurrentHookInput(bool first, string mode, bool forMain = false, int? initialFirstName = null)
    {
        First = first; Mode = mode;
        if (initialFirstName.HasValue && (!first || !forMain))
            throw new ArgumentException("Initial author Name is only selected by the first-battle Main transport case.", nameof(initialFirstName));
        _ = Dying;
        if (!first)
        {
            StoryFiles = new NativeStoryProfileFixture(currentHookPositive: true, seedDyingGlyph: Seed,
                futureDyingWrite: Future, secondOrderDyingWrite: SecondOrder, randomDyingBranch: RandomBranch,
                titleDyingGlyph: Title, forceCurrentFriendDeath: Friend);
            if (Zero || Future)
            {
                StoryFiles.Edit("shared.json", "\"value\":20,\"slotIndex\":1", "\"value\":0,\"slotIndex\":1");
                StoryFiles.Edit("shared.json", "\"opcode\":144,\"operands\":[0,20,1]", "\"opcode\":144,\"operands\":[0,0,1]");
                StoryFiles.RefreshHashes(); StoryFiles.SaveProfile();
            }
            // Dedicated Main input only: complete existing host UI capabilities BEFORE strict Load.
            // This never changes a dialogue message, hook address, numeric battle value, or narrow font.
            if (forMain) CompleteMainBindings(StoryFiles);
            Story = NativeStoryProfile.Load(StoryFiles.Uri, "en");
            if (forMain) VisualUri = SaveMainVisual(StoryFiles, Story);
        }
        else
        {
            StaticFiles = new NativeBattleProfileFixture();
            var statics = StaticFiles.Static;
            foreach (var frame in statics.MapScene.Data.Map.Tiles.Frames)
            {
                frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
                frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
            }
            foreach (var sprite in statics.MapScene.Data.Sprites)
                foreach (var frame in sprite.Frames)
                {
                    frame.Indices = Enumerable.Repeat((byte)0, frame.Width * frame.Height).ToArray();
                    frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
                }
            statics.MapScene.Data.Palette = ResourceLoader.Load<PalPalette>(
                "res://Samples/AuthoredBattle/Static/Palette.tres", cacheMode: ResourceLoader.CacheMode.IgnoreDeep)!;
            statics.SavePacked();
            string staticProfile = statics.ResourceRoot + "/Profile.tres";
            NativeProfileFixture.SaveResource(statics.Profile, staticProfile);
            Directory.CreateDirectory(ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes"));
            File.Copy(GameProjectMount.GameSamplePath("Samples/AuthoredBattle/Static/Palette.tres"),
                ProjectSettings.GlobalizePath(statics.ResourceRoot + "/Palettes/Palette.tres"));
            FirstFiles = new SyntheticFirstBattleFixture(statics, statics.ResourceRoot, staticProfile,
                lost: false, currentHookPositive: true, forceCurrentDying: true,
                seedDyingGlyph: Seed, liveZeroDying: Zero, futureDyingWrite: Future,
                secondOrderDyingWrite: SecondOrder, randomDyingBranch: RandomBranch,
                titleDyingGlyph: Title, forceCurrentFriendDeath: Friend, initialFirstName: initialFirstName);
            FirstProfile = NativeFirstMandatoryBattleProfile.Load(FirstFiles.ProfileUri);
            if (FirstResources is null) throw new InvalidOperationException("Missing synthetic real closure.");
        }
    }

    private static void CompleteMainBindings(NativeStoryProfileFixture files)
    {
        // This new Main input binds the fixture's literal all-zero native palette.
        // The narrow resource/display cases retain their original texture-only leaves.
        foreach (var frame in files.Static.MapScene.Data.Map.Tiles.Frames
            .Concat(files.Static.Scene.Sprites.SelectMany(sprite => sprite.Frames)))
        {
            frame.Indices = new byte[frame.Width * frame.Height];
            frame.Alpha = Enumerable.Repeat((byte)255, frame.Width * frame.Height).ToArray();
        }
        files.Static.SavePacked();
        // Depends on the writer's lossless PalBattleRole/NativeBattleRoleAdapter metadata
        // transport patch. The narrow and exact constructors never enter this branch.
        foreach (var role in files.Numeric.Roles)
            role.NameWord = files.Numeric.Players.Single(player => player.RoleId == role.RoleId).NameObjectId;
        files.Save(files.Numeric.Roles[0], "Role.tres");
        files.Save(files.Numeric, "Numeric.tres");
        // WORD ids are the existing battle/menu contract. Text uses existing A, not a new hook glyph.
        foreach (var language in new[] { files.Chinese, files.English })
        {
            foreach (int word in Enumerable.Range(60000, 19).Concat(new[] { 0, 37, 60032, 60033, 60034, 60100, 60101 }))
                language.Words[word] = "A";
        }
        foreach (int codepoint in "0123456789:/ ".Select(character => (int)character).Distinct())
            if (!files.Font.Glyphs.Any(glyph => glyph.Codepoint == codepoint))
                files.Font.Glyphs.Add(new PalDialogueGlyph
                { Codepoint = codepoint, Width = 8, Height = 16, RowBytes = 1, Bitmap = Enumerable.Repeat((byte)0x80, 16).ToArray() });
        files.Save(files.Chinese, "Language.zh-Hans.tres"); files.Save(files.English, "Language.en.tres");
        files.Save(files.Font, "Font.tres"); files.RefreshHashes(); files.SaveProfile();
    }

    private static string SaveMainVisual(NativeStoryProfileFixture files, CheckedStoryProfile story)
    {
        // Same known authored sprite/effect/number leaves as SyntheticFirstBattleFixture.WriteVisual.
        string Leaf(string name) => files.Root + "/Main-" + name + ".tres";
        void Copy(string source, string name) => File.Copy(GameProjectMount.GameSamplePath(source), ProjectSettings.GlobalizePath(Leaf(name)));
        Copy("Samples/AuthoredBattle/Static/Leader.tres", "Player0");
        Copy("Samples/AuthoredBattle/Static/Leader.tres", "Player1");
        Copy("Samples/AuthoredBattle/Visual/Enemy.tres", "Enemy");
        Copy("Samples/AuthoredBattle/Visual/Background.tres", "Background");
        Copy("Samples/AuthoredBattle/Visual/AttackEffect.tres", "AttackEffect");
        Copy("Samples/AuthoredBattle/Visual/Numbers.tres", "Numbers");
        var palette = new PalPalette { Rgb = story.Palette.SelectMany(color => new[]
            { (byte)Math.Round(color.R * 255), (byte)Math.Round(color.G * 255), (byte)Math.Round(color.B * 255) }).ToArray() };
        NativeProfileFixture.SaveResource(palette, Leaf("Palette"));
        var visual = new PalBattleVisualProfile
        {
            FormatVersion = 2, SourceIdentity = "Synthetic current-hook Main host bindings; not retail data.",
            PaletteUri = Leaf("Palette"), NumberSpriteUri = Leaf("Numbers"),
            Players = [new PalBattleVisualPlayer { RoleId = 0, PlayerSpriteUri = Leaf("Player0"), PlayerPosition = new(200, 176),
                           AttackEffectSpriteUri = Leaf("AttackEffect"), AttackEffectIndex = 0 },
                       new PalBattleVisualPlayer { RoleId = 1, PlayerSpriteUri = Leaf("Player1"), PlayerPosition = new(256, 152),
                           AttackEffectSpriteUri = Leaf("AttackEffect"), AttackEffectIndex = 0 }],
            Teams = [new PalBattleVisualTeam { TeamId = 18, BackgroundUri = Leaf("Background"),
                EnemySlots = story.BattleContent.EnemyTeams[18].Select((enemy, slot) => new PalBattleVisualEnemySlot
                { TargetId = enemy.Id, EnemyPosition = new(70 + slot * 70, 130 - slot * 24), EnemySpriteUri = Leaf("Enemy"),
                  IdleFrames = 1, IdleAnimSpeed = 2, MagicFrames = 1, AttackFrames = 1, ActWaitFrames = 1 }).ToArray() }]
        };
        foreach (string uri in new[] { visual.PaletteUri, visual.NumberSpriteUri, Leaf("Player0"), Leaf("Player1"),
                     Leaf("AttackEffect"), Leaf("Enemy"), Leaf("Background") })
            visual.ResourceSha256[uri] = Godot.FileAccess.GetSha256(uri);
        string path = files.Root + "/Main-Visual.tres";
        NativeProfileFixture.SaveResource(visual, path);
        return path;
    }

    public void Dispose() { FirstFiles?.Dispose(); StaticFiles?.Dispose(); StoryFiles?.Dispose(); }
}
