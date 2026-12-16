namespace Pal.Build.Testing;

public static class L1LogAnomalyScanner
{
    public const int MaxMatches = 20;

    private static readonly string[] AnomalyPatterns =
    [
        "SCRIPT ERROR:",
        "SHADER ERROR:",
        "Shader compilation failed",
        "Failed to compile shader",
        "Failed loading resource:",
        "PAL_WORLD_LOAD_FAILED:",
        "WorldLoadFailureTerminal=true",
        "Main failed in ",
    ];

    public static IReadOnlyList<string> FindAnomalies(string? logText)
    {
        if (string.IsNullOrWhiteSpace(logText))
        {
            return Array.Empty<string>();
        }

        var found = new List<string>();
        using var reader = new StringReader(logText);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var trimmed = line.Trim();
            if (string.IsNullOrWhiteSpace(trimmed))
            {
                continue;
            }

            foreach (var pat in AnomalyPatterns)
            {
                if (trimmed.IndexOf(pat, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    found.Add(trimmed);
                    break;
                }
            }

            if (found.Count >= MaxMatches)
            {
                break;
            }
        }

        return found;
    }
}
