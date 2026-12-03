using Pal.Extract;
using Xunit;

namespace Pal.Extract.UnitTests;

public sealed class BattleUiSpriteArchiveTests
{
    [Fact]
    public void Ui_archive_is_registered_in_BattleImageExporter()
    {
        Assert.True(BattleImageExporter.IsKnownArchive("ui"));
        Assert.True(BattleImageExporter.IsKnownArchive("effect"));
    }
}
