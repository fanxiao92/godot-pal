using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pal.Build.Core;

public sealed class RunSummaryCounts
{
    [JsonPropertyName("total")]
    public int Total { get; set; }

    [JsonPropertyName("passed")]
    public int Passed { get; set; }

    [JsonPropertyName("failed")]
    public int Failed { get; set; }

    [JsonPropertyName("skipped")]
    public int Skipped { get; set; }
}

public sealed class RunSummary
{
    [JsonPropertyName("command")]
    public required string Command { get; set; }

    [JsonPropertyName("status")]
    public required string Status { get; set; }

    [JsonPropertyName("errorMsg")]
    public string? ErrorMsg { get; set; }

    [JsonPropertyName("durationSec")]
    public double DurationSec { get; set; }

    [JsonPropertyName("counts")]
    public RunSummaryCounts Counts { get; set; } = new();

    [JsonPropertyName("steps")]
    public List<object> Steps { get; set; } = new();

    [JsonPropertyName("trxFiles")]
    public List<string> TrxFiles { get; set; } = new();

    [JsonPropertyName("coverageFiles")]
    public List<string> CoverageFiles { get; set; } = new();

    [JsonPropertyName("coverage")]
    public List<object> Coverage { get; set; } = new();

    [JsonPropertyName("artifactsDir")]
    public required string ArtifactsDir { get; set; }

    [JsonPropertyName("e2e")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? E2E { get; set; }

    [JsonPropertyName("exitCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ExitCode { get; set; }

    [JsonPropertyName("testScope")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? TestScope { get; set; }

    [JsonPropertyName("verification")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public JsonElement? Verification { get; set; }

    [JsonPropertyName("nativeExitCode")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? NativeExitCode { get; set; }
}

public static class RunSummaryWriter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public static string ResolveArtifactsDirectory(string repoRoot, string? explicitOut, string label)
    {
        if (!string.IsNullOrWhiteSpace(explicitOut))
        {
            var full = Path.IsPathRooted(explicitOut)
                ? Path.GetFullPath(explicitOut)
                : Path.GetFullPath(Path.Combine(repoRoot, explicitOut));
            Directory.CreateDirectory(full);
            return full;
        }

        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss");
        var safeLabel = SanitizeLabel(label);
        var dir = Path.GetFullPath(Path.Combine(repoRoot, ".artifacts", "pal", $"{stamp}-{safeLabel}"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    public static string Write(string artifactsDir, RunSummary summary)
    {
        Directory.CreateDirectory(artifactsDir);
        var summaryPath = Path.Combine(artifactsDir, "run-summary.json");
        summary.DurationSec = Math.Round(summary.DurationSec, 2);
        var json = JsonSerializer.Serialize(summary, SerializerOptions);
        File.WriteAllText(summaryPath, json + "\n", Utf8NoBom);
        return summaryPath;
    }

    private static string SanitizeLabel(string label)
    {
        if (string.IsNullOrWhiteSpace(label))
        {
            return "pal";
        }

        var sb = new StringBuilder(label.Length);
        foreach (var ch in label)
        {
            if (char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-')
            {
                sb.Append(ch);
            }
            else
            {
                sb.Append('-');
            }
        }

        return sb.ToString();
    }
}
