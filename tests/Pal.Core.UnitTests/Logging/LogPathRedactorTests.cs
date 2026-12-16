using Pal.Core.Logging;
using Xunit;

namespace Pal.Core.UnitTests.Logging;

public sealed class LogPathRedactorTests
{
    [Fact]
    public void Redact_PreservesGodotVirtualUrisVerbatim()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: @"F:\Repos\godot-pal",
            externalAssetsRoot: @"F:\PalAssets",
            homeRoot: @"C:\Users\alice",
            caseInsensitive: true);

        Assert.Equal("res://Assets/Pal/World/manifest.tres", redactor.Redact("res://Assets/Pal/World/manifest.tres"));
        Assert.Equal("user://appsettings.logger.json", redactor.Redact("user://appsettings.logger.json"));
        Assert.Equal("USER://logs/godot.log", redactor.Redact("USER://logs/godot.log"));
    }

    [Fact]
    public void Redact_RelativizesWorktreeExternalAssetsAndHomeRoots()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: @"F:\Repos\godot-pal\",
            externalAssetsRoot: @"D:\Games\Pal98\",
            homeRoot: @"C:\Users\alice",
            caseInsensitive: true);

        Assert.Equal("<worktree>/src/Pal.Core/Logging/LogPathRedactor.cs",
            redactor.Redact(@"f:\repos\godot-pal\src\Pal.Core\Logging\LogPathRedactor.cs"));
        Assert.Equal("<worktree>", redactor.Redact(@"F:\Repos\godot-pal"));
        Assert.Equal("<external-assets>/pal-assets.pck", redactor.Redact(@"D:\Games\Pal98\pal-assets.pck"));
        Assert.Equal("<home>/.config/godot/settings.json", redactor.Redact(@"C:\Users\alice\.config\godot\settings.json"));
    }

    [Fact]
    public void Redact_PrefersMostSpecificNestedRoot()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: "/home/alice/repos/godot-pal",
            externalAssetsRoot: "/home/alice/repos/godot-pal/.artifacts/asset-packs",
            homeRoot: "/home/alice",
            caseInsensitive: false);

        Assert.Equal("<external-assets>/pal-assets.pck",
            redactor.Redact("/home/alice/repos/godot-pal/.artifacts/asset-packs/pal-assets.pck"));
        Assert.Equal("<worktree>/docs/adr/0018.md",
            redactor.Redact("/home/alice/repos/godot-pal/docs/adr/0018.md"));
        Assert.Equal("<home>/.local/share/godot/app_userdata",
            redactor.Redact("/home/alice/.local/share/godot/app_userdata"));
    }

    [Fact]
    public void Redact_DoesNotMatchPartialSiblingDirectoryNames()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: "/home/alice/godot-pal",
            externalAssetsRoot: "/data/pal",
            homeRoot: "/home/alice",
            caseInsensitive: false);

        Assert.Equal("/home/alice-work/file.txt", redactor.Redact("/home/alice-work/file.txt"));
        Assert.Equal("/data/pal-backup/abc.mkf", redactor.Redact("/data/pal-backup/abc.mkf"));
        Assert.Equal("<home>/godot-pal-wt/ticket-500/README.md", redactor.Redact("/home/alice/godot-pal-wt/ticket-500/README.md"));
    }

    [Fact]
    public void Redact_SupportsAdditionalExternalAssetRootsAndEmptyInputs()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: "/repo",
            externalAssetsRoot: "/packs",
            homeRoot: "/home/u",
            caseInsensitive: false,
            additionalExternalAssetRoots: ["/raw-mkf"]);

        Assert.Equal("<external-assets>/FBP.MKF", redactor.Redact("/raw-mkf/FBP.MKF"));
        Assert.Equal(string.Empty, redactor.Redact(null));
        Assert.Equal(string.Empty, redactor.Redact(string.Empty));
        Assert.Equal("relative/path.txt", redactor.Redact(@"relative\path.txt"));
    }

    [Fact]
    public void RedactText_RedactsEmbeddedHostPathsWithBothSeparators_AndPreservesGodotUris()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: @"F:\Repos\godot-pal",
            externalAssetsRoot: @"D:\Private\Pal98",
            homeRoot: @"C:\Users\alice",
            caseInsensitive: true);

        const string input =
            "Loaded 'F:\\Repos\\godot-pal\\src\\Pal.Core\\Logging\\LogPathRedactor.cs' and " +
            "pack D:/Private/Pal98/pal-assets.pck for C:\\Users\\alice\\AppData\\Local\\Godot " +
            "(res://Assets/Pal/World/manifest.tres, user://appsettings.logger.json, F:\\Repos\\godot-pal-wt\\other.cs).";

        var redacted = redactor.RedactText(input);

        Assert.Contains("'<worktree>/src/Pal.Core/Logging/LogPathRedactor.cs'", redacted, StringComparison.Ordinal);
        Assert.Contains("<external-assets>/pal-assets.pck", redacted, StringComparison.Ordinal);
        Assert.Contains("<home>/AppData/Local/Godot", redacted, StringComparison.Ordinal);
        Assert.Contains("res://Assets/Pal/World/manifest.tres", redacted, StringComparison.Ordinal);
        Assert.Contains("user://appsettings.logger.json", redacted, StringComparison.Ordinal);
        Assert.Contains(@"F:\Repos\godot-pal-wt\other.cs", redacted, StringComparison.Ordinal);
        Assert.DoesNotContain(@"C:\Users\alice", redacted, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(@"D:\Private\Pal98", redacted, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void RedactText_PrefersMostSpecificNestedRoot_AndHandlesExactRootAtSentenceEnd()
    {
        var redactor = new LogPathRedactor(
            worktreeRoot: "/home/alice/repos/godot-pal",
            externalAssetsRoot: "/home/alice/repos/godot-pal/.artifacts/asset-packs",
            homeRoot: "/home/alice",
            caseInsensitive: false);

        const string input = "Pack /home/alice/repos/godot-pal/.artifacts/asset-packs/pal-assets.pck under /home/alice/repos/godot-pal.";
        var redacted = redactor.RedactText(input);

        Assert.Equal("Pack <external-assets>/pal-assets.pck under <worktree>.", redacted);
    }
}
