namespace Pal.Core.Exploration;

public sealed record SceneFrame(int Index, int Width, int Height)
{
    internal static IReadOnlyDictionary<int, SceneFrame> IndexFrames(IEnumerable<SceneFrame> frames)
    {
        var indexed = frames.ToDictionary(f => f.Index);
        if (indexed.Values.Any(f => f.Index < 0 || f.Width is <= 0 or > 65535 || f.Height is <= 0 or > 65535))
            throw new ArgumentException("Frame indices must be nonnegative and dimensions must fit nonzero WORDs.", nameof(frames));
        return new System.Collections.ObjectModel.ReadOnlyDictionary<int, SceneFrame>(indexed);
    }
}

// Each layer stores frame bit 8 in bit 12. Top frames are one-based; zero means no tile.
public readonly record struct SceneMapCell(uint Raw)
{
    public int BottomFrame => Frame(Raw);
    public int TopFrame => Frame(Raw >> 16) - 1;
    public int BottomHeight => (int)((Raw >> 8) & 15);
    public int TopHeight => (int)((Raw >> 24) & 15);
    public bool Blocked => (Raw & 0x2000) != 0;

    private static int Frame(uint word) => (int)((word & 0xff) | ((word >> 4) & 0x100));
}

public sealed class SceneMap
{
    public int MapId { get; }
    public IReadOnlyList<uint> RawCells { get; }

    public IReadOnlyDictionary<int, SceneFrame> TileFrames { get; }

    public SceneMap(int mapId, IEnumerable<uint> rawCells, IEnumerable<SceneFrame>? tileFrames = null)
    {
        var cells = rawCells.ToArray();
        if (cells.Length != 64 * 128 * 2)
            throw new ArgumentException("A scene map requires 64 * 128 * 2 raw cells.", nameof(rawCells));
        MapId = mapId;
        RawCells = Array.AsReadOnly(cells);
        TileFrames = SceneFrame.IndexFrames(tileFrames ?? []);
    }
}

public sealed class SceneSprite
{
    public int SpriteId { get; }
    public IReadOnlyDictionary<int, SceneFrame> Frames { get; }

    // Extra addressable frames beyond the nominal sprite count do not extend auto animation.
    public int FrameCount { get; }

    public SceneSprite(int spriteId, IEnumerable<SceneFrame> frames, int? frameCount = null)
    {
        SpriteId = spriteId;
        Frames = SceneFrame.IndexFrames(frames);
        FrameCount = frameCount ?? Frames.Count;
    }
}

// Coordinates and frame parameters retain the event object's raw WORDs; signed fields stay signed.
public sealed record SceneObject(ushort Id, ushort X, ushort Y, short State, short VanishTime,
    short Layer, ushort SpriteNumber, ushort SpriteFrames, ushort Direction, ushort CurrentFrame,
    SceneSprite? Sprite = null)
{
    // Raw event-object WORDs. Non-positional additions preserve existing construction/deconstruction.
    public ushort TriggerMode { get; init; }
    public ushort TriggerEntry { get; init; }
    // script.c wAutoScript: the object's auto-script entry (play.c PAL_GameUpdate writeback target).
    public ushort AutoEntry { get; init; }
    // EVENTOBJECT.nSpriteFramesAuto, before the active scene binds the loaded sprite.
    public ushort SpriteFramesAuto { get; init; }
}

public sealed record SceneSearchMatch(ushort ObjectId, int SampleIndex);

public sealed record StaticLeader(short X, short Y, int Direction, ushort Layer,
    int StepPhase, ushort WalkFramesWord, SceneSprite Sprite)
{
    // A sampled party can cross cover boundaries that neither committed endpoint visits.
    internal bool IsIntermediateSample { get; init; }

    /// <summary>Resolve a sampled or committed pose for the chosen sprite stride, before script overrides.</summary>
    public int GestureFrame(int walkFrames, bool walking)
    {
        int standing = Direction * walkFrames;
        if (!walking) return standing;
        if (walkFrames == 4) return standing + StepPhase;
        return standing + ((StepPhase & 1) == 0 ? 0 : (StepPhase + 1) / 2);
    }
}

/// <summary>An additional party member or follower rendered behind the leader using party trail slots.</summary>
public sealed record PartyRenderActor(int SpriteId, SceneSprite Sprite, short X, short Y,
    int Direction, ushort Layer, int FrameIndex);

public enum SceneDrawSource { Background, Leader, Object, Cover }

// Background/Cover ResourceId identifies the map tileset; Leader/Object identifies the sprite.
public sealed record SceneDrawCommand(SceneDrawSource Source, int ResourceId, int FrameIndex,
    int Left, int Top, int SortY, int Layer, int ObjectId = 0);

public sealed record StaticScenePlan(int CameraX, int CameraY, int LeaderFrameIndex,
    int StepPhase, IReadOnlyList<SceneDrawCommand> Commands);

internal readonly record struct SceneBackgroundBatch(
    (SceneMap Map, int Left, int Right, int Top, int Bottom) Window,
    IReadOnlyList<SceneDrawCommand> Commands, int OriginX, int OriginY);

internal readonly record struct SceneForegroundInputs(StaticLeader Leader, int FrameIndex, int AnchorX, int AnchorY,
    IReadOnlyList<SceneObject> Objects, IReadOnlyList<PartyRenderActor> Party)
{
    public bool Matches(SceneForegroundInputs other) =>
        Leader == other.Leader && FrameIndex == other.FrameIndex && AnchorX == other.AnchorX && AnchorY == other.AnchorY
        && Party.SequenceEqual(other.Party) && ObjectDrawInputsMatch(other.Objects);

    internal static SceneSprite? DrawableSprite(SceneObject obj) =>
        obj.State > 0 && obj.VanishTime <= 0 ? obj.Sprite : null;

    private bool ObjectDrawInputsMatch(IReadOnlyList<SceneObject> other)
    {
        if (ReferenceEquals(Objects, other)) return true;
        if (Objects.Count != other.Count) return false;
        // Keep painter order and sprite identity. Script entries, trigger mode and the auto-animation
        // stride affect world updates, not the pose already selected for this draw.
        for (int i = 0; i < Objects.Count; i++)
        {
            var a = Objects[i];
            var b = other[i];
            var sprite = DrawableSprite(a);
            if (a.Id != b.Id || !ReferenceEquals(sprite, DrawableSprite(b))) return false;
            if (sprite is null) continue;
            if (a.X != b.X || a.Y != b.Y || a.Layer != b.Layer || a.SpriteNumber != b.SpriteNumber
                || a.SpriteFrames != b.SpriteFrames || a.Direction != b.Direction || a.CurrentFrame != b.CurrentFrame)
                return false;
        }
        return true;
    }
}

/// <summary>Immutable screen-space plan. A renderer can retain the original tile batch and
/// translate it as a unit; inspecting Commands still returns exact screen coordinates.</summary>
public sealed class SceneDrawLayers : IReadOnlyList<SceneDrawCommand>
{
    internal SceneBackgroundBatch Batch { get; }
    internal SceneForegroundInputs Inputs { get; }
    public IReadOnlyList<SceneDrawCommand> Background => Batch.Commands;
    public int BackgroundOffsetX { get; }
    public int BackgroundOffsetY { get; }
    private readonly SceneDrawCommand[] foreground;

    internal SceneDrawLayers(SceneBackgroundBatch batch, int cameraX, int cameraY,
        SceneForegroundInputs inputs, IEnumerable<SceneDrawCommand> foreground)
    {
        Batch = batch;
        Inputs = inputs;
        BackgroundOffsetX = batch.OriginX - cameraX;
        BackgroundOffsetY = batch.OriginY - cameraY;
        this.foreground = foreground.ToArray();
    }

    public int Count => Background.Count + foreground.Length;
    public SceneDrawCommand this[int index]
    {
        get
        {
            if (index >= Background.Count) return foreground[index - Background.Count];
            var tile = Background[index];
            if (BackgroundOffsetX == 0 && BackgroundOffsetY == 0) return tile;
            int top = tile.Top + BackgroundOffsetY;
            return tile with { Left = tile.Left + BackgroundOffsetX, Top = top, SortY = top };
        }
    }

    public IEnumerator<SceneDrawCommand> GetEnumerator()
    {
        for (int i = 0; i < Count; i++) yield return this[i];
    }

    System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
}
