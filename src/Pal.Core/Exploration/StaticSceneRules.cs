namespace Pal.Core.Exploration;

public sealed class MissingSceneObjectFrameException : InvalidOperationException
{
    internal MissingSceneObjectFrameException(int objectId, int spriteId, int frameIndex)
        : base($"Object {objectId} sprite {spriteId} is missing frame {frameIndex}.") { }
}

// Pure static subset of SDLPal scene.c/map.c. Metadata is snapshotted; neither query advances state.
public sealed class StaticSceneRules
{
    private const int AnchorX = 160, AnchorY = 112;
    private readonly SceneMap map;
    private (int X, int Y) PartyOffset { get; init; } = (AnchorX, AnchorY);
    internal SceneMap Map => map;
    public int MapId => map.MapId;
    public IReadOnlyList<SceneObject> Objects { get; }

    public StaticSceneRules(SceneMap map, IEnumerable<SceneObject>? objects = null)
    {
        ArgumentNullException.ThrowIfNull(map);
        this.map = map;
        Objects = Array.AsReadOnly(objects?.ToArray() ?? []);
        if (Objects.Any(o => o.Id == 0) || Objects.Select(o => o.Id).Distinct().Count() != Objects.Count)
            throw new ArgumentException("Objects require unique global, one-based WORD IDs.", nameof(objects));
        if (Objects.Any(o => o.Sprite is not null && o.Sprite.SpriteId != o.SpriteNumber))
            throw new ArgumentException("An object's sprite identity must match its raw sprite number.", nameof(objects));
    }

    // PAL_Search: sample priority, then original object order; not distance or visibility.
    public SceneSearchMatch? FindSearchTarget(StaticLeader leader)
    {
        if (leader.Direction is < 0 or > 3) throw new ArgumentOutOfRangeException(nameof(leader));
        int x = leader.X, y = leader.Y;
        int ox = leader.Direction is 2 or 3 ? 16 : -16;
        int oy = leader.Direction is 0 or 3 ? 8 : -8;
        var samples = new (int X, int Y)[13];
        samples[0] = (x, y);
        for (int i = 0; i < 4; i++)
        {
            samples[i * 3 + 1] = (Pack(x + ox), Pack(y + oy));
            samples[i * 3 + 2] = (Pack(x), Pack(y + oy * 2));
            samples[i * 3 + 3] = (Pack(x + ox * 2), Pack(y));
            x += ox; y += oy;
        }
        for (int i = 0; i < samples.Length; i++)
        {
            var point = samples[i];
            foreach (var obj in Objects)
                if (obj.State > 0 && obj.TriggerMode < 4 && obj.TriggerMode * 6 - 4 > i &&
                    point.X / 32 == obj.X / 32 && point.Y / 16 == obj.Y / 16 &&
                    (point.X % 32 != 0) == (obj.X % 32 != 0))
                    return new(obj.Id, i);
        }
        return null;
    }

    /// <summary>Replaces the object set (host world wiring); ids are the caller's contract.</summary>
    public StaticSceneRules WithObjects(IEnumerable<SceneObject> objects) =>
        new(map, objects) { PartyOffset = PartyOffset };

    private StaticSceneRules(StaticSceneRules source, int x, int y)
    {
        map = source.map;
        Objects = source.Objects;
        PartyOffset = (x, y);
    }

    internal StaticSceneRules WithPartyOffset(int x, int y) =>
        PartyOffset == (x, y) ? this : new(this, x, y);

    // Returns the complete draw order, including background and repeated cover tiles.
    // Missing required frames or more than 2048 sprite/cover entries fail, never substitute/truncate.
    public StaticScenePlan BuildPlan(StaticLeader leader) => BuildPlan(leader,
        unchecked((ushort)(leader.Direction * (leader.WalkFramesWord == 0 ? 3 : leader.WalkFramesWord))));

    public StaticScenePlan BuildPlan(StaticLeader leader, int leaderFrameIndex) =>
        BuildPlan(leader, leaderFrameIndex, extraPartyActors: null, anchorX: AnchorX, anchorY: AnchorY);

    public StaticScenePlan BuildPlan(StaticLeader leader, int leaderFrameIndex,
        IReadOnlyList<PartyRenderActor>? extraPartyActors, int anchorX, int anchorY) =>
        BuildPlan(leader, leaderFrameIndex, extraPartyActors, anchorX, anchorY, previousPlan: null);

    public StaticScenePlan BuildPlan(StaticLeader leader, int leaderFrameIndex,
        IReadOnlyList<PartyRenderActor>? extraPartyActors, int anchorX = AnchorX, int anchorY = AnchorY,
        StaticScenePlan? previousPlan = null)
    {
        if (leader.Direction is < 0 or > 3 || leader.StepPhase is < 0 or > 3)
            throw new ArgumentOutOfRangeException(nameof(leader), "Direction and step phase must be 0..3.");
        int cameraX = unchecked((short)(leader.X - anchorX));
        int cameraY = unchecked((short)(leader.Y - anchorY));
        int frameIndex = leaderFrameIndex;
        var inputs = new SceneForegroundInputs(leader, frameIndex, anchorX, anchorY, Objects, extraPartyActors ?? []);
        if (previousPlan?.Commands is SceneDrawLayers layers && layers.Batch.Window.Map == map && layers.Inputs.Matches(inputs))
            return new(cameraX, cameraY, frameIndex, leader.StepPhase, layers);

        var frame = leader.Sprite.Frames.TryGetValue(frameIndex, out var found) ? found
            : throw new InvalidOperationException($"Leader sprite {leader.Sprite.SpriteId} is missing frame {frameIndex}.");
        var sprites = new List<Pending>();
        AddSprite(sprites, new(SceneDrawSource.Leader, leader.Sprite.SpriteId, frame,
            Pack(anchorX - frame.Width / 2), Pack(anchorY + leader.Layer + 10), leader.Layer + 6));
        AddCover(sprites, sprites[^1], cameraX, cameraY, leader.IsIntermediateSample);
        if (extraPartyActors is not null)
        {
            // The host may refill its actor list. Keep exactly the ordered poses used to build this batch.
            inputs = inputs with { Party = Array.AsReadOnly(extraPartyActors.ToArray()) };
            foreach (var actor in inputs.Party)
            {
                if (!actor.Sprite.Frames.TryGetValue(actor.FrameIndex, out var actorFrame))
                    throw new InvalidOperationException($"Party/follower sprite {actor.SpriteId} is missing frame {actor.FrameIndex}.");
                int left = Pack(actor.X) - cameraX - actorFrame.Width / 2;
                int sortY = Pack(actor.Y) - cameraY + actor.Layer + 10;
                AddSprite(sprites, new(SceneDrawSource.Leader, actor.SpriteId, actorFrame,
                    Pack(left), Pack(sortY), actor.Layer + 6));
                AddCover(sprites, sprites[^1], cameraX, cameraY, leader.IsIntermediateSample);
            }
        }
        foreach (var obj in Objects)
        {
            if (SceneForegroundInputs.DrawableSprite(obj) is not { } sprite) continue;
            int current = obj.CurrentFrame;
            if (obj.SpriteFrames == 3)
            {
                if (current == 2) current = 0;
                if (current == 3) current = 2;
            }
            int index = obj.Direction * obj.SpriteFrames + current;
            if (!sprite.Frames.TryGetValue(index, out var objectFrame))
                throw new MissingSceneObjectFrameException(obj.Id, sprite.SpriteId, index);
            int x = Pack(obj.X) - cameraX - objectFrame.Width / 2;
            int y = Pack(obj.Y) - cameraY + obj.Layer * 8 + 9;
            int vy = y - objectFrame.Height - obj.Layer * 8 + 2;
            if (x >= 320 || x < -objectFrame.Width || vy >= 200 || vy < -objectFrame.Height) continue;
            AddSprite(sprites, new(SceneDrawSource.Object, sprite.SpriteId, objectFrame,
                Pack(x), Pack(y), obj.Layer * 8 + 2, obj.Id));
            AddCover(sprites, sprites[^1], cameraX, cameraY);
        }
        var foreground = sprites.OrderBy(s => s.SortY).Select(s => new SceneDrawCommand(s.Source,
            s.ResourceId, s.Frame.Index, s.Left, Pack(s.SortY - s.Frame.Height - s.Layer), s.SortY, s.Layer, s.ObjectId));
        var window = (Map: map, Left: cameraX / 32 - 1, Right: (cameraX + 320) / 32 + 2,
            Top: cameraY / 16 - 1, Bottom: (cameraY + 200) / 16 + 2);
        StaticScenePlan Compose(SceneBackgroundBatch batch) => new(cameraX, cameraY, frameIndex, leader.StepPhase,
            new SceneDrawLayers(batch, cameraX, cameraY, inputs, foreground));
        if (previousPlan?.Commands is SceneDrawLayers previous && previous.Batch.Window == window)
            return Compose(previous.Batch);

        var commands = new List<SceneDrawCommand>();
        for (int layer = 0; layer < 2; layer++)
        for (int y = window.Top; y < window.Bottom; y++)
        for (int h = 0; h < 2; h++)
        for (int x = window.Left; x < window.Right; x++)
        {
            var tile = Tile(x, y, h, layer);
            if (tile is null && layer == 0) tile = Tile(0, 0, 0, 0);
            if (tile is null) continue;
            int left = Pack(x * 32 + h * 16 - 16 - cameraX);
            int top = Pack(y * 16 + h * 8 - 8 - cameraY);
            commands.Add(new(SceneDrawSource.Background, map.MapId, tile.Index, left, top, top, layer));
        }
        return Compose(new SceneBackgroundBatch(window, commands.AsReadOnly(), cameraX, cameraY));
    }

    // Keep the reference's five-candidate scan, C division/remainder, BYTE queries and duplicates.
    private void AddCover(List<Pending> sprites, Pending actor, int cameraX, int cameraY, bool intermediate = false)
    {
        int sx = cameraX + actor.Left - actor.Layer / 2;
        int sy = cameraY + actor.SortY - actor.Layer;
        int sh = sx % 32 != 0 ? 1 : 0;
        int firstX = (sx - actor.Frame.Width / 2) / 32;
        int lastX = (sx + actor.Frame.Width / 2) / 32;
        int firstY = (sy - actor.Frame.Height - 15) / 16;
        int lastY = sy / 16;
        bool fillGaps = intermediate && sh == 0;
        int dx = 0, dy = 0, dh = 0;
        for (int y = firstY; y <= lastY; y++)
        {
            for (int x = firstX; x <= lastX; x++)
            for (int i = x == firstX ? 0 : 3; i < 5; i++)
            {
                switch (i)
                {
                    case 0: dx = x; dy = y; dh = sh; break;
                    case 1: dx = x - 1; break;
                    case 2: dx = sh != 0 ? x : x - 1; dy = sh != 0 ? y + 1 : y; dh = 1 - sh; break;
                    case 3: dx = x + 1; dy = y; dh = sh; break;
                    case 4: dx = sh != 0 ? x + 1 : x; dy = sh != 0 ? y + 1 : y; dh = 1 - sh; break;
                }
                AddCandidate(dx, dy, dh, requireOverlap: false);
            }

            // At sh == 0 case 4 stops at lastX. Draw the missing half tile before
            // the next row's whole tiles: equal depths keep insertion order.
            if (fillGaps)
                AddCandidate(lastX + 1, y, 1, requireOverlap: true);
        }

        if (fillGaps)
        {
            for (int x = firstX; x <= lastX + 1; x++)
                AddCandidate(x, lastY + 1, 0, requireOverlap: true);
        }

        void AddCandidate(int x, int y, int half, bool requireOverlap)
        {
            for (int layer = 0; layer < 2; layer++)
            {
                var tile = Tile(x, y, half, layer);
                int height = TileHeight(x, y, half, layer);
                if (tile is null || height <= 0 || (y + height) * 16 + half * 8 < sy) continue;
                int left = Pack(x * 32 + half * 16 - 16 - cameraX);
                int bottom = y * 16 + half * 8 + 7 - cameraY;
                int sortY = Pack(bottom + layer + height * 8);
                if (requireOverlap && (sortY < actor.SortY
                    || left >= actor.Left + actor.Frame.Width || left + tile.Width <= actor.Left
                    || bottom - tile.Height >= actor.SortY - actor.Layer
                    || bottom <= actor.SortY - actor.Layer - actor.Frame.Height)) continue;
                AddSprite(sprites, new(SceneDrawSource.Cover, map.MapId, tile, left, sortY, height * 8 + layer));
            }
        }
    }

    private int TileHeight(int x, int y, int h, int layer)
    {
        x = unchecked((byte)x); y = unchecked((byte)y); h = unchecked((byte)h);
        if (x >= 64 || y >= 128 || h > 1) return 0;
        var cell = new SceneMapCell(map.RawCells[(y * 64 + x) * 2 + h]);
        return layer == 0 ? cell.BottomHeight : cell.TopHeight;
    }

    private SceneFrame? Tile(int x, int y, int h, int layer)
    {
        x = unchecked((byte)x); y = unchecked((byte)y); h = unchecked((byte)h);
        if (x >= 64 || y >= 128 || h > 1) return null;
        var cell = new SceneMapCell(map.RawCells[(y * 64 + x) * 2 + h]);
        int index = layer == 0 ? cell.BottomFrame : cell.TopFrame;
        if (index < 0) return null;
        return map.TileFrames.TryGetValue(index, out var frame) ? frame
            : throw new InvalidOperationException($"Map {map.MapId} is missing tile frame {index}.");
    }

    private static void AddSprite(List<Pending> sprites, Pending sprite)
    {
        if (sprites.Count >= 2048)
            throw new InvalidOperationException("The scene sprite/cover list exceeds 2048 entries.");
        sprites.Add(sprite);
    }

    private static int Pack(int value) => unchecked((short)value);
    private sealed record Pending(SceneDrawSource Source, int ResourceId, SceneFrame Frame,
        int Left, int SortY, int Layer, int ObjectId = 0);

    // Targets pack through PAL_XY/signed SHORT; map queries convert to BYTE.
    // selfObjectId is the global one-based object ID, not its index in this scene's list.
    public bool IsBlocked(int worldX, int worldY, bool checkRange = true, bool checkObjects = true, ushort selfObjectId = 0)
    {
        int px = unchecked((short)worldX), py = unchecked((short)worldY);
        int x = px / 32, y = py / 16, h = 0;
        int blockX = Pack(PartyOffset.X) / 32, blockY = Pack(PartyOffset.Y) / 16;
        // scene.c intentionally compares y with 2048 - blockY - 1 (not the map row count).
        if (checkRange && (x < blockX || x >= 2048 / 32 - blockX - 1 || y < blockY || y >= 2048 - blockY - 1))
            return true;

        int xr = px % 32, yr = py % 16;
        if (xr + yr * 2 >= 16)
        {
            if (xr + yr * 2 >= 48) { x++; y++; }
            else if (32 - xr + yr * 2 < 16) x++;
            else if (32 - xr + yr * 2 < 48) h = 1;
            else y++;
        }
        x = unchecked((byte)x);
        y = unchecked((byte)y);
        if (x >= 64 || y >= 128 || new SceneMapCell(map.RawCells[(y * 64 + x) * 2 + h]).Blocked)
            return true;
        return checkObjects && Objects.Any(o => o.Id != selfObjectId && o.State >= 2 &&
            Math.Abs(o.X - px) + Math.Abs(o.Y - py) * 2 < 16);
    }
}
