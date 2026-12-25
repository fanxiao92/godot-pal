using System.Runtime.InteropServices;
using Pal.Build.Tests.Fixtures;
using Xunit;

namespace Pal.Build.Tests;

public sealed class FixtureDirectoryTests
{
    [Fact]
    public void FixtureDirectory_CannotAdoptAnArbitraryRoot()
    {
        Assert.Null(typeof(FixtureDirectory).GetConstructor([typeof(string)]));
    }

    [Fact]
    public void LinkedRepo_UsesOwnedTestDirectoryAndUnlinksBeforeDeleting()
    {
        string root;
        using (var repo = FakeRepoFixture.CreateWithLinks())
        {
            root = repo.RootDir;
            Assert.Equal(Path.Combine(PalCliProcessRunner.FindRepositoryRoot(), "tests"), Path.GetDirectoryName(root));
            var link = Path.Combine(repo.RepoDir, "nested", "link");
            repo.CreateDirectoryLink(link, repo.BinDir);
            var target = new DirectoryInfo(link).LinkTarget;
            Assert.NotNull(target);
            Assert.Equal(repo.BinDir, target);
        }
        Assert.False(Path.Exists(root));
    }

    [Fact]
    public void CreateDirectoryLink_RejectsCmdMetacharactersBeforeCreatingParents()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var owner = new FixtureDirectory();
        var parent = Path.Combine(owner.Root, "private-marker(dev)");
        var target = owner.CreateDirectory("target");
        Rejected(() => owner.CreateDirectoryLink(Path.Combine(parent, "link"), target));
        Assert.False(Path.Exists(parent));
    }

    [Fact]
    public void JunctionArgument_OnlyPassesSafeChildrenToCmd()
    {
        using var owner = new FixtureDirectory();
        var root = Path.Combine(owner.Root, "worktree (dev)");
        var relative = Path.Combine("nested", "link");
        Assert.Equal(relative, FixtureDirectory.JunctionArgument(root, Path.Combine(root, relative)));
        Assert.Equal("target", FixtureDirectory.JunctionArgument(root, Path.Combine(root, "target")));
        foreach (var c in "&|<>^%!\"()\t\n")
            Assert.Throws<ArgumentException>(() => FixtureDirectory.JunctionArgument(root, Path.Combine(root, $"child{c}name")));
        Assert.Throws<ArgumentException>(() => FixtureDirectory.JunctionArgument(root, Path.Combine(root, "..", "outside")));
    }

    [Fact]
    public void CreateDirectoryLink_RejectsSiblingAndTraversalBeforeCreatingParents()
    {
        using var owner = new FixtureDirectory();
        using var sibling = new FixtureDirectory();
        string parent = Path.Combine(sibling.Root, "private-marker");
        string target = Directory.CreateDirectory(Path.Combine(owner.Root, "target")).FullName;
        string escape = Path.Combine(owner.Root, "..", Path.GetFileName(sibling.Root), "private-marker", "link");
        Rejected(() => owner.CreateDirectoryLink(escape, target));
        Rejected(() => owner.CreateDirectoryLink(Path.Combine(parent, "link"), target));
        Rejected(() => owner.CreateDirectoryLink(Path.Combine(owner.Root, "link"), sibling.Root));
        Assert.False(Path.Exists(parent));
        Assert.False(Path.Exists(Path.Combine(owner.Root, "link")));
    }

    [Theory]
    [InlineData("root")]
    [InlineData("parent")]
    [InlineData("link")]
    [InlineData("objects")]
    public void Dispose_RejectsReplacedDirectoryOrLinkWithoutTouchingSentinels(string replace)
    {
        using var donor = new FixtureDirectory();
        using var owner = new FixtureDirectory();
        string target = Directory.CreateDirectory(Path.Combine(owner.Root, "target")).FullName;
        string parent = Directory.CreateDirectory(Path.Combine(owner.Root, "parent")).FullName;
        string link = Path.Combine(parent, "link");
        if (replace is "parent" or "link") owner.CreateDirectoryLink(link, target);
        string original = replace switch
        {
            "root" => owner.Root,
            "link" => link,
            "parent" => parent,
            _ => Directory.CreateDirectory(Path.Combine(owner.Root, ".git", "objects")).FullName,
        };
        var marker = Path.Combine(target, "private-marker");
        File.WriteAllText(marker, "owner");
        var saved = Path.Combine(donor.Root, "saved");
        Directory.Move(original, saved);
        try
        {
            WithSubstituteLink(donor, original, () =>
            {
                if (replace == "root")
                {
                    Rejected(() => owner.CreateDirectory("child"));
                    Rejected(() => owner.WriteText("new.gd", "unexpected"));
                    Assert.False(Path.Exists(Path.Combine(donor.Root, "target", "child")));
                    Assert.False(Path.Exists(Path.Combine(donor.Root, "target", "new.gd")));
                }
                Rejected(owner.Dispose);
            });
        }
        finally
        {
            Directory.Move(saved, original);
        }
        Assert.Equal("owner", File.ReadAllText(marker));
    }

    [Fact]
    public void CreateDirectoryLink_RejectsReplacedParentBeforeCreatingChildren()
    {
        using var donor = new FixtureDirectory();
        using var owner = new FixtureDirectory();
        var parent = Path.Combine(owner.Root, "parent");
        var target = Directory.CreateDirectory(Path.Combine(owner.Root, "target")).FullName;
        WithSubstituteLink(donor, parent, () =>
        {
            Rejected(() => owner.CreateDirectoryLink(Path.Combine(parent, "child", "link"), target));
            Rejected(() => owner.CreateDirectoryLink(Path.Combine(owner.Root, "link"), parent));
        });
        Assert.False(Path.Exists(Path.Combine(donor.Root, "target", "child")));
    }

    // Move only a fresh fixture's junction/symlink; restore it for its own scoped unlink.
    private static void WithSubstituteLink(FixtureDirectory donor, string destination, Action check)
    {
        var target = Directory.CreateDirectory(Path.Combine(donor.Root, "target")).FullName;
        var marker = Path.Combine(target, "private-marker");
        File.WriteAllText(marker, "donor");
        var source = Path.Combine(donor.Root, "substitute");
        donor.CreateDirectoryLink(source, target);
        Directory.Move(source, destination);
        try
        {
            check();
            Assert.Equal("donor", File.ReadAllText(marker));
        }
        finally
        {
            Directory.Move(destination, source);
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateHardLinkW(string link, string existing, IntPtr securityAttributes);

    [Fact]
    public void Dispose_RejectsHardLinkedGitObjectBeforeChangingAnyAttributes()
    {
        if (!OperatingSystem.IsWindows()) return;
        using var donor = new FixtureDirectory();
        using var owner = new FixtureDirectory();
        var objects = Directory.CreateDirectory(Path.Combine(owner.Root, ".git", "objects", "aa")).FullName;
        var first = Path.Combine(objects, "00");
        var last = Path.Combine(objects, "ff");
        var sentinel = Path.Combine(donor.Root, "private-marker");
        File.WriteAllText(first, "ordinary");
        File.WriteAllText(sentinel, "outside");
        Assert.True(CreateHardLinkW(last, sentinel, IntPtr.Zero));
        var original = File.GetAttributes(sentinel);
        try
        {
            File.SetAttributes(first, FileAttributes.ReadOnly);
            File.SetAttributes(sentinel, original | FileAttributes.ReadOnly);
            var firstBefore = File.GetAttributes(first);
            var outsideBefore = File.GetAttributes(sentinel);
            Assert.True((File.GetAttributes(last) & FileAttributes.ReadOnly) != 0);
            Rejected(owner.Dispose);
            Assert.Equal(firstBefore, File.GetAttributes(first));
            Assert.Equal(outsideBefore, File.GetAttributes(last));
            Assert.Equal(outsideBefore, File.GetAttributes(sentinel));
            Assert.Equal("ordinary", File.ReadAllText(first));
            Assert.Equal("outside", File.ReadAllText(sentinel));
        }
        finally
        {
            File.SetAttributes(sentinel, original);
            File.Delete(last);
        }
    }

    [Fact]
    public void RunProcess_GitAddKeepsTheSentinelIndexIntact()
    {
        using var sentinel = new FixtureDirectory();
        using var target = new FixtureDirectory();
        var env = new Dictionary<string, string?>
        {
            ["GIT_CEILING_DIRECTORIES"] = Path.GetDirectoryName(target.Root),
            ["GIT_CONFIG_NOSYSTEM"] = "1",
            ["GIT_CONFIG_GLOBAL"] = target.WriteText("empty.config", ""),
            ["GIT_INDEX_FILE"] = null,
        };

        string Git(FixtureDirectory repo, params string[] args)
        {
            var result = PalCliProcessRunner.RunProcess("git", args, repo.Root, env);
            Assert.Equal(0, result.ExitCode);
            return result.StdOut.TrimEnd('\r', '\n');
        }

        sentinel.WriteText("sentinel.txt", "sentinel");
        Git(sentinel, "init", "-b", "main");
        Git(sentinel, "add", "sentinel.txt");
        Assert.Equal("sentinel.txt", Git(sentinel, "ls-files"));
        var before = sentinel.ReadBytes(".git/index");

        target.WriteText("target.txt", "target");
        env["GIT_INDEX_FILE"] = Path.Combine(sentinel.Root, ".git", "index");
        Git(target, "init", "-b", "main");
        Assert.True(Directory.Exists(Path.Combine(target.Root, ".git", "objects")));
        Git(target, "add", "target.txt");
        Assert.True(before.AsSpan().SequenceEqual(sentinel.ReadBytes(".git/index")), "Synthetic sentinel index changed.");

        env["GIT_INDEX_FILE"] = null;
        Assert.Equal("target.txt", Git(target, "ls-files"));
        Assert.Equal("target", Git(target, "show", ":target.txt"));
        Assert.Equal("sentinel", Git(sentinel, "show", ":sentinel.txt"));
        var blob = Git(target, "rev-parse", ":target.txt");
        var relative = Path.Combine(".git", "objects", blob[..2], blob[2..]);
        Assert.True(File.Exists(Path.Combine(target.Root, relative)));
        Assert.False(File.Exists(Path.Combine(sentinel.Root, relative)));
    }

    [Fact]
    public void CreateProcessStartInfo_DropsGitRedirectsButKeepsDiscoveryBoundaryAndPath()
    {
        using var owner = new FixtureDirectory();
        string[] redirects =
        [
            "GIT_DIR", "GIT_WORK_TREE", "GIT_COMMON_DIR", "GIT_INDEX_FILE", "GIT_OBJECT_DIRECTORY",
            "GIT_ALTERNATE_OBJECT_DIRECTORIES", "GIT_CONFIG", "GIT_CONFIG_COUNT", "GIT_CONFIG_PARAMETERS",
            "GIT_SHALLOW_FILE", "GIT_TEMPLATE_DIR", "GIT_QUARANTINE_PATH",
        ];
        var env = redirects.ToDictionary(key => key, _ => (string?)owner.Root);
        env["GIT_CEILING_DIRECTORIES"] = owner.Root;
        env["PATH"] = owner.CreateDirectory("bin");
        var psi = PalCliProcessRunner.CreateProcessStartInfo("dotnet", [PalCliProcessRunner.CliDllPath], owner.Root, env);
        foreach (var key in redirects) Assert.False(psi.Environment.ContainsKey(key), key);
        Assert.Equal(owner.Root, psi.Environment["GIT_CEILING_DIRECTORIES"]);
        Assert.Equal(env["PATH"], psi.Environment["PATH"]);
    }

    [Fact]
    public void Dispose_CleansOrdinaryGitObjects()
    {
        string root;
        using (var owner = new FixtureDirectory())
        {
            root = owner.Root;
            File.WriteAllText(Path.Combine(root, "plain.txt"), "ordinary");
            Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["init", "-b", "main"], root).ExitCode);
            Assert.Equal(0, PalCliProcessRunner.RunProcess("git", ["add", "plain.txt"], root).ExitCode);
            var objects = Path.Combine(root, ".git", "objects");
            var file = Assert.Single(Directory.EnumerateFiles(objects, "*", SearchOption.AllDirectories));
            if (OperatingSystem.IsWindows()) File.SetAttributes(file, FileAttributes.ReadOnly);
        }
        Assert.False(Path.Exists(root));
    }

    [Fact]
    public void SharedFixture_RejectsWritesThroughReplacedOutputDirectory()
    {
        using var donor = new FixtureDirectory();
        using var owner = new FixtureDirectory();
        var output = owner.CreateDirectory("out");
        var saved = Path.Combine(owner.Root, "saved");
        Directory.Move(output, saved);
        WithSubstituteLink(donor, output, () =>
        {
            Rejected(() => owner.WriteText("out/private-marker", "overwrite"));
            Rejected(() => owner.CreateDirectory("out/child"));
            Rejected(() => owner.RequireEmptyDirectory(output));
            Rejected(() => owner.ReadBytes("out/private-marker"));
            Rejected(owner.Dispose);
        });
        Assert.False(Path.Exists(Path.Combine(donor.Root, "target", "child")));
    }

    private static void Rejected(Action action)
    {
        var error = Assert.Throws<AggregateException>(action);
        Assert.IsType<IOException>(Assert.Single(error.InnerExceptions));
        Assert.DoesNotContain("private-marker", error.ToString());
        Assert.DoesNotContain(PalCliProcessRunner.FindRepositoryRoot(), error.Message);
    }

    [Fact]
    public void FixtureDirectory_OwnsItsCleanupScope()
    {
        Assert.True(typeof(IDisposable).IsAssignableFrom(typeof(FixtureDirectory)));
    }
}
