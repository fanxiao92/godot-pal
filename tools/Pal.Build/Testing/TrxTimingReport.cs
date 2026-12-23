using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Pal.Build.Testing;

internal sealed class TrxTimingReport
{
    private const string Unknown = "未归属";
    private readonly List<(string Test, string Class, string Module, double Seconds)> _cases = [];
    private double _sessionSeconds;
    private int _missingSessions;
    private int _missingDurations;

    public void Add(XmlDocument doc, XmlNamespaceManager ns)
    {
        var times = doc.SelectSingleNode("/t:TestRun/t:Times", ns) as XmlElement;
        if (DateTimeOffset.TryParse(times?.GetAttribute("start"), CultureInfo.InvariantCulture, out var start) &&
            DateTimeOffset.TryParse(times?.GetAttribute("finish"), CultureInfo.InvariantCulture, out var finish) && finish >= start)
        {
            _sessionSeconds += (finish - start).TotalSeconds;
        }
        else
        {
            _missingSessions++;
        }

        var definitions = new Dictionary<string, (string Test, string Class)>(StringComparer.Ordinal);
        foreach (XmlElement unit in doc.SelectNodes("//t:TestDefinitions/t:UnitTest", ns)!)
        {
            var id = unit.GetAttribute("id");
            if (id.Length == 0 || unit.SelectSingleNode("t:TestMethod", ns) is not XmlElement method)
            {
                continue;
            }

            var type = method.GetAttribute("className");
            var name = method.GetAttribute("name").Split('(', 2)[0].Trim();
            // GdUnit embeds the method in className for parameterized cases. Never print arguments or display names.
            if (!Regex.IsMatch(type, @"\APal\.[\w.]{1,200}\z") || !Regex.IsMatch(name, @"\A\w{1,240}(:\d+)?\z"))
            {
                continue;
            }

            var suffix = "." + name.Split(':')[0];
            if (name.Contains(':') && type.EndsWith(suffix, StringComparison.Ordinal))
            {
                type = type[..^suffix.Length];
            }
            definitions[id] = ($"{type}.{name}", type);
        }

        foreach (XmlElement result in doc.SelectNodes("//t:Results/t:UnitTestResult", ns)!)
        {
            if (result.GetAttribute("outcome") == "NotExecuted")
            {
                continue;
            }
            if (!TimeSpan.TryParse(result.GetAttribute("duration"), CultureInfo.InvariantCulture, out var duration) || duration < TimeSpan.Zero)
            {
                _missingDurations++;
                continue;
            }
            var (test, type) = definitions.GetValueOrDefault(result.GetAttribute("testId"), (Unknown, Unknown));
            _cases.Add((test, type, Module(type), duration.TotalSeconds));
        }
    }

    // Descriptive buckets only: never use these hints to select or omit tests.
    private static string Module(string type)
    {
        var parts = type.Split('.');
        var name = parts[^1];
        return parts switch
        {
            ["Pal", "Extract" or "BattleSolver" or "Build" or "Analyzers", ..] => parts[1],
            ["Pal", "Game", "Tests", "Mobile", ..] => "Mobile",
            _ when name.StartsWith("Battle", StringComparison.Ordinal) ||
                name.StartsWith("WorldBattle", StringComparison.Ordinal) ||
                name.StartsWith("NativeBattle", StringComparison.Ordinal) => "Battle",
            _ when name.StartsWith("WorldMenu", StringComparison.Ordinal) => "Menu",
            _ when name.StartsWith("Audio", StringComparison.Ordinal) => "Audio",
            _ => Unknown,
        };
    }

    public string Markdown()
    {
        if (_cases.Count == 0 && _missingDurations == 0)
        {
            return string.Empty;
        }

        var lines = new StringBuilder();
        var session = _missingSessions == 0 ? Seconds(_sessionSeconds) + "s" : "不完整";
        lines.AppendLine().AppendLine("#### TRX 慢测（各前五，模块按命名估计）");
        lines.AppendLine($"TRX 会话累计 `{session}`，用例累计 `{Seconds(_cases.Sum(c => c.Seconds))}s`（缺耗时 {_missingDurations} 例；均非 CI 墙钟）。");
        lines.AppendLine().AppendLine("| 口径 | 名称 | 秒 |").AppendLine("| --- | --- | ---: |");
        AddRows("用例", _cases.Select(c => (c.Test, c.Seconds)));
        AddRows("类", _cases.GroupBy(c => c.Class).Select(g => (g.Key, g.Sum(c => c.Seconds))));
        AddRows("模块", _cases.GroupBy(c => c.Module).Select(g => (g.Key, g.Sum(c => c.Seconds))), includeUnknown: true);
        return lines.ToString();

        void AddRows(string label, IEnumerable<(string Name, double Duration)> rows, bool includeUnknown = false)
        {
            var rank = 0;
            foreach (var row in rows.OrderByDescending(r => r.Duration).ThenBy(r => r.Name, StringComparer.Ordinal))
            {
                if (++rank <= 5 || (includeUnknown && row.Name == Unknown))
                {
                    lines.AppendLine($"| {label} | `{row.Name}` | {Seconds(row.Duration)} |");
                }
            }
        }
    }

    private static string Seconds(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);
}
