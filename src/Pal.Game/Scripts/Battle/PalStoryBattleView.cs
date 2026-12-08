using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Godot;
using Pal.Core;
using Pal.Core.Audio;
using Pal.Core.Battle;
using Pal.Game.Profiles;
using Pal.Game.Rendering;
using Pal.Game.Resources;

namespace Pal.Game.Battle;

public enum StoryBattlePresentation { AttackMenu, TargetMenu, Resolving, Feedback, HookDialogue, Settlement, MagicMenu, ItemMenu, AllyTargetMenu, RoundBoundary }

public enum StoryBattleSpriteKind { Enemy, Player, Summon, Magic, PreMagic, AttackEffect, ConfusedHitEffect }

/// <summary>One Y-sorted battle sprite entry emitted in DrawSnapshot (battle.c:434-501).</summary>
public readonly record struct StoryBattleSpriteDrawEntry(
    StoryBattleSpriteKind Kind,
    int SlotOrIndex,
    int Frame,
    Vector2 Position,
    short LayerOffset,
    int SortY,
    int ColorShift);

/// <summary>Indexed native art and authored WORD labels. Main alone advances combat and presentation.</summary>
public partial class PalStoryBattleView : Node2D
{
    // Modern demo WORD convention, not retail SDL IDs (SDL attack selection uses an icon).
    public const int AttackWord = 60000, TargetWord = 60001, MissWord = 60002, CriticalWord = 60003, HpWord = 60004, BoostWord = 60005;
    // #50 settlement labels (battle.c 1019-1032/1130/1314: exp/cash box, level-up, learned magic).
    public const int ExpWord = 60006, CashWord = 60007, LevelUpWord = 60008, LearnedMagicWord = 60009;
    // #51 failed escape label (fight.c 4168 BATTLE_LABEL_ESCAPEFAIL); authored WORD, not retail SDL id 31.
    public const int EscapeFailWord = 60010;

    private const int LogicalWidth = PalOffscreenCompositor.LogicalWidth;
    private const int LogicalHeight = PalOffscreenCompositor.LogicalHeight;

    private IReadOnlyList<Color> battlePalette = Array.Empty<Color>();
    private PalDialogueFont? battleFont;
    private Dictionary<int, PalDialogueGlyph>? battleFontGlyphCache;
    private IReadOnlyDictionary<int, string> battleWords = new Dictionary<int, string>();
    private int[] battlePlayerMaxHps = [];
    private string[] battlePlayerNames = [];
    private BattleHudCommand? activeHudCommand;
    private CheckedBattleVisualProfile visual = null!;
    private CheckedBattleVisualTeam team = null!;
    private readonly List<ImageTexture> owned = new();
    // Instance-local observation runs only after this view owns the native texture.
    public Action<int?, ImageTexture>? TextureOwned { get; init; }
    public int TextureReferenceCount => owned.Count + frames.Count + effects.Count + indexedNumberTextures.Count;
    public int LegacyRgbaTextureCount => (background is not null ? 1 : 0) + frames.Count + effects.Count;
    public int IndexedTextureCount => (indexedBackground is not null ? 1 : 0)
        + indexedPlayerFrames.Count + indexedEnemyFrames.Count + indexedAttackEffects.Count
        + indexedPreMagicEffects.Count + indexedFireEffects.Count + indexedSummonFrames.Count
        + indexedConfusedHitEffects.Count + indexedNumberTextures.Count
        + (uiSpriteSheet?.CachedSliceCount ?? 0);
    private readonly Dictionary<(bool Player, int Slot, int Frame, int Shift), ImageTexture> frames = new();
    private ImageTexture? background;

    // Route C 8-bit indexed LUT & offscreen wave/shake/fade compositor (#309/#315).
    private PalOffscreenCompositor? compositor;
    private bool ownsCompositor;
    private AudioStateMachine? audioStateMachine;
    private byte[] battleBackgroundIndices = [];
    private byte[] battleBackgroundAlpha = [];
    private ImageTexture? indexedBackground;
    private readonly PalRg8FrameBuffer backgroundRg8Buffer = new();
    private readonly Dictionary<(int Member, int Frame), ImageTexture> indexedPlayerFrames = new();
    private readonly Dictionary<(int Slot, int Frame), ImageTexture> indexedEnemyFrames = new();
    private readonly Dictionary<(int Member, int Frame), ImageTexture> indexedAttackEffects = new();
    private readonly Dictionary<(int Member, int Frame), ImageTexture> indexedPreMagicEffects = new();
    private readonly Dictionary<(int EffectId, int Frame), ImageTexture> indexedFireEffects = new();
    private readonly Dictionary<int, PalSprite> runtimeFireSprites = new();
    private readonly Dictionary<(int ChunkIndex, int Frame), ImageTexture> indexedSummonFrames = new();
    private readonly Dictionary<int, ImageTexture> indexedConfusedHitEffects = new();
    private readonly List<int> dispatchedSfxIds = new();

    private ClassicBattleView combat = null!;
    private StoryBattlePresentation mode;
    private int highlightedSlot;
    private int highlightedAlly;
    public string? CommandMenuLabel { get; private set; }
    private StoryPlayerAttackSnapshot? playerPresentation;
    private StoryPlayerFleeSnapshot? fleePresentation;
    private IReadOnlyList<StoryPlayerFleeSnapshot>? escapePresentation;
    private StoryBattleSpellSnapshot? spellPresentation;
    private StoryBattleCastSegmentSnapshot? castSegmentPresentation;
    private StoryEnemyFriendlyFireSnapshot? enemyFriendlyFirePresentation;
    private int activeBaseScreenWave;
    private int activeWavePhase;
    private int[] idleFrames = [];
    private int[] idleCounters = [];
    private readonly Dictionary<(int Member, int Frame), ImageTexture> effects = new();
    private readonly Dictionary<(StoryNumberColor Color, int Digit), ImageTexture> indexedNumberTextures = new();
    private PalUiSpriteSheet? uiSpriteSheet;
    private PalBattleHudLayer? hudLayer;
    private int targetArrowTick;
    public bool HasNativeUiSprites => uiSpriteSheet is not null
        && uiSpriteSheet.HasFrame(PalBattleHudLayer.SpritePlayerInfoBox)
        && uiSpriteSheet.HasFrame(PalBattleHudLayer.SpriteBattleIconAttack);
    public PalBattleHudLayer? HudLayer => hudLayer;

    public PalOffscreenCompositor? Compositor => compositor;
    public event Action<int>? SfxRequested;
    public int PersistentBackgroundBakeCount { get; private set; }
    public ReadOnlySpan<byte> PersistentBackgroundIndices => battleBackgroundIndices;
    public IReadOnlyList<int> DispatchedSfxIds => dispatchedSfxIds;
    public StoryEnemyAttackSnapshot? EnemyPresentation { get; private set; }
    public int DisplayedPlayerHp => DrawSnapshot.DisplayedPlayerHp;
    public int DisplayedEnemyHp => DrawSnapshot.DisplayedEnemyHp;
    public bool ResultVisible => DrawSnapshot.ResultVisible;

    public void AttachCompositor(PalOffscreenCompositor externalCompositor)
    {
        ArgumentNullException.ThrowIfNull(externalCompositor);
        compositor = externalCompositor;
        ownsCompositor = false;
    }

    public void AttachAudio(AudioStateMachine? audio)
    {
        audioStateMachine = audio;
    }

    /// <summary>Registers a FIRE.MKF native PalSprite for Route C rendering and persistent background baking.</summary>
    public void RegisterFireEffectSprite(int effectId, PalSprite sprite)
    {
        ArgumentNullException.ThrowIfNull(sprite);
        runtimeFireSprites[effectId] = sprite;
        if (indexedFireEffects.Keys.Any(key => key.EffectId == effectId)) return;
        foreach (var frame in sprite.Frames)
            indexedFireEffects[(effectId, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
    }

    /// <summary>Registers an F.MKF summon PalSprite (chunkIndex = wSummonEffect + 10) for Route C rendering.</summary>
    public void RegisterSummonSprite(int chunkIndex, PalSprite sprite)
    {
        ArgumentNullException.ThrowIfNull(sprite);
        if (indexedSummonFrames.Keys.Any(key => key.ChunkIndex == chunkIndex)) return;
        foreach (var frame in sprite.Frames)
            indexedSummonFrames[(chunkIndex, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
    }

    internal static void ValidateUi(CheckedStoryProfile story)
    {
        foreach (int id in new[] { AttackWord, TargetWord, MissWord, CriticalWord, HpWord, BoostWord,
            ExpWord, CashWord, LevelUpWord, LearnedMagicWord, EscapeFailWord })
        {
            if (!story.SelectedWords.TryGetValue(id, out string? text) || string.IsNullOrWhiteSpace(text))
                throw new InvalidDataException($"Story battle UI requires nonempty WORD {id}.");
            ValidateText(story.Font, text);
        }
        ValidateText(story.Font, "0123456789:/ ");
    }

    private static void ValidateText(PalDialogueFont font, string text)
    {
        foreach (var rune in text.EnumerateRunes()) if (rune.Value != ' ') _ = font.GetGlyph(rune.Value).IsSet(0, 0);
    }

    public void Initialize(CheckedStoryProfile story, CheckedBattleVisualProfile visual, int enemyTeamId)
    {
        ArgumentNullException.ThrowIfNull(story);
        string[] playerNames = story.BattleContent.Players.Select((p, idx) =>
            p.NameObjectId is int nameId && story.SelectedWords.TryGetValue(nameId, out string? n) && !string.IsNullOrWhiteSpace(n)
                ? n : $"P{idx + 1}").ToArray();
        Initialize(
            story.Palette,
            story.Font,
            story.SelectedWords,
            story.BattleContent.Players.Select(p => p.MaxHp).ToArray(),
            visual,
            enemyTeamId,
            playerNames);
    }

    public void Initialize(
        IReadOnlyList<Color> palette,
        PalDialogueFont? font,
        IReadOnlyDictionary<int, string> words,
        int[] playerMaxHps,
        CheckedBattleVisualProfile visual,
        int enemyTeamId,
        IReadOnlyList<string>? playerNames = null,
        bool requireNativeUiSprites = false)
    {
        ArgumentNullException.ThrowIfNull(palette);
        ArgumentNullException.ThrowIfNull(words);
        ArgumentNullException.ThrowIfNull(playerMaxHps);
        ArgumentNullException.ThrowIfNull(visual);
        battlePalette = palette;
        battleFont = font;
        battleFontGlyphCache = BuildGlyphCache(font);
        battleWords = words;
        battlePlayerMaxHps = playerMaxHps;
        battlePlayerNames = playerNames?.ToArray() ?? [];
        this.visual = visual;
        team = visual.Teams[enemyTeamId];

        // Route C (PalOffscreenCompositor) renders battle background, actors, and attack FX from RG8
        // indexed textures. Skip redundant legacy RGBA8 sprite/background construction when Route C
        // is active (external compositor attached or no legacy TextureOwned observer is installed).
        if (compositor is null && TextureOwned is not null)
        {
            BuildLegacyRgbaTextures();
        }

        // All battle floating numbers and UI slices are indexed RG8 rendered via shared 256x1 LUT.
        foreach (var (color, group) in new[] { (StoryNumberColor.Yellow, visual.YellowNumberFrames),
            (StoryNumberColor.Blue, visual.BlueNumberFrames), (StoryNumberColor.Cyan, visual.CyanNumberFrames) })
            for (int digit = 0; digit < group.Count; digit++)
            {
                var frame = group[digit];
                indexedNumberTextures[(color, digit)] = PalIndexedTextureFactory.CreateRg8FromIndices(
                    frame.Width, frame.Height, frame.Indices, frame.Alpha);
            }

        if (visual.NumberSprite is not null)
        {
            uiSpriteSheet = new PalUiSpriteSheet(visual.NumberSprite);
            if (requireNativeUiSprites)
                PalBattleHudLayer.ValidateRequiredBattleUiSlices(uiSpriteSheet);
        }
        else if (requireNativeUiSprites)
        {
            throw new InvalidDataException("Battle HUD requires native gpSpriteUI (DATA.MKF chunk 9) slices; synthetic fallback is forbidden.");
        }

        InitializeRouteCResources();
        ZIndex = 100; TextureFilter = TextureFilterEnum.Nearest;
    }

    private void BuildLegacyRgbaTextures()
    {
        background = Texture(team.Background.Width, team.Background.Height, team.Background.PaletteIndices, team.Background.Alpha);
        // Each member owns a texture set keyed by party position; shared sprites stay distinct bindings.
        for (int member = 0; member < visual.Players.Count; member++)
            foreach (var frame in visual.Players[member].PlayerSprite.Frames)
            {
                frames.Add((true, member, frame.Index, 0), Texture(frame.Width, frame.Height, frame.Indices, frame.Alpha));
                if (frame.Index == 4)
                    frames.Add((true, member, frame.Index, 6), Texture(frame.Width, frame.Height, frame.Indices, frame.Alpha, 6));
            }
        for (int slot = 0; slot < team.EnemySlots.Count; slot++)
        {
            // #141: a numeric-empty runtime slot owns no sprite, frames or textures; it keeps its
            // slot position/identity for the party-order arrays and never draws.
            if (team.EnemySlots[slot].IsEmpty) continue;
            foreach (var frame in team.EnemySlots[slot].EnemySprite!.Frames)
            {
                frames.Add((false, slot, frame.Index, 0), Texture(frame.Width, frame.Height, frame.Indices, frame.Alpha, enemySlot: slot));
                frames.Add((false, slot, frame.Index, 6), Texture(frame.Width, frame.Height, frame.Indices, frame.Alpha, 6, enemySlot: slot));
            }
        }
        // Per-role effect frames: the acting member's own resolved table group (fight.c:2029).
        for (int member = 0; member < visual.Players.Count; member++)
            for (int i = 0; i < visual.Players[member].AttackEffectFrames.Count; i++)
            {
                var frame = visual.Players[member].AttackEffectFrames[i];
                effects.Add((member, i), Texture(frame.Width, frame.Height, frame.Indices, frame.Alpha));
            }
    }

    private void InitializeRouteCResources()
    {
        battleBackgroundIndices = team.Background.PaletteIndices.ToArray();
        battleBackgroundAlpha = team.Background.Alpha.ToArray();
        PersistentBackgroundBakeCount = 0;
        indexedBackground = PalIndexedTextureFactory.CreateRg8FromIndices(team.Background.Width, team.Background.Height, battleBackgroundIndices, battleBackgroundAlpha);

        for (int member = 0; member < visual.Players.Count; member++)
        {
            foreach (var frame in visual.Players[member].PlayerSprite.Frames)
                indexedPlayerFrames[(member, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
            for (int i = 0; i < visual.Players[member].AttackEffectFrames.Count; i++)
            {
                var frame = visual.Players[member].AttackEffectFrames[i];
                indexedAttackEffects[(member, i)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
            }
            var preFrames = visual.Players[member].ResolvedPreMagicEffectFrames;
            for (int i = 0; i < preFrames.Count; i++)
            {
                var frame = preFrames[i];
                indexedPreMagicEffects[(member, i)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
            }
        }

        for (int slot = 0; slot < team.EnemySlots.Count; slot++)
        {
            if (team.EnemySlots[slot].IsEmpty) continue;
            foreach (var frame in team.EnemySlots[slot].EnemySprite!.Frames)
                indexedEnemyFrames[(slot, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
        }

        foreach (var kv in visual.FireEffectSprites)
            foreach (var frame in kv.Value.Frames)
                indexedFireEffects[(kv.Key, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);

        foreach (var kv in visual.SummonSprites)
            foreach (var frame in kv.Value.Frames)
                indexedSummonFrames[(kv.Key, frame.Index)] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);

        if (visual.EffectSprite is { Frames: { Count: > 0 } effectFrames })
        {
            foreach (var frame in effectFrames)
            {
                if (frame.Index is >= StoryEnemyFriendlyFirePresentation.FirstEffectFrame and <= StoryEnemyFriendlyFirePresentation.LastEffectFrame)
                    indexedConfusedHitEffects[frame.Index] = PalIndexedTextureFactory.CreateRg8FromIndices(frame.Width, frame.Height, frame.Indices, frame.Alpha);
            }
        }

        if (compositor is null)
        {
            compositor = new PalOffscreenCompositor
            {
                ZIndex = -1,
                ZAsRelative = true,
            };
            ownsCompositor = true;
            AddChild(compositor);
        }
        compositor.Palette.SetPalette(battlePalette.ToArray());

        if (hudLayer is null)
        {
            hudLayer = new PalBattleHudLayer();
            AddChild(hudLayer);
        }
        hudLayer.BindExternalPalette(compositor.Palette);
    }

    private ImageTexture Texture(int width, int height, byte[] indices, byte[] alpha, int shift = 0, int? enemySlot = null)
    {
        var bytes = new byte[indices.Length * 4];
        for (int i = 0; i < indices.Length; i++)
        {
            Color c = battlePalette[StoryEnemyAttackPresentation.ShiftIndex(indices[i], shift)];
            bytes[i * 4] = (byte)Mathf.RoundToInt(c.R * 255); bytes[i * 4 + 1] = (byte)Mathf.RoundToInt(c.G * 255);
            bytes[i * 4 + 2] = (byte)Mathf.RoundToInt(c.B * 255); bytes[i * 4 + 3] = alpha[i];
        }
        var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, bytes);
        var result = ImageTexture.CreateFromImage(image);
        owned.Add(result);
        TextureOwned?.Invoke(enemySlot, result);
        return result;
    }

    public void Present(ClassicBattleView combat, StoryBattlePresentation mode, IReadOnlyList<StoryEnemyIdleState> enemyIdle,
        StoryEnemyAttackSnapshot? enemyPresentation = null, StoryPlayerAttackSnapshot? playerPresentation = null,
        IReadOnlyList<StoryNumberDigit>? numberDigits = null, int? feedbackWord = null, int highlightedEnemySlot = 0,
        string? settlementLine = null, StoryPlayerFleeSnapshot? fleePresentation = null,
        IReadOnlyList<StoryPlayerFleeSnapshot>? escapePresentation = null,
        StoryBattleSpellSnapshot? spellPresentation = null,
        StoryBattleCastSegmentSnapshot? castSegmentPresentation = null,
        int baseScreenWave = 0,
        int wavePhase = 0,
        string? commandMenuLabel = null,
        int highlightedAllySlot = 0,
        BattleHudCommand? activeCommand = null,
        StoryEnemyFriendlyFireSnapshot? enemyFriendlyFirePresentation = null)
    {
        this.combat = combat; this.mode = mode;
        idleFrames = enemyIdle.Select(idle => idle.Frame).ToArray();
        idleCounters = enemyIdle.Select(idle => (int)idle.Counter).ToArray();
        highlightedSlot = highlightedEnemySlot;
        highlightedAlly = highlightedAllySlot;
        CommandMenuLabel = commandMenuLabel;
        activeHudCommand = activeCommand;
        EnemyPresentation = enemyPresentation; this.playerPresentation = playerPresentation;
        this.fleePresentation = fleePresentation;
        this.escapePresentation = escapePresentation;
        this.spellPresentation = spellPresentation;
        this.castSegmentPresentation = castSegmentPresentation;
        this.enemyFriendlyFirePresentation = enemyFriendlyFirePresentation;
        activeBaseScreenWave = baseScreenWave;
        activeWavePhase = wavePhase;
        NumberDigits = numberDigits ?? Array.Empty<StoryNumberDigit>();
        FeedbackWord = feedbackWord;
        SettlementLine = settlementLine;

        ApplyPersistentBackgroundBakeIfDue();
        DispatchTriggeredSfx();
        BuildDrawSnapshot();
        SubmitToRouteCCompositor();
        QueueRedraw();
    }

    private void ApplyPersistentBackgroundBakeIfDue()
    {
        if (spellPresentation is not { ShouldBakePersistentBackground: true } spell) return;
        int effectiveWave = activeBaseScreenWave + spell.AddedWave;
        if (effectiveWave >= 9) return;
        if (!visual.FireEffectSprites.TryGetValue(spell.FireEffectId, out var fireSprite)
            && !runtimeFireSprites.TryGetValue(spell.FireEffectId, out fireSprite)) return;
        var frame = fireSprite.Frames.FirstOrDefault(f => f.Index == spell.FireFrameIndex);
        if (frame is null) return;

        bool bakedAny = false;
        foreach (var anchor in spell.Anchors)
        {
            int dstLeft = (int)MathF.Round(anchor.X) - frame.Width / 2;
            int dstTop = (int)MathF.Round(anchor.Y) - frame.Height;
            for (int sy = 0; sy < frame.Height; sy++)
            {
                int dy = dstTop + sy;
                if (dy < 0 || dy >= LogicalHeight) continue;
                for (int sx = 0; sx < frame.Width; sx++)
                {
                    int dx = dstLeft + sx;
                    if (dx < 0 || dx >= LogicalWidth) continue;
                    int srcIdx = sy * frame.Width + sx;
                    if (frame.Alpha[srcIdx] < 128) continue;
                    int dstIdx = dy * LogicalWidth + dx;
                    battleBackgroundIndices[dstIdx] = frame.Indices[srcIdx];
                    battleBackgroundAlpha[dstIdx] = 255;
                    bakedAny = true;
                }
            }
        }

        if (bakedAny && indexedBackground is not null)
        {
            backgroundRg8Buffer.UpdateTexture(indexedBackground, LogicalWidth, LogicalHeight, battleBackgroundIndices, battleBackgroundAlpha);
            PersistentBackgroundBakeCount++;
        }
    }

    private void DispatchTriggeredSfx()
    {
        int? sfx = spellPresentation?.TriggeredSoundId ?? castSegmentPresentation?.TriggeredSoundId;
        if (sfx is not int soundId || soundId == 0) return;
        dispatchedSfxIds.Add(soundId);
        audioStateMachine?.PlaySound(soundId, AudioSoundSource.Battle, tag: "battle-spell-vfx");
        SfxRequested?.Invoke(soundId);
    }

    public IReadOnlyList<StoryNumberDigit> NumberDigits { get; private set; } = Array.Empty<StoryNumberDigit>();
    public int? FeedbackWord { get; private set; }
    /// <summary>The current victory-settlement line (authored WORD labels plus numbers); null outside Settlement.</summary>
    public string? SettlementLine { get; private set; }
    public StoryBattleDrawSnapshot DrawSnapshot { get; private set; }
    public BattleHudLayoutSnapshot? HudLayout { get; private set; }

    private void BuildDrawSnapshot()
    {
        // Either side can have multiple actors independently; scalar fields project actor zero.
        bool party = combat.Players.Count > 1 || combat.Enemies.Count > 1;
        var action = combat.LastAction;
        var partyPlayers = party ? PlayerDraws(action) : Array.Empty<StoryActorDraw>();
        var partyEnemies = party ? EnemyDraws(action) : Array.Empty<StoryActorDraw>();
        Vector2 player = visual.Players[0].PlayerPosition, enemy = team.EnemySlots[0].EnemyPosition, fxPosition = Vector2.Zero;
        int pf = StoryEnemyAttackPresentation.RestFrame(combat.PlayerHp, battlePlayerMaxHps[0]), ef = idleFrames[0];
        // fight.c 977-980 (UpdateFighters): a defending member holds the defend frame 3 for the
        // rest of its round; an active presentation below still overrides it.
        if (pf == 0 && combat.Players[0].IsDefending) pf = 3;
        int playerShift = 0, enemyShift = 0, php = combat.PlayerHp, ehp = combat.EnemyHp;
        int? fx = null;
        bool result = false;
        IReadOnlyList<StoryStruckEnemy>? struckEnemies = null;
        if (fleePresentation is { } fleeing)
        {
            pf = fleeing.Frame;
            player = visual.Players[0].PlayerPosition + fleeing.Offset;
        }
        if (escapePresentation is { } walking && walking.Count > 0)
        {
            pf = walking[0].Frame;
            player = visual.Players[0].PlayerPosition + walking[0].Offset;
        }
        if (EnemyPresentation is { } shown)
        {
            pf = shown.PlayerFrame; ef = shown.EnemyFrame;
            player = shown.PlayerPosition; enemy = shown.EnemyPosition; playerShift = shown.PlayerColorShift;
            php = shown.DisplayedPlayerHp; result = shown.ResultVisible;
        }
        if (playerPresentation is { } hit)
        {
            pf = hit.PlayerFrame; player = hit.PlayerPosition; enemy = hit.EnemyPosition;
            enemyShift = hit.EnemyColorShift; ehp = hit.DisplayedEnemyHp; result = hit.ResultVisible;
            fx = hit.EffectFrame; fxPosition = hit.EffectPosition;
            struckEnemies = hit.StruckEnemies;
        }
        if (party)
        {
            php = partyPlayers[0].Hp; ehp = partyEnemies[0].Hp;
            pf = partyPlayers[0].Frame; player = partyPlayers[0].Position; playerShift = partyPlayers[0].ColorShift;
            ef = partyEnemies[0].Frame; enemy = partyEnemies[0].Position; enemyShift = partyEnemies[0].ColorShift;
        }
        else
        {
            if (combat.BlowOffset != 0)
                enemy += new Vector2(combat.BlowOffset, combat.BlowOffset / 2);
            ApplySinglePlayerSpellOrCastOverrides(ref pf, ref player, ref playerShift);
        }

        int bgShift = spellPresentation?.BackgroundColorShift ?? 0;
        int activeWave = activeBaseScreenWave + (spellPresentation?.AddedWave ?? 0);
        int shakeY = spellPresentation?.ShakeOffsetY ?? 0;
        int fadeStep = castSegmentPresentation is { FadeStep: >= 0 } castFade
            ? castFade.FadeStep
            : (spellPresentation?.FadeStep ?? -1);
        int? activeSfx = spellPresentation?.TriggeredSoundId ?? castSegmentPresentation?.TriggeredSoundId;

        var sortedSprites = BuildSortedSprites(party, partyPlayers, partyEnemies, pf, ef, player, enemy, playerShift, enemyShift, fx, fxPosition, struckEnemies);

        DrawSnapshot = new(pf, ef, player, enemy, playerShift, enemyShift, fx, fxPosition, php, ehp, result, idleCounters[0])
        {
            EnemyIdleFrames = Array.AsReadOnly(idleFrames),
            EnemyIdleCounters = Array.AsReadOnly(idleCounters),
            NumberDigits = NumberDigits,
            FeedbackWord = FeedbackWord,
            PartyPlayers = partyPlayers,
            PartyEnemies = partyEnemies,
            SelectingPlayer = party ? combat.SelectingPlayerIndex : null,
            EnemyVisible = IsEnemyVisible(0),
            PartyVisible = !combat.IsPartyHidden,
            BlowOffset = combat.BlowOffset,
            AutoBattle = combat.AutoBattle,
            PartyBoosts = BoostSums(combat),
            StruckEnemies = struckEnemies,
            BackgroundColorShift = bgShift,
            WaveLevel = activeWave,
            WavePhase = activeWavePhase,
            ShakeOffsetY = shakeY,
            FadeStep = fadeStep,
            ActiveSfxId = activeSfx,
            DispatchedSfxIds = dispatchedSfxIds.ToArray(),
            PersistentBackgroundBakeCount = PersistentBackgroundBakeCount,
            SortedSprites = sortedSprites,
            ActiveSpell = spellPresentation,
            ActiveCastSegment = castSegmentPresentation,
            EnemyFriendlyFire = enemyFriendlyFirePresentation,
        };
        HudLayout = BuildHudLayout(DrawSnapshot);
    }

    private static Dictionary<int, PalDialogueGlyph>? BuildGlyphCache(PalDialogueFont? font)
    {
        if (font is null || font.Glyphs is null || font.Glyphs.Count == 0) return null;
        var cache = new Dictionary<int, PalDialogueGlyph>(font.Glyphs.Count);
        foreach (var glyph in font.Glyphs)
            if (glyph is not null)
                cache.TryAdd(glyph.Codepoint, glyph);
        return cache;
    }

    private BattleHudLayoutSnapshot BuildHudLayout(StoryBattleDrawSnapshot shown)
    {
        string WordOr(int id, string fallback) => battleWords.TryGetValue(id, out string? value) ? value : fallback;

        var players = new BattleHudPlayerInput[combat.Players.Count];
        for (int i = 0; i < combat.Players.Count; i++)
        {
            var member = combat.Players[i];
            int displayedHp = i < shown.PartyPlayers.Count
                ? shown.PartyPlayers[i].Hp
                : (i == 0 ? shown.DisplayedPlayerHp : member.Hp);
            int maxHp = i < battlePlayerMaxHps.Length ? battlePlayerMaxHps[i] : Math.Max(member.Hp, displayedHp);
            string name = i < battlePlayerNames.Length && !string.IsNullOrWhiteSpace(battlePlayerNames[i])
                ? battlePlayerNames[i]
                : $"P{i + 1}";

            bool isSelecting = combat.SelectingPlayerIndex == i
                && mode is StoryBattlePresentation.AttackMenu or StoryBattlePresentation.TargetMenu
                    or StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu or StoryBattlePresentation.AllyTargetMenu;
            bool isSilenced = member.Statuses.Count > (int)BattleStatus.Silence && member.Statuses[(int)BattleStatus.Silence] > 0;
            bool isPoisoned = member.PoisonIds.Count > 0;
            int boostSum = i < shown.PartyBoosts.Count ? shown.PartyBoosts[i] : 0;

            var activeStatuses = new List<BattleStatus>();
            for (int s = 0; s < member.Statuses.Count && s <= (int)BattleStatus.DualAttack; s++)
                if (member.Statuses[s] > 0)
                    activeStatuses.Add((BattleStatus)s);

            players[i] = new BattleHudPlayerInput(
                PartyIndex: member.PartyIndex,
                RoleId: member.RoleId,
                Name: name,
                Hp: displayedHp,
                MaxHp: maxHp,
                Mp: member.Mp,
                MaxMp: member.MaxMp,
                IsSelecting: isSelecting,
                IsDefending: member.IsDefending,
                IsSilenced: isSilenced,
                IsPoisoned: isPoisoned,
                BoostSum: boostSum,
                ActiveStatuses: activeStatuses);
        }

        BattleHudMode hudMode = mode switch
        {
            StoryBattlePresentation.AttackMenu => BattleHudMode.AttackMenu,
            StoryBattlePresentation.TargetMenu => BattleHudMode.TargetMenu,
            StoryBattlePresentation.MagicMenu => BattleHudMode.MagicMenu,
            StoryBattlePresentation.ItemMenu => BattleHudMode.ItemMenu,
            StoryBattlePresentation.AllyTargetMenu => BattleHudMode.AllyTargetMenu,
            StoryBattlePresentation.Resolving => BattleHudMode.Resolving,
            StoryBattlePresentation.Feedback => BattleHudMode.Feedback,
            StoryBattlePresentation.HookDialogue => BattleHudMode.HookDialogue,
            StoryBattlePresentation.Settlement => BattleHudMode.Settlement,
            _ => BattleHudMode.AttackMenu,
        };

        BattleHudCommand activeCommand = activeHudCommand ?? mode switch
        {
            StoryBattlePresentation.MagicMenu => BattleHudCommand.Magic,
            StoryBattlePresentation.ItemMenu => BattleHudCommand.Item,
            StoryBattlePresentation.AllyTargetMenu => BattleHudCommand.Magic,
            _ => BattleHudCommand.Attack,
        };

        string? submenuText = mode switch
        {
            StoryBattlePresentation.MagicMenu or StoryBattlePresentation.ItemMenu or StoryBattlePresentation.AllyTargetMenu
                => CommandMenuLabel,
            StoryBattlePresentation.TargetMenu => !string.IsNullOrWhiteSpace(CommandMenuLabel)
                ? CommandMenuLabel
                : combat.Enemies.Count > 1
                    ? $"{WordOr(TargetWord, "TGT")}:{Math.Clamp(highlightedSlot, 0, combat.Enemies.Count - 1) + 1}/{combat.Enemies.Count}"
                    : $"{WordOr(TargetWord, "TGT")}:{team.EnemySlots[0].TargetId}",
            _ => null,
        };

        string? feedbackText = shown.FeedbackWord is { } fw ? WordOr(fw, "") : null;

        return BattleHudLayout.Compute(new BattleHudInput(
            Mode: hudMode,
            Players: players,
            SelectingPlayerIndex: combat.SelectingPlayerIndex,
            ActiveCommand: activeCommand,
            AutoBattle: shown.AutoBattle,
            SubmenuText: submenuText,
            FeedbackText: feedbackText,
            SettlementText: mode == StoryBattlePresentation.Settlement ? SettlementLine : null));
    }

    private void ApplySinglePlayerSpellOrCastOverrides(ref int pf, ref Vector2 player, ref int playerShift)
    {
        if (castSegmentPresentation is { } cast)
        {
            if (cast.CasterPartyIndex == 0)
            {
                if (cast.CasterFrameOverride is int frameOverride) pf = frameOverride;
                player += cast.CasterPositionOffset;
            }
            if (cast.PartyColorShifts.Count > 0 && cast.PartyColorShifts[0] != 0)
                playerShift = cast.PartyColorShifts[0];
        }
        if (spellPresentation is { } spell && spell.PlayerColorShifts.Count > 0 && spell.PlayerColorShifts[0] != 0)
            playerShift = spell.PlayerColorShifts[0];
    }

    private StoryBattleSpriteDrawEntry[] BuildSortedSprites(
        bool party,
        StoryActorDraw[] partyPlayers,
        StoryActorDraw[] partyEnemies,
        int pf,
        int ef,
        Vector2 player,
        Vector2 enemy,
        int playerShift,
        int enemyShift,
        int? fx,
        Vector2 fxPosition,
        IReadOnlyList<StoryStruckEnemy>? struckEnemies)
    {
        var entries = new List<StoryBattleSpriteDrawEntry>();

        // 1. Enemies (battle.c:384-387; skip slots whose legal empty MKF chunk has 0 frames)
        if (party)
        {
            for (int slot = 0; slot < partyEnemies.Length; slot++)
            {
                var enemyDraw = partyEnemies[slot];
                if (!enemyDraw.Visible || !HasEnemySpriteFrames(slot)) continue;
                entries.Add(new StoryBattleSpriteDrawEntry(
                    StoryBattleSpriteKind.Enemy, slot, enemyDraw.Frame, enemyDraw.Position,
                    0, (int)MathF.Round(enemyDraw.Position.Y), enemyDraw.ColorShift));
            }
        }
        else if (IsEnemyVisible(0) && HasEnemySpriteFrames(0))
        {
            entries.Add(new StoryBattleSpriteDrawEntry(
                StoryBattleSpriteKind.Enemy, 0, ef, enemy,
                0, (int)MathF.Round(enemy.Y), enemyShift));
        }

        // 2. Summon god OR Party players (battle.c:389-405; skip actors with 0-frame empty sprite)
        if (spellPresentation is { SummonChunkIndex: >= 0 } summon)
        {
            entries.Add(new StoryBattleSpriteDrawEntry(
                StoryBattleSpriteKind.Summon, summon.SummonChunkIndex, summon.SummonFrameIndex, summon.SummonPosition,
                0, (int)MathF.Round(summon.SummonPosition.Y), summon.SummonColorShift ? 1 : 0));
        }
        else if (!combat.IsPartyHidden)
        {
            if (party)
            {
                for (int member = 0; member < partyPlayers.Length; member++)
                {
                    if (!HasPlayerSpriteFrames(member)) continue;
                    var memberDraw = partyPlayers[member];
                    entries.Add(new StoryBattleSpriteDrawEntry(
                        StoryBattleSpriteKind.Player, member, memberDraw.Frame, memberDraw.Position,
                        0, (int)MathF.Round(memberDraw.Position.Y), memberDraw.ColorShift));
                }
            }
            else if (HasPlayerSpriteFrames(0))
            {
                entries.Add(new StoryBattleSpriteDrawEntry(
                    StoryBattleSpriteKind.Player, 0, pf, player,
                    0, (int)MathF.Round(player.Y), playerShift));
            }
        }

        // 3. Active spell effect sprites (fight.c:2540/2755/2781/2813/2980/3006/3038)
        if (spellPresentation is { FireEffectId: >= 0 } activeSpell && activeSpell.Anchors.Count > 0)
        {
            for (int a = 0; a < activeSpell.Anchors.Count; a++)
            {
                var anchor = activeSpell.Anchors[a];
                int sortY = (int)MathF.Round(anchor.Y) + activeSpell.LayerOffset;
                entries.Add(new StoryBattleSpriteDrawEntry(
                    StoryBattleSpriteKind.Magic, activeSpell.FireEffectId, activeSpell.FireFrameIndex,
                    anchor, activeSpell.LayerOffset, sortY, 0));
            }
        }

        // Sort exact SDLPAL PAL_BattleSortSpriteObjecByPos (battle.c:434-469):
        // primary SortY ascending, tie-break Position.X descending.
        for (int i = 0; i < entries.Count; i++)
        {
            for (int j = i + 1; j < entries.Count; j++)
            {
                var a = entries[i];
                var b = entries[j];
                if (a.SortY > b.SortY || (a.SortY == b.SortY && a.Position.X < b.Position.X))
                {
                    entries[i] = b;
                    entries[j] = a;
                }
            }
        }

        // Two-pass color-shift overlay (battle.c:494-501): unshifted first, color-shifted on top.
        var ordered = new List<StoryBattleSpriteDrawEntry>(entries.Count + 4);
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].ColorShift == 0) ordered.Add(entries[i]);
        for (int i = 0; i < entries.Count; i++)
            if (entries[i].ColorShift != 0) ordered.Add(entries[i]);

        // 4. Pre-magic startup effect (fight.c:2436, blitted over scene at caster position)
        if (castSegmentPresentation is { PreMagicEffectFrame: int preFx, CasterPartyIndex: int casterIdx })
        {
            Vector2 casterPos = party && casterIdx < partyPlayers.Length
                ? partyPlayers[casterIdx].Position
                : player;
            ordered.Add(new StoryBattleSpriteDrawEntry(
                StoryBattleSpriteKind.PreMagic, casterIdx, preFx, casterPos,
                0, (int)MathF.Round(casterPos.Y), 0));
        }

        // 5. Normal physical attack FX (fight.c:2029/2173)
        if (fx is { } effect)
        {
            int actingMember = combat.LastAction is { Attacker: ClassicBattleSide.Player, ActorIndex: var actor } ? actor : 0;
            if (struckEnemies is { } multi)
            {
                foreach (var struck in multi)
                    ordered.Add(new StoryBattleSpriteDrawEntry(
                        StoryBattleSpriteKind.AttackEffect, actingMember, effect, struck.EffectPosition,
                        0, (int)MathF.Round(struck.EffectPosition.Y), 0));
            }
            else
            {
                ordered.Add(new StoryBattleSpriteDrawEntry(
                    StoryBattleSpriteKind.AttackEffect, actingMember, effect, fxPosition,
                    0, (int)MathF.Round(fxPosition.Y), 0));
            }
        }

        // 6. Confused enemy friendly-fire hit FX (fight.c:4615-4628: DATA.MKF #10 frames 9..11)
        if (enemyFriendlyFirePresentation is { } friendlyFire)
        {
            ordered.Add(new StoryBattleSpriteDrawEntry(
                StoryBattleSpriteKind.ConfusedHitEffect, friendlyFire.TargetSlot, friendlyFire.EffectFrame,
                friendlyFire.EffectPosition, 0, (int)MathF.Round(friendlyFire.EffectPosition.Y), 0));
        }

        return ordered.ToArray();
    }

    private void SubmitToRouteCCompositor()
    {
        if (compositor is null || indexedBackground is null) return;

        var shown = DrawSnapshot;
        var resolved = new List<(Texture2D Texture, Vector2 TopLeft, int ColorShift)>(shown.SortedSprites.Count);
        for (int i = 0; i < shown.SortedSprites.Count; i++)
        {
            var entry = shown.SortedSprites[i];
            ImageTexture? tex = ResolveIndexedTexture(entry);
            if (tex is null) continue;
            var topLeft = entry.Position - new Vector2(tex.GetWidth() / 2f, tex.GetHeight());
            resolved.Add((tex, topLeft, entry.ColorShift));
        }

        compositor.SubmitBattleLayers(indexedBackground, shown.BackgroundColorShift, resolved);
        compositor.SetWave(shown.WaveLevel, shown.WavePhase);
        compositor.SetShakeOffsetY(shown.ShakeOffsetY);

        bool backupRequested = (spellPresentation?.BackupScreenRequested == true)
            || (castSegmentPresentation?.BackupScreenRequested == true);
        if (backupRequested)
            compositor.BackupScreen();

        compositor.SetFadeStep(shown.FadeStep);

        if (hudLayer is not null)
        {
            var arrows = BuildOverheadTargetArrows(shown);
            hudLayer.Present(
                HudLayout,
                uiSpriteSheet,
                indexedNumberTextures,
                shown.NumberDigits,
                arrows,
                battleFont,
                unchecked((uint)(targetArrowTick * 100)));
            targetArrowTick++;
        }
    }

    private List<BattleTargetArrowDraw> BuildOverheadTargetArrows(StoryBattleDrawSnapshot shown)
    {
        var arrows = new List<BattleTargetArrowDraw>(2);
        int arrowFrame = PalUiSpriteSheet.BattleTargetArrowStart + (targetArrowTick & 3);
        if (mode == StoryBattlePresentation.TargetMenu)
        {
            Vector2 targetPos;
            int spriteHeight = 40;
            if (shown.PartyEnemies.Count > 0)
            {
                int highlighted = Math.Clamp(highlightedSlot, 0, shown.PartyEnemies.Count - 1);
                targetPos = shown.PartyEnemies[highlighted].Position;
                if (indexedEnemyFrames.TryGetValue((highlighted, shown.PartyEnemies[highlighted].Frame), out var eTex))
                    spriteHeight = eTex.GetHeight();
            }
            else
            {
                targetPos = shown.EnemyPosition;
                if (indexedEnemyFrames.TryGetValue((0, shown.EnemyFrame), out var eTex))
                    spriteHeight = eTex.GetHeight();
            }
            arrows.Add(new BattleTargetArrowDraw(arrowFrame, targetPos - new Vector2(0, spriteHeight + 4)));
        }
        else if (mode == StoryBattlePresentation.AllyTargetMenu)
        {
            Vector2 allyPos;
            int spriteHeight = 40;
            if (shown.PartyPlayers.Count > 0)
            {
                int allyIdx = Math.Clamp(highlightedAlly, 0, shown.PartyPlayers.Count - 1);
                allyPos = shown.PartyPlayers[allyIdx].Position;
                if (indexedPlayerFrames.TryGetValue((allyIdx, shown.PartyPlayers[allyIdx].Frame), out var pTex))
                    spriteHeight = pTex.GetHeight();
            }
            else
            {
                allyPos = shown.PlayerPosition;
                if (indexedPlayerFrames.TryGetValue((0, shown.PlayerFrame), out var pTex))
                    spriteHeight = pTex.GetHeight();
            }
            arrows.Add(new BattleTargetArrowDraw(arrowFrame, allyPos - new Vector2(0, spriteHeight + 4)));
        }
        return arrows;
    }

    private bool HasPlayerSpriteFrames(int member) =>
        member >= 0 && member < visual.Players.Count && visual.Players[member].PlayerSprite.Frames.Count > 0;

    private bool HasEnemySpriteFrames(int slot) =>
        slot >= 0 && slot < team.EnemySlots.Count && team.EnemySlots[slot].EnemySprite is { Frames.Count: > 0 };

    private ImageTexture? ResolveIndexedTexture(StoryBattleSpriteDrawEntry entry)
    {
        switch (entry.Kind)
        {
            case StoryBattleSpriteKind.Player:
                if (!HasPlayerSpriteFrames(entry.SlotOrIndex)) return null;
                if (indexedPlayerFrames.TryGetValue((entry.SlotOrIndex, entry.Frame), out var pTex)) return pTex;
                if (indexedPlayerFrames.TryGetValue((entry.SlotOrIndex, 0), out pTex)) return pTex;
                return null;
            case StoryBattleSpriteKind.Enemy:
                if (!HasEnemySpriteFrames(entry.SlotOrIndex)) return null;
                if (indexedEnemyFrames.TryGetValue((entry.SlotOrIndex, entry.Frame), out var eTex)) return eTex;
                if (indexedEnemyFrames.TryGetValue((entry.SlotOrIndex, 0), out eTex)) return eTex;
                return null;
            case StoryBattleSpriteKind.Summon:
                indexedSummonFrames.TryGetValue((entry.SlotOrIndex, entry.Frame), out var sTex);
                if (sTex is not null) PalAssetConsumptionProbe.Record("summon", entry.SlotOrIndex);
                return sTex;
            case StoryBattleSpriteKind.Magic:
                indexedFireEffects.TryGetValue((entry.SlotOrIndex, entry.Frame), out var mTex);
                if (mTex is not null) PalAssetConsumptionProbe.Record("fireEffect", entry.SlotOrIndex);
                return mTex;
            case StoryBattleSpriteKind.PreMagic:
                indexedPreMagicEffects.TryGetValue((entry.SlotOrIndex, entry.Frame), out var pmTex);
                return pmTex;
            case StoryBattleSpriteKind.AttackEffect:
                indexedAttackEffects.TryGetValue((entry.SlotOrIndex, entry.Frame), out var fxTex);
                return fxTex;
            case StoryBattleSpriteKind.ConfusedHitEffect:
                indexedConfusedHitEffects.TryGetValue(entry.Frame, out var cfTex);
                if (cfTex is not null) PalAssetConsumptionProbe.RecordBattleEffect(entry.Frame);
                return cfTex;
            default:
                return null;
        }
    }

    private StoryPlayerFleeSnapshot? EscapeWalk(int partyIndex)
    {
        if (escapePresentation is null) return null;
        foreach (var walking in escapePresentation)
            if (walking.PartyIndex == partyIndex) return walking;
        return null;
    }

    // The boost panel exists only while a role-hook boost register actually changed a member's
    // panel (script.c 0x0030); each entry is that member's five-register sum.
    private static int[] BoostSums(ClassicBattleView combat)
    {
        var sums = new int[combat.Players.Count];
        for (int i = 0; i < sums.Length; i++)
        {
            var member = combat.Players[i];
            sums[i] = member.BoostAttack + member.BoostMagicPower + member.BoostDefense + member.BoostDexterity + member.BoostFlee;
        }
        return sums.Any(value => value != 0) ? sums : Array.Empty<int>();
    }

    private StoryActorDraw[] PlayerDraws(ClassicBattleAction? action)
    {
        var origins = visual.PlayerOrigins(combat.Players.Count);
        var draws = new StoryActorDraw[combat.Players.Count];
        for (int i = 0; i < draws.Length; i++)
        {
            var member = combat.Players[i];
            if (action is { Attacker: ClassicBattleSide.Enemy, CovererPartyIndex: var coverer } && coverer == i
                && EnemyPresentation is not null)
                draws[i] = new(3, origins[action.TargetIndex] + new Vector2(-24, -12), 0, member.Hp);
            else if (fleePresentation is { } fleeingMember && fleeingMember.PartyIndex == i)
                draws[i] = new(fleeingMember.Frame, origins[i] + fleeingMember.Offset, 0, member.Hp);
            else if (EscapeWalk(i) is { } walking)
                draws[i] = new(walking.Frame, origins[i] + walking.Offset, 0, member.Hp);
            else if (action is { Attacker: ClassicBattleSide.Enemy, TargetIndex: var target, CovererPartyIndex: null }
                && target == i && EnemyPresentation is { } incoming)
                draws[i] = new(incoming.PlayerFrame, incoming.PlayerPosition, incoming.PlayerColorShift, incoming.DisplayedPlayerHp);
            else
            {
                int frame = StoryEnemyAttackPresentation.RestFrame(member.Hp, battlePlayerMaxHps[i]);
                if (frame == 0 && member.IsDefending) frame = 3;
                draws[i] = action is { Attacker: ClassicBattleSide.Player, ActorIndex: var actor } && actor == i
                    && playerPresentation is { } acting
                    ? new(acting.PlayerFrame, acting.PlayerPosition, 0, member.Hp)
                    : new(frame, origins[i], 0, member.Hp);
            }

            if (castSegmentPresentation is { } cast)
            {
                if (cast.CasterPartyIndex == i)
                {
                    if (cast.CasterFrameOverride is int frameOverride)
                        draws[i] = draws[i] with { Frame = frameOverride };
                    draws[i] = draws[i] with { Position = draws[i].Position + cast.CasterPositionOffset };
                }
                if (i < cast.PartyColorShifts.Count && cast.PartyColorShifts[i] != 0)
                    draws[i] = draws[i] with { ColorShift = cast.PartyColorShifts[i] };
            }
            if (spellPresentation is { } spell && i < spell.PlayerColorShifts.Count && spell.PlayerColorShifts[i] != 0)
                draws[i] = draws[i] with { ColorShift = spell.PlayerColorShifts[i] };
        }
        return draws;
    }

    private StoryActorDraw[] EnemyDraws(ClassicBattleAction? action)
    {
        var blowShift = combat.BlowOffset != 0 ? new Vector2(combat.BlowOffset, combat.BlowOffset / 2) : Vector2.Zero;
        var draws = new StoryActorDraw[combat.Enemies.Count];
        for (int i = 0; i < draws.Length; i++)
        {
            var slot = combat.Enemies[i];
            int idleFrame = i < idleFrames.Length ? idleFrames[i] : (idleFrames.Length > 0 ? idleFrames[0] : 0);
            Vector2 basePos = i < team.EnemySlots.Count
                ? team.EnemySlots[i].EnemyPosition
                : team.EnemySlots[0].EnemyPosition + new Vector2(i * 28, (i % 2) * 14);
            if (playerPresentation is { StruckEnemies: { } struck } && struck.Any(x => x.Slot == i))
            {
                var struckSlot = struck.Single(x => x.Slot == i);
                draws[i] = new(idleFrame, struckSlot.Position + blowShift, struckSlot.ColorShift, struckSlot.DisplayedHp);
            }
            else if (action is { Attacker: ClassicBattleSide.Player, TargetIndex: var targeted } && targeted == i
                && playerPresentation is { } strike)
                draws[i] = new(idleFrame, strike.EnemyPosition + blowShift, strike.EnemyColorShift, strike.DisplayedEnemyHp);
            else if (action is { Attacker: ClassicBattleSide.Enemy, ActorIndex: var mover } && mover == i
                && EnemyPresentation is { } attacker)
                draws[i] = new(attacker.EnemyFrame, attacker.EnemyPosition + blowShift, 0, slot.Hp);
            else
                draws[i] = new(idleFrame, basePos + blowShift, 0, slot.Hp);
            draws[i] = draws[i] with { Visible = IsEnemyVisible(i) };
        }
        return draws;
    }

    private bool IsEnemyVisible(int slot) => combat.Enemies[slot].Hp > 0
        || (mode == StoryBattlePresentation.Feedback && playerPresentation is not null
            && combat.LastActionTargets.Any(record => record.Attacker == ClassicBattleSide.Player && record.TargetIndex == slot));

    public override void _Draw()
    {
        if (combat is null) return;
        var shown = DrawSnapshot;

        // Route C PalOffscreenCompositor (ZIndex = -1) renders background, wave, Y-sorted indexed
        // sprites with dynamic color_shift (0..10), fade-in, and vertical shake. Fallback only if detached.
        if (compositor is null && background is not null)
        {
            DrawTexture(background, Vector2.Zero);
            foreach (var entry in shown.SortedSprites)
            {
                if (entry.Kind == StoryBattleSpriteKind.Enemy)
                    Sprite(false, entry.Frame, entry.Position, entry.ColorShift, entry.SlotOrIndex);
                else if (entry.Kind == StoryBattleSpriteKind.Player)
                    Sprite(true, entry.Frame, entry.Position, entry.ColorShift, entry.SlotOrIndex);
                else if (entry.Kind == StoryBattleSpriteKind.AttackEffect
                    && effects.TryGetValue((entry.SlotOrIndex, entry.Frame), out var fxTex))
                    DrawTexture(fxTex, entry.Position - new Vector2(fxTex.GetWidth() / 2, fxTex.GetHeight()));
            }
        }

        // All battlefield indicators (gpSpriteUI 66..69), battle HUD, and floating numbers
        // are rendered via Route C RG8 + shared 256x1 LUT in PalBattleHudLayer.
    }

    private void Sprite(bool player, int frame, Vector2 bottomCenter, int shift = 0, int slot = 0)
    {
        if (!frames.TryGetValue((player, slot, frame, shift), out var texture)
            && !frames.TryGetValue((player, 0, frame, shift), out texture)
            && !frames.TryGetValue((player, 0, 0, 0), out texture))
            return;
        DrawTexture(texture, bottomCenter - new Vector2(texture.GetWidth() / 2, texture.GetHeight()));
    }

    public override void _ExitTree() { ReleaseTextures(); }

    public void ReleaseTextures()
    {
        // Drop C# references to RefCounted ImageTextures without calling .Dispose().
        owned.Clear();
        frames.Clear();
        effects.Clear();
        indexedNumberTextures.Clear();
        uiSpriteSheet = null;
        if (hudLayer is not null && GodotObject.IsInstanceValid(hudLayer))
        {
            hudLayer.Clear();
            hudLayer.GetParent()?.RemoveChild(hudLayer);
            hudLayer.Free();
        }
        hudLayer = null;
        background = null;
        indexedBackground = null;
        backgroundRg8Buffer.Dispose();
        indexedPlayerFrames.Clear();
        indexedEnemyFrames.Clear();
        indexedAttackEffects.Clear();
        indexedPreMagicEffects.Clear();
        indexedFireEffects.Clear();
        runtimeFireSprites.Clear();
        indexedSummonFrames.Clear();
        indexedConfusedHitEffects.Clear();
        battleBackgroundIndices = [];
        battleBackgroundAlpha = [];
        dispatchedSfxIds.Clear();
        NumberDigits = Array.Empty<StoryNumberDigit>();
        FeedbackWord = null;
        SettlementLine = null;
        HudLayout = null;
        battleFontGlyphCache = null;
        fleePresentation = null;
        escapePresentation = null;
        spellPresentation = null;
        castSegmentPresentation = null;
        enemyFriendlyFirePresentation = null;
        if (compositor is not null && GodotObject.IsInstanceValid(compositor))
        {
            if (ownsCompositor)
            {
                compositor.GetParent()?.RemoveChild(compositor);
                compositor.Free();
            }
            else
            {
                compositor.ClearBattleSprites();
                compositor.SetBackgroundColorShift(0);
                compositor.SetWave(0, 0);
                compositor.SetShakeOffsetY(0);
                compositor.SetFadeStep(-1);
            }
        }
        compositor = null;
        ownsCompositor = false;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            backgroundRg8Buffer.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>fight.c 4153-4171: the failed escaper's stepped frame/offset for one pose.</summary>
public readonly record struct StoryPlayerFleeSnapshot(int PartyIndex, int Frame, Vector2 Offset);

/// <summary>fight.c 4615-4628: confused enemy friendly-fire hit effect (DATA.MKF #10 frames 9..11).</summary>
public readonly record struct StoryEnemyFriendlyFireSnapshot(int ActorSlot, int TargetSlot, int EffectFrame, Vector2 EffectPosition);

/// <summary>Steps DATA.MKF #10 frames 9..11 at the exact fight.c:4615-4616 midpoint/height offset when a confused enemy strikes another enemy.</summary>
public sealed class StoryEnemyFriendlyFirePresentation
{
    public const int FirstEffectFrame = 9;
    public const int LastEffectFrame = 11;
    public const int EffectFrameCount = LastEffectFrame - FirstEffectFrame + 1;
    public int Duration => EffectFrameCount + 1;

    private readonly int actorSlot;
    private readonly int targetSlot;
    private readonly Vector2 effectPosition;

    public StoryEnemyFriendlyFirePresentation(int actorSlot, int targetSlot, Vector2 actorPosition, Vector2 targetPosition, int targetFrame0Height)
    {
        this.actorSlot = actorSlot;
        this.targetSlot = targetSlot;
        float x = MathF.Floor((actorPosition.X + targetPosition.X) / 2f);
        float y = targetPosition.Y - (targetFrame0Height / 3) + 10f;
        effectPosition = new Vector2(x, y);
    }

    public StoryEnemyFriendlyFireSnapshot? At(int pose)
    {
        if (pose < 0 || pose >= EffectFrameCount) return null;
        return new StoryEnemyFriendlyFireSnapshot(actorSlot, targetSlot, FirstEffectFrame + pose, effectPosition);
    }
}

public readonly record struct StoryBattleDrawSnapshot(int PlayerFrame, int EnemyFrame, Vector2 PlayerPosition, Vector2 EnemyPosition, int PlayerColorShift,
    int EnemyColorShift, int? EffectFrame, Vector2 EffectPosition, int DisplayedPlayerHp, int DisplayedEnemyHp,
    bool ResultVisible, int EnemyIdleCounter)
{
    public bool EnemyVisible { get; init; }
    public bool PartyVisible { get; init; } = true;
    public int BlowOffset { get; init; }
    public bool AutoBattle { get; init; }
    public IReadOnlyList<int> EnemyIdleFrames { get; init; } = Array.Empty<int>();
    public IReadOnlyList<int> EnemyIdleCounters { get; init; } = Array.Empty<int>();
    public IReadOnlyList<StoryNumberDigit> NumberDigits { get; init; } = Array.Empty<StoryNumberDigit>();
    public int? FeedbackWord { get; init; }
    // Party per-actor truth in party/slot order; empty keeps the legacy single-pair projection.
    public IReadOnlyList<StoryActorDraw> PartyPlayers { get; init; } = Array.Empty<StoryActorDraw>();
    public IReadOnlyList<StoryActorDraw> PartyEnemies { get; init; } = Array.Empty<StoryActorDraw>();
    // Per-struck-enemy state of one all-target strike; null keeps the single-target projection.
    public IReadOnlyList<StoryStruckEnemy>? StruckEnemies { get; init; }
    // Per-member role-hook boost sums; empty while no boost register is set.
    public IReadOnlyList<int> PartyBoosts { get; init; } = Array.Empty<int>();
    public int? SelectingPlayer { get; init; }
    // M9-10 (#315) observable Route C LUT / spell VFX / Y-Sort / 0x0092 state:
    public int BackgroundColorShift { get; init; }
    public int WaveLevel { get; init; }
    public int WavePhase { get; init; }
    public int ShakeOffsetY { get; init; }
    public int FadeStep { get; init; } = -1;
    public int? ActiveSfxId { get; init; }
    public IReadOnlyList<int> DispatchedSfxIds { get; init; } = Array.Empty<int>();
    public int PersistentBackgroundBakeCount { get; init; }
    public IReadOnlyList<StoryBattleSpriteDrawEntry> SortedSprites { get; init; } = Array.Empty<StoryBattleSpriteDrawEntry>();
    public StoryBattleSpellSnapshot? ActiveSpell { get; init; }
    public StoryBattleCastSegmentSnapshot? ActiveCastSegment { get; init; }
    public StoryEnemyFriendlyFireSnapshot? EnemyFriendlyFire { get; init; }
}

/// <summary>One drawn battle actor: frame, bottom-center position, palette shift and displayed HP.</summary>
public readonly record struct StoryActorDraw(int Frame, Vector2 Position, int ColorShift, int Hp)
{
    public bool Visible { get; init; } = true;
}
