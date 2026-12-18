using Pal.Core.Menu;
using Xunit;

namespace Pal.Core.UnitTests;

public sealed class MenuFrameInputLatchTests
{
    [Fact]
    public void Empty_latch_returns_null()
    {
        var latch = default(MenuFrameInputLatch);

        Assert.False(latch.HasAny);
        Assert.Null(latch.ConsumeNext());
    }

    [Fact]
    public void Repeated_same_key_in_one_frame_collapses_into_single_consumption()
    {
        var latch = default(MenuFrameInputLatch);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Record(ExplorationMenuKey.Cancel);

        Assert.True(latch.HasAny);
        Assert.Equal(ExplorationMenuKey.Cancel, latch.ConsumeNext());
        Assert.False(latch.HasAny);
        Assert.Null(latch.ConsumeNext());
    }

    [Fact]
    public void Same_frame_cancel_and_confirm_prefers_cancel_and_clears_latch()
    {
        var latch = default(MenuFrameInputLatch);
        latch.Record(ExplorationMenuKey.Confirm);
        latch.Record(ExplorationMenuKey.Cancel);

        Assert.Equal(ExplorationMenuKey.Cancel, latch.ConsumeNext());
        Assert.Null(latch.ConsumeNext());
    }

    [Fact]
    public void Same_frame_multiple_keys_follow_sdlpal_read_menu_priority()
    {
        // ui.c PAL_ReadMenu: (Down | Right) -> (Up | Left) -> Menu (Cancel) -> Search (Confirm)
        var latch = default(MenuFrameInputLatch);
        latch.Record(ExplorationMenuKey.Confirm);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Record(ExplorationMenuKey.Left);
        latch.Record(ExplorationMenuKey.Up);
        latch.Record(ExplorationMenuKey.Right);
        latch.Record(ExplorationMenuKey.Down);

        Assert.Equal(ExplorationMenuKey.Down, latch.ConsumeNext());
        Assert.False(latch.HasAny);

        latch.Record(ExplorationMenuKey.Confirm);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Record(ExplorationMenuKey.Up);
        latch.Record(ExplorationMenuKey.Right);
        Assert.Equal(ExplorationMenuKey.Right, latch.ConsumeNext());

        latch.Record(ExplorationMenuKey.Confirm);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Record(ExplorationMenuKey.Left);
        latch.Record(ExplorationMenuKey.Up);
        Assert.Equal(ExplorationMenuKey.Up, latch.ConsumeNext());

        latch.Record(ExplorationMenuKey.Confirm);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Record(ExplorationMenuKey.Left);
        Assert.Equal(ExplorationMenuKey.Left, latch.ConsumeNext());
    }

    [Theory]
    [InlineData(ExplorationMenuKey.PageUp, ExplorationMenuKey.PageDown)]
    [InlineData(ExplorationMenuKey.PageDown, ExplorationMenuKey.Home)]
    [InlineData(ExplorationMenuKey.Home, ExplorationMenuKey.End)]
    [InlineData(ExplorationMenuKey.End, ExplorationMenuKey.Cancel)]
    public void Grid_navigation_takes_one_step_and_discards_lower_priority_keys(
        ExplorationMenuKey navigation, ExplorationMenuKey other)
    {
        var latch = default(MenuFrameInputLatch);
        latch.Record(other);
        latch.Record(navigation);
        latch.Record(ExplorationMenuKey.Confirm);

        Assert.Equal(navigation, latch.ConsumeNext());
        Assert.Null(latch.ConsumeNext());

        latch.Record(navigation);
        latch.Record(ExplorationMenuKey.Left);
        Assert.Equal(ExplorationMenuKey.Left, latch.ConsumeNext());
        Assert.False(latch.HasAny);
    }

    [Fact]
    public void Clear_discards_recorded_keys()
    {
        var latch = default(MenuFrameInputLatch);
        latch.Record(ExplorationMenuKey.Down);
        latch.Record(ExplorationMenuKey.Cancel);
        latch.Clear();

        Assert.False(latch.HasAny);
        Assert.Null(latch.ConsumeNext());
    }
}
