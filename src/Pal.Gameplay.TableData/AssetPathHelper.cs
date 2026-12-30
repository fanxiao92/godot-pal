namespace Pal.Gameplay.TableData;

/// <summary>Converts validated table asset relative POSIX paths into canonical Godot res:// paths.</summary>
public static class AssetPathHelper
{
    private const string ResPrefix = "res://";

    public static string ToGodotResPath(string relativePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativePath);

        if (relativePath.Length != relativePath.Trim().Length)
        {
            throw new ArgumentException("Asset path must not have leading or trailing whitespace.", nameof(relativePath));
        }

        if (relativePath.Contains('\0', StringComparison.Ordinal) ||
            relativePath.Any(char.IsControl))
        {
            throw new ArgumentException("Asset path must not contain control characters.", nameof(relativePath));
        }

        if (relativePath.Contains('\\', StringComparison.Ordinal))
        {
            throw new ArgumentException("Asset path must use POSIX forward slashes ('/').", nameof(relativePath));
        }

        if (relativePath.Contains("://", StringComparison.Ordinal) ||
            relativePath.Contains(':', StringComparison.Ordinal))
        {
            throw new ArgumentException("Asset path must be root-relative without protocol prefix or drive specifier.", nameof(relativePath));
        }

        if (relativePath.StartsWith('/') || relativePath.EndsWith('/'))
        {
            throw new ArgumentException("Asset path must not start or end with '/'.", nameof(relativePath));
        }

        string[] segments = relativePath.Split('/');
        foreach (string segment in segments)
        {
            if (segment.Length == 0)
            {
                throw new ArgumentException("Asset path must not contain empty path segments ('//').", nameof(relativePath));
            }

            if (segment is "." or "..")
            {
                throw new ArgumentException("Asset path must not contain '.' or '..' traversal segments.", nameof(relativePath));
            }
        }

        return ResPrefix + relativePath;
    }
}
