using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using Pal.Tests.Fixtures;

namespace Pal.Build.Tests.Fixtures;

internal sealed class FixtureDirectory : OwnedFixtureDirectory
{
    private (string Path, string Target)? _link;

    public async Task CreateDirectoryLinkAsync(string link, string target)
    {
        try
        {
            if (_link is not null) throw new InvalidOperationException();
            CheckRoot();
            RequireChild(link);
            RequireChild(target);
            // Keep the worktree path out of cmd's command line, even when it contains metacharacters.
            string[]? junctionArgs = OperatingSystem.IsWindows()
                ? ["/d", "/c", "mklink", "/J", JunctionArgument(Root, link), JunctionArgument(Root, target)]
                : null;
            CheckChain(target);
            CheckChain(Path.GetDirectoryName(link)!, create: true);
            RequireAbsent(link);
            if (junctionArgs is not null)
            {
                var result = await PalCliProcessRunner.RunProcessAsync("cmd.exe", junctionArgs, Root).ConfigureAwait(false);
                if (result.ExitCode != 0) throw new IOException();
            }
            else
            {
                Directory.CreateSymbolicLink(link, target);
            }

            _link = (link, target);
            CheckLink(link, target);
        }
        catch (Exception ex)
        {
            throw Failure("create link in", ex);
        }
    }

    internal static string JunctionArgument(string root, string path)
    {
        if (!path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException();
        var relative = path[(root.Length + 1)..];
        foreach (var part in relative.Split(Path.DirectorySeparatorChar))
        {
            if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.Any(c => char.IsControl(c) || "&|<>^%!\"():/\\*?".Contains(c)))
                throw new ArgumentException();
        }
        return relative;
    }

    private void CheckLink(string link, string target)
    {
        CheckRoot();
        CheckChain(Path.GetDirectoryName(link)!);
        CheckChain(target);
        var entry = new DirectoryInfo(link);
        if (entry.LinkTarget != target || (entry.Attributes & FileAttributes.ReparsePoint) == 0)
            throw new IOException();
    }

    protected override void PrepareDeletion()
    {
        if (_link is { } link)
        {
            CheckLink(link.Path, link.Target);
            if (OperatingSystem.IsWindows()) Directory.Delete(link.Path, recursive: false);
            else File.Delete(link.Path);
            RequireAbsent(link.Path);
            _link = null;
        }

        CheckRoot();
        var objects = Path.Combine(Root, ".git", "objects") + Path.DirectorySeparatorChar;
        var candidates = new List<FileInfo>();
        InspectTree(new DirectoryInfo(Root), file =>
        {
            if (OperatingSystem.IsWindows() && file.IsReadOnly && file.FullName.StartsWith(objects, StringComparison.Ordinal))
                candidates.Add(file);
        });

        // Hard links have no ReparsePoint flag. Pin every candidate without delete sharing,
        // and finish all link-count checks before changing the first attribute.
        var handles = new List<SafeFileHandle>();
        try
        {
            foreach (var file in candidates)
            {
                CheckRoot();
                CheckChain(file.DirectoryName!);
                var handle = CreateFileW(file.FullName, ReadWriteAttributes, FileShare.Read, IntPtr.Zero,
                    FileMode.Open, OpenReparsePoint, IntPtr.Zero);
                handles.Add(handle);
                if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, FileStandardInfo, out var info, Marshal.SizeOf<StandardInfo>()) ||
                    info.NumberOfLinks != 1 || info.DeletePending != 0 || info.Directory != 0 ||
                    (File.GetAttributes(handle) & (FileAttributes.ReadOnly | FileAttributes.ReparsePoint)) != FileAttributes.ReadOnly)
                    throw new IOException();
            }
            for (int i = 0; i < handles.Count; i++)
            {
                CheckRoot();
                CheckChain(candidates[i].DirectoryName!);
                var attributes = File.GetAttributes(handles[i]) & ~FileAttributes.ReadOnly;
                File.SetAttributes(handles[i], attributes == 0 ? FileAttributes.Normal : attributes);
            }
        }
        finally
        {
            foreach (var handle in handles) handle.Dispose();
        }
    }

    private const uint ReadWriteAttributes = 0x80 | 0x100;
    private const uint OpenReparsePoint = 0x00200000;
    private const int FileStandardInfo = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct StandardInfo
    {
        public long AllocationSize, EndOfFile;
        public uint NumberOfLinks;
        public byte DeletePending, Directory;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, IntPtr security,
        FileMode mode, uint flags, IntPtr template);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle file, int infoClass, out StandardInfo info, int size);
}
