using Pal.Core.Exploration;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class SceneCoverCapacityTests
{
    [Fact]
    public void BuildPlan_keeps_all_2048_entries_and_rejects_one_more_cover()
    {
        var cells = new uint[16384];
        cells[(9 * 64 + 6) * 2 + 1] = 0x0100; // one raised tile, repeated for each actor at (224,144)
        var map = new SceneMap(1, cells, [new SceneFrame(0, 32, 15)]);
        var sprite = new SceneSprite(7, [new SceneFrame(0, 16, 24)]);
        var leader = new StaticLeader(160, 112, 0, 0, 0, 3, sprite);
        var covered = new SceneObject(1, 224, 144, 1, 0, 0, 7, 1, 0, 0, sprite);
        var actors = Enumerable.Range(1, 1024).Select(id => covered with { Id = (ushort)id }).ToArray();
        var uncovered = actors[^1] with { X = 112, Y = 80 };
        StaticScenePlan Build(IEnumerable<SceneObject> objects) => new StaticSceneRules(map, objects).BuildPlan(leader);

        Assert.DoesNotContain(Build([uncovered]).Commands, c => c.Source == SceneDrawSource.Cover);
        Assert.Equal(new SceneDrawCommand(SceneDrawSource.Cover, 1, 0, 192, 144, 167, 8),
            Assert.Single(Build([covered]).Commands, c => c.Source == SceneDrawSource.Cover));

        // 1 leader + 1024 distinct objects + 1023 covers; background commands use no sprite slots.
        var plan = Build(actors.Take(1023).Append(uncovered));
        Assert.Contains(plan.Commands, c => c.Source == SceneDrawSource.Background);
        var entries = plan.Commands.Where(c => c.Source != SceneDrawSource.Background).ToArray();
        Assert.Equal(2048, entries.Length);
        Assert.Single(entries, c => c.Source == SceneDrawSource.Leader);
        Assert.Equal(Enumerable.Range(1, 1024), entries.Where(c => c.Source == SceneDrawSource.Object).Select(c => c.ObjectId).Order());
        Assert.Equal(1023, entries.Count(c => c.Source == SceneDrawSource.Cover));

        // Same object count, but the last object's cover is now entry 2049.
        var error = Assert.Throws<InvalidOperationException>(() => Build(actors));
        Assert.Contains("2048", error.Message);
    }
}
