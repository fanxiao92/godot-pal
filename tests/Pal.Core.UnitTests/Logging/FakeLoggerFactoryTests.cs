using Microsoft.Extensions.Logging;
using Pal.Tests.Fixtures;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class FakeLoggerFactoryTests
{
    [Fact]
    public void CapturesStructuredLogEventsWithCategoryLevelEventIdMessageAndProperties()
    {
        using var factory = new FakeLoggerFactory();
        var logger = factory.CreateLogger<FakeLoggerFactoryTests>();

        logger.LogInformation(new EventId(0, "SceneLoaded"), "Loaded scene {SceneId} with {Count} actors", 12, 4);

        var entry = Assert.Single(factory.Events);
        Assert.Equal(typeof(FakeLoggerFactoryTests).FullName, entry.Category);
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Equal("SceneLoaded", entry.EventId.Name);
        Assert.Equal("Loaded scene 12 with 4 actors", entry.Message);
        Assert.Null(entry.Exception);
        Assert.Equal(12, entry.Properties["SceneId"]);
        Assert.Equal(4, entry.Properties["Count"]);
    }

    [Fact]
    public void RespectsMinimumLevelClearAndDispose()
    {
        var factory = new FakeLoggerFactory { MinimumLevel = LogLevel.Warning };
        var logger = factory.CreateLogger("Pal.TestCategory");

        Assert.False(logger.IsEnabled(LogLevel.Information));
        Assert.True(logger.IsEnabled(LogLevel.Warning));

        logger.LogInformation("Ignored info");
        var ex = new InvalidOperationException("boom");
        logger.LogError(ex, "Failed step {Step}", "Load");

        var entry = Assert.Single(factory.Events);
        Assert.Equal("Pal.TestCategory", entry.Category);
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Same(ex, entry.Exception);
        Assert.Equal("Load", entry.Properties["Step"]);

        factory.Clear();
        Assert.Empty(factory.Events);

        Assert.False(factory.IsDisposed);
        factory.Dispose();
        Assert.True(factory.IsDisposed);
    }
}
