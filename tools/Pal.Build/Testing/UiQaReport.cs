using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Pal.Build.Cli;

namespace Pal.Build.Testing;

public static class UiQaReport
{
    internal const string OutputRoot = ".artifacts/ui-qa";
    private sealed record Observation(string Id, string Label, string Mode, int? Selection, string? Actual,
        string? Sha256, string? ContentIdentity, string? GoldenSha256, double? DiffPercent,
        Dictionary<string, double> RegionDiff, List<string> Errors, List<string> RejectedStatusFindings)
    {
        public int? ActualSelection { get; init; }
        public int? ObjectId { get; init; }
        public int? RowCount { get; init; }
        public int? SceneId { get; init; }
        public string Screenshot => $"screenshots/ui-qa/{Id}.png";
        public string Probe => $"probes/ui-qa/{Id}.json";
        public string? Baseline => GoldenSha256 == null ? null : $"review/{Id}-baseline.png";
        public string? Diff => DiffPercent > 0 ? $"review/{Id}-diff.png" : null;
        public string Status => Errors.Count > 0 ? "failed" : Sha256 == null ? "uncovered" : GoldenSha256 == null ? "pending" : "passed";
    }

    private static readonly Dictionary<string, string> Labels = new()
    {
        ["failed"] = "明确异常", ["uncovered"] = "尚未覆盖", ["pending"] = "待人工确认", ["passed"] = "已通过"
    };

    public static void Publish(PalCommandContext context, string dir, bool strict)
    {
        string rel = Path.GetRelativePath(context.RepoRoot, dir).Replace('\\', '/');
        if (!rel.StartsWith(OutputRoot + "/", StringComparison.Ordinal))
            throw new InvalidDataException("Use a local evidence directory under .artifacts/ui-qa/.");
        var counts = Render(dir);
        string status = counts["failed"] + counts["uncovered"] > 0 ? "failed" : counts["pending"] > 0 ? "pending" : "passed";
        context.E2E ??= new Dictionary<string, object?> { ["mode"] = "report-only" };
        if (context.E2E is Dictionary<string, object?> e2e) e2e["uiQa"] = new { status, counts, strict };
        context.Io.StdOut.WriteLine($"UI QA: {rel}/index.html · {status} · " + string.Join(" / ", counts.Select(x => $"{Labels[x.Key]} {x.Value}")));
        if (status == "failed" || (strict && status != "passed"))
        {
            context.FailureStatusOverride = "failed";
            throw new InvalidOperationException($"UI QA: {status}. Inspect {rel}/issues.json.");
        }
    }

    public static Dictionary<string, int> Render(string dir)
    {
        var rows = JsonSerializer.Deserialize<List<Observation>>(File.ReadAllText(Path.Combine(dir, "ui-observations.json")));
        if (rows is not { Count: > 0 } || rows.Select(r => r.Id).Distinct().Count() != rows.Count)
            throw new InvalidDataException("Invalid or empty UI QA matrix.");
        bool Matches(string path, string hash)
        {
            string file = Path.Combine(dir, path);
            if (!File.Exists(file)) return false;
            using var stream = File.OpenRead(file);
            return Convert.ToHexStringLower(SHA256.HashData(stream)) == hash;
        }
        foreach (var row in rows)
        {
            if (!Regex.IsMatch(row.Id, @"\AUI-[A-Z]+-[0-9]{3}\z")) throw new InvalidDataException("Unsafe UI checkpoint ID.");
            if (row.Sha256 == null) continue;
            if (!Matches(row.Screenshot, row.Sha256) || !File.Exists(Path.Combine(dir, row.Probe)))
                row.Errors.Add("截图校验不符或状态记录缺失");
            if (row.GoldenSha256 != null && (string.IsNullOrEmpty(row.ContentIdentity) || row.DiffPercent is null or < 0 or > 100 ||
                row.RegionDiff.Count == 0 || !Matches(row.Baseline!, row.GoldenSha256) ||
                row.Diff is string diff && !File.Exists(Path.Combine(dir, diff)))) row.Errors.Add("缺少可核验的基准或差异图");
            if (row.Errors.Count == 0 && (row.DiffPercent > 1 || row.RegionDiff.Values.Any(v => v > 1)))
                row.Errors.Add("整帧或分区差异超过 1%");
        }
        var counts = Labels.Keys.ToDictionary(k => k, k => rows.Count(r => r.Status == k));
        void Save(string name, object value) => File.WriteAllText(Path.Combine(dir, name),
            JsonSerializer.Serialize(value, new JsonSerializerOptions { WriteIndented = true }));
        Save("coverage.json", new { version = 1, counts, states = rows });
        Save("issues.json", rows.Where(r => r.Status != "passed").Select(r => new { r.Id, r.Label, r.Status, r.Errors }));
        // A local reviewer may read this opt-in work list. No model, process, network or approval action is invoked.
        Save("local-review.json", new { version = 1, advisoryOnly = true, language = "zh-Hans",
            cases = rows.Where(r => r.Sha256 != null).Select(r => new { r.Id, r.Label, r.Mode, r.Screenshot, r.Sha256, r.Probe,
                r.Baseline, r.Diff, r.Status, r.Errors }) });

        static string H(string value) => WebUtility.HtmlEncode(value);
        var html = new StringBuilder("""
            <!doctype html><html lang="zh-Hans"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src 'self' file:; style-src 'unsafe-inline'">
            <title>界面验收 · 本机</title><style>
            body{font:16px/1.55 system-ui;max-width:1180px;margin:auto;padding:18px;background:#101621;color:#e6ebf4}a{color:#95c6ff}
            section,nav{display:flex;gap:16px;flex-wrap:wrap}article{border-top:1px solid #354659;margin:22px 0;padding:12px 0}
            details{padding:8px 0}summary{cursor:pointer}pre{white-space:pre-wrap;overflow-wrap:anywhere}code{overflow-wrap:anywhere}
            img{width:100%;image-rendering:pixelated}figure{flex:1;min-width:min(100%,320px);max-width:640px;margin:0}
            .failed{color:#ffa39b}.pending{color:#ffdb86}.passed{color:#96ebbf}small,figcaption{color:#b1bfd2}h1,h2,h3{line-height:1.35}
            </style><h1>界面验收 · 本机</h1><p>320 × 200 · 简体中文 · GPU 采集不等于人工批准。洋红色表示差异。</p>
            <nav><a href="coverage.json">验收矩阵</a><a href="issues.json">待办</a><a href="local-review.json">本地视觉审查接口</a>
            """);
        if (File.Exists(Path.Combine(dir, "contact-sheet.png"))) html.Append("<a href='contact-sheet.png'>截图总览</a>");
        foreach (var (key, label) in Labels) html.Append($"<a class='{key}' href='#{key}'>{label} {counts[key]}</a>");
        html.Append("</nav><h3>按面板定位</h3><nav>");
        foreach (var panel in rows.GroupBy(r => r.Id.Split('-')[1]))
            html.Append($"<a href='#{panel.First().Id}'>{panel.Key} · {panel.Count()}</a>");
        html.Append("</nav><p>检查文字、图标、数字、选中项和遮挡。确认前请对照参考画面，不要批量批准。</p>");
        foreach (var (key, label) in Labels)
        {
            html.Append($"<h2 id='{key}' class='{key}'>{label} · {counts[key]}</h2>");
            foreach (var r in rows.Where(r => r.Status == key))
            {
                html.Append($"<article id='{r.Id}'><small>{r.Id} · {H(r.Mode)} → {H(r.Actual ?? "未采集")}</small><h3>{H(r.Label)}</h3>");
                if (r.SceneId != null) html.Append($" · 场景 {r.SceneId}");
                if (r.ActualSelection != null) html.Append($" · 选中值 {r.ActualSelection}");
                if (r.ObjectId != null) html.Append($" · 对象 {r.ObjectId}");
                if (r.RowCount != null) html.Append($" · {r.RowCount} 行");
                foreach (string error in r.Errors) html.Append($"<p class='failed'>{H(error)}</p>");
                if (r.RejectedStatusFindings.Count > 0) html.Append($"<p>负样本已检出：{H(string.Join("；", r.RejectedStatusFindings))}</p>");
                if (r.Sha256 != null)
                {
                    html.Append($" · <a href='{r.Probe}'>状态记录</a> · ");
                    html.Append(r.DiffPercent is double d ? $"整帧差异 {d:0.####}% " : "无有效批准记录");
                    foreach (var region in r.RegionDiff) html.Append($" · {H(region.Key)} {region.Value:0.##}%");
                    html.Append("<section>");
                    void Picture(string path, string caption) => html.Append($"<figure><figcaption>{caption}</figcaption><a href='{path}'><img loading='lazy' src='{path}' alt='{caption}'></a></figure>");
                    Picture(r.Screenshot, "实机");
                    if (r.Baseline != null) Picture(r.Baseline, "人工基准");
                    if (r.Diff != null) Picture(r.Diff, "差异");
                    html.Append("</section>");
                    if (r.Status == "pending" && !string.IsNullOrEmpty(r.ContentIdentity))
                    {
                        var receipt = new { Version = 1, r.Id, Language = "zh-Hans", r.ContentIdentity, r.Sha256 };
                        html.Append("<details><summary>人工确认后如何登记此图</summary><p>仅当你确认此图正确，才手动将 ")
                            .Append($"<code>{r.Screenshot}</code> 复制到仓库的 <code>.artifacts/goldens/ui-qa/</code>，保持原名。")
                            .Append($"在同目录新建 <code>{r.Id}.approved.json</code>，内容如下。已有文件请先复核，不要覆盖。</p>")
                            .Append($"<pre>{H(JsonSerializer.Serialize(receipt, new JsonSerializerOptions { WriteIndented = true }))}</pre></details>");
                    }
                }
                html.Append("</article>");
            }
        }
        File.WriteAllText(Path.Combine(dir, "index.html"), html.Append("</html>").ToString());
        return counts;
    }
}
