using System.Text.Json;
using System.Text.Json.Serialization;

namespace Pal.BattleSolver;

public static class SolveReportJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };
    public static string Serialize(SolveReport report) => JsonSerializer.Serialize(report, Options);
    public static string Serialize(BatchSolveReport report) => JsonSerializer.Serialize(report, Options);
}
