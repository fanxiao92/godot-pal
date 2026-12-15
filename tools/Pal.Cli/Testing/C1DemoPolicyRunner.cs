using System.Text;
using System.Text.Json;

namespace Pal.Cli.Testing;

/// <summary>
/// Local offline NDJSON external policy agent for M12-4 (#378) controlled C1 subsegment verification.
/// Reads 1 PlaytestObservation JSON line per turn from stdin and writes 1 PlaytestAction JSON line to stdout.
/// </summary>
public static class C1DemoPolicyRunner
{
    public static int Run(TextReader? input = null, TextWriter? output = null)
    {
        if (input is null)
        {
            Console.InputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        if (output is null)
        {
            Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
        }

        var reader = input ?? Console.In;
        var writer = output ?? Console.Out;

        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            var step = root.TryGetProperty("stepIndex", out var stepEl) && stepEl.TryGetInt32(out var s) ? s : 0;
            var dialogueActive = root.TryGetProperty("probe", out var probeEl)
                && probeEl.ValueKind == JsonValueKind.Object
                && probeEl.TryGetProperty("dialogueActive", out var daEl)
                && daEl.ValueKind == JsonValueKind.True;

            string kind;
            object action;
            if (dialogueActive)
            {
                kind = "key_tap";
                action = new { kind, key = "Enter", repeat = 1, note = "advance dialogue" };
            }
            else if (step == 0)
            {
                kind = "key_hold";
                action = new { kind, key = "Right", holdMs = 200, note = "explore step right" };
            }
            else if (step == 1)
            {
                kind = "capture";
                action = new { kind, frameName = "ai-subsegment-check", allowBlackFrame = false, note = "verify frame via L3" };
            }
            else
            {
                kind = "stop";
                action = new { kind, note = "controlled C1 subsegment complete" };
            }

            writer.WriteLine(JsonSerializer.Serialize(action));
            writer.Flush();

            if (string.Equals(kind, "stop", StringComparison.Ordinal))
            {
                break;
            }
        }

        return 0;
    }
}
