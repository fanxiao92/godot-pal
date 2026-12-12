using System.Text;
using System.Text.Json;
using Pal.Extract;

Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

if (args.Length >= 1 && args[0] == "query-world")
{
    try
    {
        return WorldQueryTool.Run(args[1..], Console.Out, Console.Error);
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"World query failed: {exception.Message}");
        return 1;
    }
}

if (args.Length == 3 && args[0] == "inspect" && args[1] == "--input"
    && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal))
{
    try
    {
        var report = ArchiveInspector.Inspect(args[2]);
        Console.WriteLine(JsonSerializer.Serialize(report, new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true
        }));
        return 0;
    }
    catch (InvalidDataException exception)
    {
        Console.Error.WriteLine($"Inspection failed: {exception.Message}");
        return 1;
    }
}

if (args.Length == 7 && args[0] == "extract-dialogue" && args[1] == "--input" && args[3] == "--reference" && args[5] == "--output")
{
    try
    {
        DialogueLanguageExporter.Export(args[2], args[4], args[6]);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Dialogue extraction failed: {exception.Message}"
            : $"Dialogue extraction failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 5 && args[0] == "export-events" && args[1] == "--input" && args[3] == "--output")
{
    try
    {
        EventArchive.Export(args[2], args[4]);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Event export failed: {exception.Message}"
            : $"Event export failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 5 && args[0] == "export-data" && args[1] == "--input" && args[3] == "--output")
{
    try
    {
        DataGameData.Export(args[2], args[4]);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Data export failed: {exception.Message}"
            : $"Data export failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 5 && args[0] == "export-campaign-data" && args[1] == "--input" && args[3] == "--output"
    && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal)
    && !string.IsNullOrWhiteSpace(args[4]) && !args[4].StartsWith("--", StringComparison.Ordinal))
{
    try
    {
        CampaignDataExporter.Export(args[2], args[4]);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Campaign data export failed: {exception.Message}"
            : $"Campaign data export failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 9 && args[0] == "project-battle-data")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i < args.Length; i += 2)
    {
        if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1])) break;
    }
    if (options.Count == 4 && options.TryGetValue("--input", out var input)
        && options.TryGetValue("--output", out var output)
        && options.TryGetValue("--roles", out var roleText) && BattleDataProjector.TrySelection(roleText, out var roles)
        && options.TryGetValue("--teams", out var teamText) && BattleDataProjector.TrySelection(teamText, out var teams))
    {
        try
        {
            BattleDataProjector.Export(input, output, roles, teams);
            Console.WriteLine("Battle data projected: independent base-table context (upstream-verified input required).");
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException
            or ArgumentException or NotSupportedException or JsonException or InvalidOperationException or FormatException or OverflowException)
        {
            Console.Error.WriteLine(exception is InvalidDataException or JsonException or InvalidOperationException or FormatException or OverflowException
                ? $"Battle data projection failed: {exception.Message}"
                : $"Battle data projection failed: unable to read input or write output ({exception.GetType().Name}).");
            return 1;
        }
    }
}

if (args.Length == 5 && args[0] == "author-battle-context" && args[1] == "--input" && args[3] == "--output"
    && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal)
    && !string.IsNullOrWhiteSpace(args[4]) && !args[4].StartsWith("--", StringComparison.Ordinal))
{
    try
    {
        BattleContextAuthor.Author(args[2], args[4]);
        Console.WriteLine($"Battle context authored: {BattleContextAuthor.Profile}");
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException or FormatException or OverflowException)
    {
        Console.Error.WriteLine(exception is InvalidDataException or JsonException or InvalidOperationException or FormatException or OverflowException
            ? $"Battle context authoring failed: {exception.Message}"
            : $"Battle context authoring failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 5 && args[0] == "rebuild-events" && args[1] == "--input" && args[3] == "--output")
{
    try
    {
        bool differsFromSource = EventArchive.Rebuild(args[2], args[4]);
        if (differsFromSource) Console.WriteLine("Rebuilt chunk differs from the recorded source SHA-256; semantic edits were encoded.");
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or System.Text.Json.JsonException or InvalidOperationException or FormatException or OverflowException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Event rebuild failed: {exception.Message}"
            : $"Event rebuild failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 7 && args[0] == "export-battle-images" && args[1] == "--input" && args[3] == "--archive" && args[5] == "--output"
    && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal)
    && !string.IsNullOrWhiteSpace(args[4]) && !args[4].StartsWith("--", StringComparison.Ordinal)
    && !string.IsNullOrWhiteSpace(args[6]) && !args[6].StartsWith("--", StringComparison.Ordinal)
    && BattleImageExporter.IsKnownArchive(args[4]))
{
    try
    {
        BattleImageExporter.Export(args[2], args[6], args[4]);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine(exception is InvalidDataException ? $"Battle image export failed: {exception.Message}"
            : $"Battle image export failed: unable to read input or write output ({exception.GetType().Name}).");
        return 1;
    }
}

if (args.Length == 11 && args[0] is "export-map" or "export-scene" or "extract-scene")
{
    var options = new Dictionary<string, string>();
    for (int i = 1; i < args.Length; i += 2)
    {
        if (string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1])) break;
    }
    if (options.Count == 5 && options.TryGetValue("--input", out var input)
        && options.TryGetValue("--output", out var output)
        && options.TryGetValue(args[0] == "export-map" ? "--map" : "--scene", out var idValue)
        && int.TryParse(idValue, out int id) && id > 0
        && options.TryGetValue("--palette", out var paletteValue) && int.TryParse(paletteValue, out int paletteId) && paletteId >= 0
        && options.TryGetValue("--lighting", out var lighting) && lighting is "day" or "night")
    {
        try
        {
            if (args[0] == "export-map") MapExporter.Export(input, output, id, paletteId, lighting);
            else if (args[0] == "export-scene") SceneExporter.Export(input, output, id, paletteId, lighting);
            else SceneBundleExporter.Export(input, output, id, paletteId, lighting);
            return 0;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(exception is InvalidDataException ? $"Export failed: {exception.Message}"
                : $"Export failed: unable to read input or write output ({exception.GetType().Name}).");
            return 1;
        }
    }
}

if (args.Length >= 7 && args[0] == "extract-world")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    bool noPreview = false;
    bool valid = true;
    for (int i = 1; i < args.Length; i++)
    {
        if (args[i] == "--no-preview")
        {
            if (noPreview) { valid = false; break; }
            noPreview = true;
            continue;
        }
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
            || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1]))
        {
            valid = false;
            break;
        }
        i++;
    }
    if (valid
        && options.Keys.All(key => key is "--input" or "--output" or "--scenes" or "--palette" or "--lighting")
        && options.TryGetValue("--input", out var input)
        && options.TryGetValue("--output", out var output)
        && options.TryGetValue("--scenes", out var scenesText)
        && WorldBundleExporter.TryParseSceneSelection(scenesText, out var selection))
    {
        int paletteId = 0;
        bool paletteOk = !options.TryGetValue("--palette", out var paletteText)
            || (int.TryParse(paletteText, out paletteId) && paletteId >= 0);
        string lighting = options.TryGetValue("--lighting", out var lightingText) ? lightingText : "day";
        bool lightingOk = lighting is "day" or "night";
        if (paletteOk && lightingOk)
        {
            try
            {
                WorldBundleExporter.Export(input, output, selection, paletteId, lighting, includePreview: !noPreview);
                return 0;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine(exception is InvalidDataException ? $"World extraction failed: {exception.Message}"
                    : $"World extraction failed: unable to read input or write output ({exception.GetType().Name}).");
                return 1;
            }
        }
    }
}

if (args.Length >= 5 && args[0] == "export-audio")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    bool valid = true;
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
            || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1]))
        {
            valid = false;
            break;
        }
    }
    if (valid
        && options.Keys.All(key => key is "--input" or "--output" or "--bgm-ids" or "--sfx-ids")
        && options.TryGetValue("--input", out var input)
        && options.TryGetValue("--output", out var output))
    {
        AudioIdSelection bgmSelection = new(AudioSelectionMode.All, []);
        bool bgmOk = !options.TryGetValue("--bgm-ids", out var bgmText)
            || AudioExporter.TryParseSelection(bgmText, out bgmSelection);
        AudioIdSelection sfxSelection = new(AudioSelectionMode.All, []);
        bool sfxOk = !options.TryGetValue("--sfx-ids", out var sfxText)
            || AudioExporter.TryParseSelection(sfxText, out sfxSelection);
        if (bgmOk && sfxOk && !(bgmSelection.Mode == AudioSelectionMode.None && sfxSelection.Mode == AudioSelectionMode.None))
        {
            try
            {
                AudioExporter.Export(input, output, bgmSelection, sfxSelection);
                return 0;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine(exception is InvalidDataException ? $"Audio export failed: {exception.Message}"
                    : $"Audio export failed: unable to read input or write output ({exception.GetType().Name}).");
                return 1;
            }
        }
    }
}

if (args.Length >= 5 && args[0] == "export-cutscenes")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    bool valid = true;
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
            || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1]))
        {
            valid = false;
            break;
        }
    }
    if (valid
        && options.Keys.All(key => key is "--input" or "--output" or "--rng-ids" or "--fbp-ids" or "--mgo-ids")
        && options.TryGetValue("--input", out var input)
        && options.TryGetValue("--output", out var output))
    {
        CutsceneIdSelection rngSelection = new(CutsceneSelectionMode.All, []);
        bool rngOk = !options.TryGetValue("--rng-ids", out var rngText)
            || CutsceneExporter.TryParseSelection(rngText, allowDefault: true, out rngSelection);
        CutsceneIdSelection fbpSelection = new(CutsceneSelectionMode.Default, []);
        bool fbpOk = !options.TryGetValue("--fbp-ids", out var fbpText)
            || CutsceneExporter.TryParseSelection(fbpText, allowDefault: true, out fbpSelection);
        CutsceneIdSelection mgoSelection = new(CutsceneSelectionMode.Default, []);
        bool mgoOk = !options.TryGetValue("--mgo-ids", out var mgoText)
            || CutsceneExporter.TryParseSelection(mgoText, allowDefault: true, out mgoSelection);
        if (rngOk && fbpOk && mgoOk
            && !(rngSelection.Mode == CutsceneSelectionMode.None
                && fbpSelection.Mode == CutsceneSelectionMode.None
                && mgoSelection.Mode == CutsceneSelectionMode.None))
        {
            try
            {
                CutsceneExporter.Export(input, output, rngSelection, fbpSelection, mgoSelection);
                return 0;
            }
            catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                Console.Error.WriteLine(exception is InvalidDataException ? $"Cutscene export failed: {exception.Message}"
                    : $"Cutscene export failed: unable to read input or write output ({exception.GetType().Name}).");
                return 1;
            }
        }
    }
}

if ((args.Length == 3 || args.Length == 5) && args[0] == "export-asset-consumption-ledger"
    && args[1] == "--output" && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal)
    && (args.Length == 3 || (args[3] == "--repo-root" && !string.IsNullOrWhiteSpace(args[4]) && !args[4].StartsWith("--", StringComparison.Ordinal))))
{
    try
    {
        string repoRoot = args.Length == 5 ? Path.GetFullPath(args[4]) : Directory.GetCurrentDirectory();
        var errors = AssetConsumptionRegistry.Validate(repoRoot);
        if (errors.Count > 0)
        {
            foreach (string err in errors)
                Console.Error.WriteLine($"Asset consumption registry error: {err}");
            return 1;
        }
        string markdown = AssetConsumptionRegistry.RenderMarkdown();
        string outPath = Path.GetFullPath(args[2]);
        string? dir = Path.GetDirectoryName(outPath);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(outPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"Asset consumption ledger export failed: {exception.Message}");
        return 1;
    }
}

if ((args.Length == 3 || args.Length == 5) && args[0] == "export-capability-ledger"
    && args[1] == "--output" && !string.IsNullOrWhiteSpace(args[2]) && !args[2].StartsWith("--", StringComparison.Ordinal)
    && (args.Length == 3 || (args[3] == "--repo-root" && !string.IsNullOrWhiteSpace(args[4]) && !args[4].StartsWith("--", StringComparison.Ordinal))))
{
    try
    {
        CapabilityLedgerExporter.Export(args[2], args.Length == 5 ? args[4] : null);
        return 0;
    }
    catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
    {
        Console.Error.WriteLine($"Capability ledger export failed: {exception.Message}");
        return 1;
    }
}

if (args.Length is 5 or 7 or 9 or 11 && args[0] == "audit-campaign-closure")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    bool valid = true;
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1])
            || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1]))
        {
            valid = false;
            break;
        }
    }
    AuditScope auditScope = AuditScope.Full;
    bool scopeValid = !options.TryGetValue("--scope", out var scopeText)
        || CampaignClosureAuditor.TryParseScope(scopeText, out auditScope);
    if (valid
        && scopeValid
        && options.Keys.All(key => key is "--raw" or "--prepared" or "--output" or "--templates" or "--scope")
        && options.TryGetValue("--raw", out var rawDir)
        && options.TryGetValue("--prepared", out var preparedDir))
    {
        try
        {
            options.TryGetValue("--templates", out var templatesDir);
            CampaignClosureReport report = CampaignClosureAuditor.Audit(rawDir, preparedDir, templatesDir, auditScope);
            if (options.TryGetValue("--output", out var outputFile))
            {
                CampaignClosureAuditor.WriteReportJson(report, outputFile);
                Console.Write(CampaignClosureAuditor.FormatSummary(report));
            }
            else
            {
                Console.WriteLine(CampaignClosureAuditor.ToJson(report).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                Console.Error.Write(CampaignClosureAuditor.FormatSummary(report));
            }
            return report.Passed ? 0 : 1;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException)
        {
            Console.Error.WriteLine(exception is InvalidDataException or JsonException
                ? $"Campaign closure audit failed: {exception.Message}"
                : $"Campaign closure audit failed: unable to read input or write output ({exception.GetType().Name}).");
            return 1;
        }
    }
}

if (args.Length is 7 or 9 && args[0] == "audit-shell-package")
{
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 1; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || string.IsNullOrWhiteSpace(args[i + 1]) || args[i + 1].StartsWith("--", StringComparison.Ordinal)
            || !options.TryAdd(args[i], args[i + 1])) break;
    }
    int expectedCount = (args.Length - 1) / 2;
    if (options.Count == expectedCount
        && options.TryGetValue("--export-dir", out var exportDir)
        && options.TryGetValue("--zip", out var zipPath)
        && options.TryGetValue("--top-level", out var topLevelDir)
        && options.Keys.All(k => k is "--export-dir" or "--zip" or "--top-level" or "--manifest-out"))
    {
        try
        {
            options.TryGetValue("--manifest-out", out var manifestOut);
            ShellPackageAuditResult result = ShellPackageAuditor.AuditFiles(exportDir, zipPath, topLevelDir, manifestOut);
            if (result.Passed)
            {
                int pckEntries = result.PckManifest?.Entries.Count ?? 0;
                Console.WriteLine($"Shell Package Audit: PASS (pckBytes={result.PckByteLength}, pckEntries={pckEntries}, zipEntries={result.ZipEntries.Count})");
                return 0;
            }
            Console.Error.WriteLine($"Shell Package Audit: FAIL ({result.Violations.Count} violation(s)):");
            foreach (string violation in result.Violations)
                Console.Error.WriteLine($" - {violation}");
            return 1;
        }
        catch (Exception exception) when (exception is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Console.Error.WriteLine(exception is InvalidDataException
                ? $"Shell package audit failed: {exception.Message}"
                : $"Shell package audit failed: unable to read input or write output ({exception.GetType().Name}).");
            return 1;
        }
    }
}

if (args.Length == 1 && args[0] == "export-asset-baseline")
{
    Console.WriteLine(Win95AssetBaseline.ToJson().ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    return 0;
}

if (args.Length != 0 && (args.Length != 1 || args[0] != "--help"))
{
    Console.Error.WriteLine(args[0] is "export-map" or "export-scene" or "extract-scene" or "extract-world" or "export-events" or "rebuild-events" or "extract-dialogue" or "author-battle-context" or "export-data" or "export-campaign-data" or "export-battle-images" or "project-battle-data" or "export-audio" or "export-cutscenes" or "export-capability-ledger" or "export-asset-consumption-ledger" or "export-asset-baseline" or "audit-campaign-closure" or "audit-shell-package" ? $"Unsupported arguments for {args[0]}."
        : $"Unsupported arguments: {string.Join(" ", args)}");
    Console.Error.WriteLine("Use --help for usage.");
    return 2;
}

Console.WriteLine("""
    pal-extract - Offline resource conversion tool for godot-pal.

    Usage: pal-extract [--help]
           pal-extract inspect --input <directory>
           pal-extract export-map --input <directory> --output <directory> --map <id> --palette <id> --lighting day|night
           pal-extract export-scene --input <directory> --output <directory> --scene <id> --palette <id> --lighting day|night
           pal-extract extract-scene --input <directory> --output <directory> --scene <id> --palette <id> --lighting day|night
           pal-extract extract-world --input <directory> --output <directory> --scenes all|<comma-list> [--palette <id>] [--lighting day|night] [--no-preview]
           pal-extract extract-dialogue --input <directory> --reference <reference/sdlpal> --output <new-or-empty-directory>
           pal-extract export-events --input <directory> --output <directory>
           pal-extract rebuild-events --input <events-directory> --output <file>
           pal-extract export-data --input <directory> --output <new-or-empty-directory>
           pal-extract export-campaign-data --input <directory> --output <new-or-empty-directory>
           pal-extract export-battle-images --input <directory> --archive <abc|ball|effect|f|fbp|fire|ui> --output <new-or-empty-directory>
           pal-extract author-battle-context --input <author.json> --output <new-or-empty-directory>
           pal-extract project-battle-data --input <verified-M5-directory> --roles <ordered-ids> --teams <ids> --output <new-or-empty-directory>
           pal-extract export-audio --input <directory> --output <new-or-empty-directory> [--bgm-ids all|none|<comma-list>] [--sfx-ids all|none|<comma-list>]
           pal-extract export-cutscenes --input <directory> --output <new-or-empty-directory> [--rng-ids default|all|none|<comma-list>] [--fbp-ids default|all|none|<comma-list>] [--mgo-ids default|all|none|<comma-list>]
           pal-extract export-asset-baseline
           pal-extract audit-campaign-closure --raw <raw-directory> --prepared <prepared-directory> [--scope full|default] [--templates <templates-directory>] [--output <report.json>]
           pal-extract audit-shell-package --export-dir <directory> --zip <archive.zip> --top-level <dir-name> [--manifest-out <pck-manifest.txt>]
           pal-extract export-capability-ledger --output <markdown-file> [--repo-root <directory>]
           pal-extract export-asset-consumption-ledger --output <markdown-file> [--repo-root <directory>]
      --help  Show this help message.
      inspect Read-only MKF inspection; reports structure and compression hints as JSON.

      export-map Export Windows MAP/GOP/PAT tiles and a static map preview.
                 Requires a new or empty output directory outside input; links are rejected.
                 No scripts or scene objects are executed or exported.

      export-scene Export Windows initial SSS/DATA records and static MGO/PAT sprite frames.
                   Requires a new or empty output directory outside input; links are rejected.
                   Script entries remain numeric; scripts are never loaded or executed.

      extract-dialogue Convert the Chinese and English SLF message sections to strict modern JSON packages.
                       Preserves source message ranges, blank lines, and CLEAR controls; extracts target art and reference glyphs.
                       Writes a new or empty directory.
                       Runtime does not read SLF and missing selected-language content is not replaced.

      export-events Convert SSS.MKF chunk 4 into a complete faithful event set; unverified opcodes remain raw.
                    Writes a new or empty output directory; this offline command does not execute scripts.

      rebuild-events Reconstruct SSS.MKF chunk 4 from a complete faithful event set.
                     Writes a new file only; edited semantic fields are re-encoded.

      export-data Extract the 13 registered read-only data tables (event-object, scene, store, enemy, enemy-team, player-roles, magic, battle-field, level-up-magic, battle-effect-index, enemy-pos, level-up-exp, object) and their index manifest.
                  Requires SSS.MKF and DATA.MKF in the input; writes a new or empty output directory.
                  All 13 frozen tables are registered (data-schema v1); this command never re-encodes tables.

      export-campaign-data Extract complete 6-role campaign data tables (roles 0..5 with non-zero initial equipment and level-up magics, level-up exp, stores including store 0 alchemy, enemies with collectValue/dualMove/steal, enemy-teams, magics, battlefields, battle-effect-index, enemy-pos, full object union records) and optional vocabulary (m_chs.slf, m_eng.slf [BEGIN WORDS], WORD.DAT) into campaign-data.json.
                           Requires SSS.MKF and DATA.MKF in the input; writes a new or empty output directory.

      project-battle-data Project caller-verified M5 Windows base tables to host-free physical numeric content.
                          IDs are unique decimal comma-lists; roles retain party order (one to three).
                          Writes numeric/battle-data.json and separate receipt.json; no scripts or RNG.
                          Source declarations and modern byte identities are not independent authentication.
                          Input/output must be disjoint; links and nonempty outputs are rejected.

      export-battle-images Decode a battle image MKF (abc, ball, f, fbp or fire) into a complete image package and an index.json manifest.
                            Every chunk becomes a sprite document with authoritative indices/alpha planes, source hashes
                            and PNG frames; empty chunks stay empty entries. abc, f and fire chunks are Windows YJ2 sprites
                            (abc: enemy sprites by enemyId; f: player battle sprites by battleSprite/summon effect;
                            fire: magic-effect sprites by magic effect);
                            ball chunks are raw item bitmaps read without decompression; fbp chunks are YJ2 battle backgrounds
                            decompressing to one raw 320x200 screen each. Requires the selected archive
                            and pat.mkf; PNG frames use pat.mkf chunk 0 day colors. Writes a new or empty directory;
                            links are rejected.

      author-battle-context Validate and canonicalize the authored @09C3 pre-trigger context.
                            Records source provenance and the complete local closure without claiming a natural save.
                            Writes a new or empty directory; runtime does not read original archives or this tool.

      extract-scene Compose a complete static scene bundle with a v1 source/artifact manifest.
                    Derives the map from the scene record; requires only six scene MKFs.
                    Same output safety rules; no text, fonts, SLF or event artifacts required.

      extract-world Compose a deduplicated multi-scene world bundle from a single MKF open.
                    Globally deduplicates maps, sprites, and palettes; exports world-scenes.json,
                    event-object.json, object.json, object-scripts.json, all 6 party role and follower
                    walk sprites, and new-game-baseline.json. Supports --scenes all|<list> and --no-preview.

      export-audio Export MUS.MKF (cleanroom RIX/OPL2 2-pass seamless loop -> 22.05 kHz 16-bit signed mono WAV)
                   and Sounds.mkf (mono WAV PCM normalized to 16-bit signed PCM) with audio-manifest.json.
                   Supports --bgm-ids all|none|<comma-list> and --sfx-ids all|none|<comma-list>.
                   Writes a new or empty directory; links are rejected.

      export-cutscenes Export RNG.MKF (nested MKF -> YJ2 -> compact PRNG v1 raw differential frame bytecodes),
                       FBP.MKF (320x200 8-bit indexed bitmaps), and MGO.MKF cutscene/title/ending sprites
                       (default: 0x47/0x49/571/572/0x27b) with cutscene-manifest.json.
                       Supports --rng-ids all|none|<comma-list>, --fbp-ids default|all|none|<comma-list>,
                       and --mgo-ids default|all|none|<comma-list>.
                       Writes a new or empty directory; links are rejected.
    """);
return 0;
