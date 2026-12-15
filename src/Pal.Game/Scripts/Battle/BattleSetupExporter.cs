#if DEBUG
using System;
using System.IO;
using System.Linq;
using System.Text;
using Pal.Core.Battle;

namespace Pal.Game.Battle;

/// <summary>Explicit diagnostic file output. Real data stays in the repository's ignored artifacts.</summary>
internal sealed class BattleSetupExporter
{
    private readonly string repository;
    private readonly string relativeDirectory;
    private int nextBattle = 1;

    internal BattleSetupExporter(string projectDirectory, string relativeDirectory)
    {
        this.relativeDirectory = ValidateDirectory(relativeDirectory);
        var directory = new DirectoryInfo(projectDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "GodotPal.sln"))) directory = directory.Parent;
        repository = directory?.FullName ?? throw new InvalidDataException("Battle export requires a repository checkout.");
    }

    internal static string ValidateDirectory(string directory)
    {
        string normalized = directory.Replace('\\', '/');
        if (!normalized.StartsWith(".artifacts/", StringComparison.Ordinal)
            || normalized.Split('/').Any(part => !SafeDirectoryPart(part)))
            throw new InvalidDataException("Battle export directory must be a repository .artifacts subdirectory with safe path components.");
        return normalized;
    }

    private static bool SafeDirectoryPart(string part)
    {
        if (part is "" or "." or ".." || Path.IsPathRooted(part) || part.EndsWith(' ') || part.EndsWith('.')
            || part.Any(char.IsControl) || part.IndexOfAny(['<', '>', ':', '"', '|', '?', '*']) >= 0)
            return false;
        string device = part.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        return device is not ("CON" or "PRN" or "AUX" or "NUL")
            && !(device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal))
                && device[3] is >= '1' and <= '9');
    }

    internal BattleSetupExportReceipt Export(BattleSetup setup, BattleDataRepository data)
    {
        if (setup.DataVersion != data.DataVersion) throw new InvalidDataException("Battle export data version mismatch.");
        try
        {
            string directory = EnsureDirectory();
            string packageName = "data-" + data.DataVersion[7..] + ".json";
            string packagePath = Path.Combine(directory, packageName);
            if (File.Exists(packagePath))
            {
                RejectLink(packagePath);
                if (BattleDataRepository.ImportJson(File.ReadAllText(packagePath)).DataVersion != data.DataVersion)
                    throw new InvalidDataException("Existing battle data package identity mismatch.");
            }
            else WriteNew(packagePath, data.ExportJson());
            string setupName;
            do { setupName = $"battle-{nextBattle++:D6}.json"; }
            while (File.Exists(Path.Combine(directory, setupName)));
            WriteNew(Path.Combine(directory, setupName), BattleSetupJson.Serialize(setup));
            return new(relativeDirectory + "/" + setupName, relativeDirectory + "/" + packageName, data.DataVersion);
        }
        catch (IOException) { throw new InvalidOperationException("Battle export could not write its controlled artifact files."); }
        catch (UnauthorizedAccessException) { throw new InvalidOperationException("Battle export cannot access its controlled artifact directory."); }
    }

    private string EnsureDirectory()
    {
        string root = Path.GetFullPath(Path.Combine(repository, ".artifacts")) + Path.DirectorySeparatorChar;
        string target = Path.GetFullPath(Path.Combine(repository, relativeDirectory));
        if (!target.StartsWith(root, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            throw new InvalidDataException("Battle export directory must remain inside the repository artifacts directory.");
        string directory = repository;
        foreach (string part in relativeDirectory.Split('/'))
        {
            directory = Path.Combine(directory, part);
            if (Directory.Exists(directory) || File.Exists(directory)) RejectLink(directory);
            Directory.CreateDirectory(directory);
        }
        return directory;
    }

    private static void RejectLink(string path)
    {
        if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("Battle export cannot follow linked artifact paths.");
    }

    private static void WriteNew(string path, string text)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        using var writer = new StreamWriter(file, new UTF8Encoding(false));
        writer.Write(text);
    }
}
#endif
