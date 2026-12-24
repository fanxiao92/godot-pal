using System.Text;

namespace Pal.Tests.Fixtures;

// Only allocate fresh children of the repository's tests directory. Never adopt a caller's path.
internal class OwnedFixtureDirectory : IDisposable
{
    private bool _disposed;
    public string RepositoryRoot { get; }
    public string Root { get; }

    public OwnedFixtureDirectory()
    {
        try
        {
            var tests = new DirectoryInfo(AppContext.BaseDirectory);
            while (tests.Name != "tests") tests = tests.Parent ?? throw new DirectoryNotFoundException();
            RepositoryRoot = tests.Parent?.FullName ?? throw new DirectoryNotFoundException();
            RequireDirectory(RepositoryRoot);
            RequireDirectory(tests.FullName);
            RequireFile(Path.Combine(RepositoryRoot, "GodotPal.sln"));
            Root = Path.Combine(tests.FullName, $"pal-fixture-{Guid.NewGuid():N}");
            RequireAbsent(Root);
            Directory.CreateDirectory(Root);
            CheckRoot();
        }
        catch (Exception ex)
        {
            throw Failure("allocate", ex);
        }
    }

    public string CreateDirectory(string relative)
    {
        try
        {
            var path = NewPath(relative);
            Directory.CreateDirectory(path);
            CheckRoot();
            CheckChain(path);
            return path;
        }
        catch (Exception ex)
        {
            throw Failure("create directory in", ex);
        }
    }

    public string WriteText(string relative, string content)
    {
        try
        {
            var path = NewPath(relative);
            using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(Encoding.UTF8.GetBytes(content));
            return path;
        }
        catch (Exception ex)
        {
            throw Failure("write to", ex);
        }
    }

    private string NewPath(string relative)
    {
        CheckRoot();
        var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
        RequireChild(path);
        CheckChain(Path.GetDirectoryName(path)!);
        RequireAbsent(path);
        return path;
    }

    public void RequireEmptyDirectory(string path)
    {
        try
        {
            CheckRoot();
            RequireChild(path);
            CheckChain(path);
            if (Directory.EnumerateFileSystemEntries(path).Any()) throw new IOException();
        }
        catch (Exception ex)
        {
            throw Failure("verify output in", ex);
        }
    }

    public byte[] ReadBytes(string relative)
    {
        try
        {
            CheckRoot();
            var path = Path.Combine(Root, relative.Replace('/', Path.DirectorySeparatorChar));
            RequireChild(path);
            CheckChain(Path.GetDirectoryName(path)!);
            RequireFile(path);
            return File.ReadAllBytes(path);
        }
        catch (Exception ex)
        {
            throw Failure("read from", ex);
        }
    }

    protected void CheckRoot()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(OwnedFixtureDirectory));
        RequireDirectory(RepositoryRoot);
        RequireDirectory(Path.Combine(RepositoryRoot, "tests"));
        RequireDirectory(Root);
    }

    protected void RequireChild(string path)
    {
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.Ordinal) ||
            path != Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)))
            throw new ArgumentException();
        if (OperatingSystem.IsWindows() && path[(Root.Length + 1)..].Split(Path.DirectorySeparatorChar)
            .Any(part => part.EndsWith(' ') || part.EndsWith('.') || part.Contains(':')))
            throw new ArgumentException();
    }

    protected void CheckChain(string directory, bool create = false)
    {
        if (directory == Root) return;
        RequireChild(directory);
        var current = Root;
        foreach (var part in directory[(Root.Length + 1)..].Split(Path.DirectorySeparatorChar))
        {
            current = Path.Combine(current, part);
            if (create && IsAbsent(current)) Directory.CreateDirectory(current);
            RequireDirectory(current);
        }
    }

    private static void RequireDirectory(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != FileAttributes.Directory)
            throw new IOException();
    }

    private static void RequireFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new IOException();
    }

    private static bool IsAbsent(string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return false;
        }
        catch (FileNotFoundException)
        {
            return new DirectoryInfo(path).LinkTarget is null;
        }
    }

    protected static void RequireAbsent(string path)
    {
        if (!IsAbsent(path)) throw new IOException();
    }

    public void Dispose()
    {
        if (_disposed) return;
        try
        {
            CheckRoot();
            PrepareDeletion();
            CheckRoot();
            Directory.Delete(Root, recursive: true);
            _disposed = true;
        }
        catch (Exception ex)
        {
            throw Failure("clean", ex);
        }
    }

    protected virtual void PrepareDeletion() => InspectTree(new DirectoryInfo(Root));

    protected static void InspectTree(DirectoryInfo directory, Action<FileInfo>? inspect = null)
    {
        foreach (var entry in directory.EnumerateFileSystemInfos())
        {
            if ((entry.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException();
            if (entry is DirectoryInfo child) InspectTree(child, inspect);
            else if (entry is FileInfo file) inspect?.Invoke(file);
        }
    }

    protected static AggregateException Failure(string operation, Exception ex) =>
        new($"Failed to {operation} fixture directory.", new IOException(ex.GetType().Name));
}
