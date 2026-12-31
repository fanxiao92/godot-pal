using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pal.Rpg.Demo.Verification;

/// <summary>
/// Outcome of a single registered headless verification scenario.
/// </summary>
public sealed record DemoVerificationOutcome(
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("passed")] bool Passed,
    [property: JsonPropertyName("detail")] string Detail,
    [property: JsonPropertyName("durationMs")] double DurationMs = 0)
{
    public static DemoVerificationOutcome Pass(string name, string detail, double durationMs = 0) =>
        new(name, Passed: true, detail, durationMs);

    public static DemoVerificationOutcome Fail(string name, string detail, double durationMs = 0) =>
        new(name, Passed: false, detail, durationMs);
}

/// <summary>
/// Machine-parsed structured summary emitted by <see cref="DemoVerificationRunner"/>.
/// </summary>
public sealed record DemoVerificationReport(
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("total")] int Total,
    [property: JsonPropertyName("passed")] int Passed,
    [property: JsonPropertyName("failed")] int Failed,
    [property: JsonPropertyName("scenarios")] IReadOnlyList<DemoVerificationOutcome> Scenarios,
    [property: JsonPropertyName("error")] string? Error = null)
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public string ToJsonLine() => JsonSerializer.Serialize(this, JsonOptions);
}
