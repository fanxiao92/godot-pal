using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Pal.Core.Exploration;
using Pal.Core.Events;

namespace Pal.Core.Save;

/// <summary>The prepared-content closure for a single-scene world-domain restore (used by the
/// frozen M6 story-profile host until M8-7 wires the full campaign host).</summary>
public sealed record PlayerSaveWorldRestoreContent(
    int SceneId,
    StaticSceneRules SceneRules,
    StaticLeader LeaderIdentity,
    IReadOnlySet<int>? ValidFollowerSprites = null,
    IReadOnlySet<int>? ValidMapIds = null);

/// <summary>The prepared-content closure for a full multi-scene campaign restore (M8-5 / M8-7):
/// static campaign baseline (scenes + global event-object pool), active scene's static rules,
/// leader static identity, valid map IDs closure, and valid follower MGO sprite IDs closure.</summary>
public sealed record PlayerSaveCampaignRestoreContent(
    CampaignWorldDefinition Campaign,
    StaticSceneRules ActiveSceneRules,
    StaticLeader LeaderIdentity,
    IReadOnlySet<int> ValidMapIds,
    IReadOnlySet<int> ValidFollowerSprites);

/// <summary>The world-domain restore candidate: freshly constructed <see cref="DynamicEventWorld"/>
/// seeded from static baseline + sparse-delta overlay, plus the rebuilt
/// <see cref="ExplorationSession"/> view and optional <see cref="TriggerMusicState"/>.</summary>
public sealed record PlayerSaveWorldRestoreCandidate(
    StaticSceneRules Rules,
    DynamicEventWorld World,
    ExplorationSession Exploration,
    TriggerMusicState? Music);

/// <summary>M8-5 (#289; upgraded from M6-C #226): world-domain restore plan supporting both
/// single-scene sparse-delta restore (<see cref="BuildWorld"/>) and full cross-scene campaign
/// restore (<see cref="BuildCampaignWorld"/>). Seeds the static baseline first, then overlays
/// sparse-delta <c>$.world.objects</c> and <c>$.world.sceneScripts</c> (with mutable <c>mapId</c>),
/// validates <c>sceneId</c>, <c>followers</c>, and cross-scene object/map closures fail-closed
/// before constructing any owner, and zeroes transient <c>ScreenWaveProgression</c>.</summary>
public static class PlayerSaveWorldRestorePlan
{
    /// <summary>Builds a single-scene world-domain candidate from one decoded v2 snapshot by
    /// seeding <paramref name="content"/>'s static baseline first and overlaying the sparse-delta
    /// objects, retained script slots, and v2 control/follower/trail state.</summary>
    public static PlayerSaveWorldRestoreCandidate BuildWorld(PlayerSaveV2 save,
        PlayerSaveWorldRestoreContent content, PlayerSaveRestoreCandidate roles,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(roles);
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(typeof(PlayerSaveWorldRestorePlan).FullName!);
        try
        {
            ValidateSingleSceneClosure(save, content);
        }
        catch (InvalidDataException)
        {
            SaveLog.SaveWorldRestoreRejected(logger, "single-scene", save.World.SceneId, "closure_validation_failed");
            throw;
        }
        var saved = save.World;

        var leader = content.LeaderIdentity with
        {
            X = saved.Leader.X,
            Y = saved.Leader.Y,
            Direction = saved.Leader.Direction,
            Layer = (ushort)saved.Leader.Layer,
            StepPhase = saved.Leader.StepPhase,
        };
        var currentRow = saved.SceneScripts.Single(row => row.SceneId == saved.SceneId);

        var world = DynamicEventWorld.ForHost(content.SceneRules, leader, saved.SceneId,
            currentRow.OnEnterEntry, currentRow.OnTeleportEntry, roles.Roles, roles.PartyRoleIds,
            loggerFactory: loggerFactory);

        ApplyWorldOverlays(world, save);

        var restoredRules = content.SceneRules.WithObjects(world.Objects.Select(DynamicEventSession.ObjectView));
        var exploration = new ExplorationSession(restoredRules, leader);

        SaveLog.SaveWorldRestoreBuilt(logger, "single-scene", saved.SceneId, saved.Objects.Count, saved.SceneScripts.Count);
        return new(restoredRules, world, exploration,
            saved.Music is { } music ? new TriggerMusicState(music.MusicId, music.Mode) : null);
    }

    /// <summary>Builds a full multi-scene campaign world-domain candidate from one decoded v2
    /// snapshot: validates sceneId, followers, and cross-scene object/scene/map closures fail-closed,
    /// seeds the static campaign baseline first, then overlays sparse-delta objects across all
    /// scenes, retained sceneScripts (including 0x0099 mapId), objectScripts, and v2 control/trail
    /// domains.</summary>
    public static PlayerSaveWorldRestoreCandidate BuildCampaignWorld(PlayerSaveV2 save,
        PlayerSaveCampaignRestoreContent content, PlayerSaveRestoreCandidate roles,
        ILoggerFactory? loggerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(save);
        ArgumentNullException.ThrowIfNull(content);
        ArgumentNullException.ThrowIfNull(roles);
        var logger = (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger(typeof(PlayerSaveWorldRestorePlan).FullName!);
        try
        {
            ValidateCampaignClosure(save, content);
        }
        catch (InvalidDataException)
        {
            SaveLog.SaveWorldRestoreRejected(logger, "campaign", save.World.SceneId, "closure_validation_failed");
            throw;
        }
        var saved = save.World;

        var leader = content.LeaderIdentity with
        {
            X = saved.Leader.X,
            Y = saved.Leader.Y,
            Direction = saved.Leader.Direction,
            Layer = (ushort)saved.Leader.Layer,
            StepPhase = saved.Leader.StepPhase,
        };

        var world = DynamicEventWorld.ForCampaignRestore(
            content.Campaign.Scenes,
            content.Campaign.AllObjects,
            leader,
            saved.SceneId,
            roles.Roles,
            roles.PartyRoleIds,
            content.ActiveSceneRules,
            content.Campaign.PlayerSpriteNumbers,
            loggerFactory);

        ApplyWorldOverlays(world, save);

        var restoredRules = content.ActiveSceneRules.WithObjects(world.Objects.Select(DynamicEventSession.ObjectView));
        var exploration = new ExplorationSession(restoredRules, leader);

        SaveLog.SaveWorldRestoreBuilt(logger, "campaign", saved.SceneId, saved.Objects.Count, saved.SceneScripts.Count);
        return new(restoredRules, world, exploration,
            saved.Music is { } music ? new TriggerMusicState(music.MusicId, music.Mode) : null);
    }

    private static void ApplyWorldOverlays(DynamicEventWorld world, PlayerSaveV2 save)
    {
        var saved = save.World;
        foreach (var role in save.Roles)
        {
            if (role.SpriteNum is { } spriteNum)
                world.RestorePlayerSprite(role.RoleId, spriteNum);
        }

        foreach (var row in saved.Objects)
        {
            var obj = world.Find(row.ObjectId)
                ?? throw new InvalidDataException($"$.world.objects.objectId: event object {row.ObjectId} is not in the prepared closure.");
            obj.X = row.X;
            obj.Y = row.Y;
            if (row.Layer is { } layer)
                obj.Layer = layer;
            obj.Direction = row.Direction;
            obj.CurrentFrame = row.CurrentFrame;
            obj.State = row.State;
            obj.VanishTime = row.VanishTime;
            obj.TriggerMode = row.TriggerMode;
            obj.TriggerEntry = row.TriggerEntry;
            obj.AutoEntry = row.AutoEntry;
            obj.AutoIdleCount = row.AutoIdleCount;
            obj.TriggerIdleCount = row.TriggerIdleCount;
        }

        foreach (var row in saved.SceneScripts)
            world.RestoreSceneRow(row.SceneId, row.MapId, row.OnEnterEntry, row.OnTeleportEntry);
        foreach (var row in saved.ObjectScripts)
            world.SetObjectScript(row.ObjectId, row.Entry, row.SlotIndex);

        world.PartyOffsetX = saved.PartyOffsetX ?? PlayerSaveWorld.DefaultPartyOffsetX;
        world.PartyOffsetY = saved.PartyOffsetY ?? PlayerSaveWorld.DefaultPartyOffsetY;
        world.Battlefield = saved.Battlefield;
        world.Audio.RestoreFromSave(saved.Music, saved.BattleMusic);
        world.CollectValue = saved.CollectValue;
        world.ScreenWave = saved.ScreenWave;
        world.ScreenWaveProgression = 0; // sWaveProgression is transient and always zeroed on load.
        world.ChaseRange = saved.ChaseRange;
        world.ChaseSpeedChangeCycles = saved.ChaseSpeedChangeCycles;
        world.NightPalette = saved.NightPalette;
        world.Followers = Array.AsReadOnly(saved.Followers.ToArray());
        world.RestorePartyTrail(saved.Trail.Select(slot => new PartyTrailSlot(slot.X, slot.Y, slot.Direction)).ToArray());
        world.EnteringScene = false;
    }

    private static void ValidateSingleSceneClosure(PlayerSaveV2 save, PlayerSaveWorldRestoreContent content)
    {
        if (content.SceneId != save.World.SceneId)
            throw new InvalidDataException($"$.world.sceneId: the prepared content closure rebuilds scene {content.SceneId}; saved scene {save.World.SceneId} is not rebuildable from this closure.");
        if (save.World.SceneScripts.All(row => row.SceneId != save.World.SceneId))
            throw new InvalidDataException($"$.world.sceneScripts: the current scene {save.World.SceneId}'s retained script row is required by a real capture.");
        if (content.ValidMapIds is not null)
        {
            foreach (var row in save.World.SceneScripts)
                if (row.MapId != 0 && !content.ValidMapIds.Contains(row.MapId))
                    throw new InvalidDataException($"$.world.sceneScripts.mapId: map {row.MapId} for scene {row.SceneId} is not in the prepared map closure.");
        }
        if (content.ValidFollowerSprites is not null)
        {
            foreach (int follower in save.World.Followers)
                if (!content.ValidFollowerSprites.Contains(follower))
                    throw new InvalidDataException($"$.world.followers: follower sprite {follower} is not in the prepared follower closure.");
        }
        var prepared = content.SceneRules.Objects.Select(o => (int)o.Id).ToHashSet();
        foreach (var row in save.World.Objects)
            if (!prepared.Contains(row.ObjectId))
                throw new InvalidDataException($"$.world.objects.objectId: event object {row.ObjectId} is not in the prepared scene closure.");
    }

    private static void ValidateCampaignClosure(PlayerSaveV2 save, PlayerSaveCampaignRestoreContent content)
    {
        var scenesById = content.Campaign.Scenes.ToDictionary(s => s.SceneId);
        if (!scenesById.TryGetValue(save.World.SceneId, out var targetScene))
            throw new InvalidDataException($"$.world.sceneId: scene {save.World.SceneId} is not in the prepared campaign scene table.");

        foreach (var row in save.World.SceneScripts)
        {
            if (!scenesById.TryGetValue(row.SceneId, out var baselineScene))
                throw new InvalidDataException($"$.world.sceneScripts.sceneId: scene {row.SceneId} is not in the prepared campaign scene table.");
            if (row.MapId != baselineScene.MapId && !content.ValidMapIds.Contains(row.MapId))
                throw new InvalidDataException($"$.world.sceneScripts.mapId: map {row.MapId} for scene {row.SceneId} is not in the prepared map closure.");
        }

        int effectiveMapId = save.World.SceneScripts.FirstOrDefault(r => r.SceneId == save.World.SceneId)?.MapId ?? targetScene.MapId;
        if (!content.ValidMapIds.Contains(effectiveMapId))
            throw new InvalidDataException($"$.world.sceneScripts.mapId: active scene {save.World.SceneId} map {effectiveMapId} is not in the prepared map closure.");
        if (content.ActiveSceneRules.MapId != effectiveMapId)
            throw new InvalidDataException($"$.world.sceneScripts.mapId: active scene rules carry map {content.ActiveSceneRules.MapId}, expected {effectiveMapId} for scene {save.World.SceneId}.");

        var allPreparedObjectIds = content.Campaign.AllObjects.Select(o => (int)o.Id).ToHashSet();
        foreach (var row in save.World.Objects)
            if (!allPreparedObjectIds.Contains(row.ObjectId))
                throw new InvalidDataException($"$.world.objects.objectId: event object {row.ObjectId} is not in the prepared campaign object closure.");

        foreach (int follower in save.World.Followers)
            if (!content.ValidFollowerSprites.Contains(follower))
                throw new InvalidDataException($"$.world.followers: follower sprite {follower} is not in the prepared follower closure.");
    }
}
