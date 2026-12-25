using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pal.Extract;

public static class DialogueLanguageExporter
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    internal static void Export(string input, string reference, string output)
    {
        string destination = ExportPaths.Validate(input, output, ["m_chs.slf", "m_eng.slf", "RGM.MKF", "DATA.MKF"]);
        string zhPath = Path.Combine(input, "m_chs.slf");
        string enPath = Path.Combine(input, "m_eng.slf");
        string zhContent = ReadStrictUtf8(zhPath);
        string enContent = ReadStrictUtf8(enPath);
        var chinese = Parse(zhPath, zhContent, "zh-Hans");
        var english = Parse(enPath, enContent, "en");
        Directory.CreateDirectory(destination);
        DialogueImageExporter.Export(input, destination);
        string zhJsonPath = Path.Combine(destination, "zh-Hans.json");
        string enJsonPath = Path.Combine(destination, "en.json");
        Write(zhJsonPath, chinese);
        Write(enJsonPath, english);
        IReadOnlySet<int> unionCodepoints = CollectFourClassFontCodepoints(
            ReadMessageCodepoints(zhJsonPath, enJsonPath),
            zhContent,
            enContent,
            Path.GetFileName(zhPath),
            Path.GetFileName(enPath));
        DialogueFontExporter.Export(reference, destination, unionCodepoints);
        Write(Path.Combine(destination, "index.json"), new
        {
            formatVersion = 1,
            defaultLanguage = "zh-Hans",
            languages = new[] { "en", "zh-Hans" },
            messageReferences = "original-start-message-id-and-span",
            fontCodepointClasses = new[]
            {
                "BEGIN MESSAGE",
                "BEGIN WORDS",
                "ASCII 0x20..0x7E",
                "desktop-extension-ui-manifest"
            }
        });
    }

    /// <summary>Computes the 4-class bitmap font codepoint union:
    /// <c>[BEGIN MESSAGE] ∪ [BEGIN WORDS] ∪ ASCII 0x20..0x7E ∪ DesktopExtensionUiStrings</c> (#415 / M14-4).</summary>
    public static IReadOnlySet<int> CollectFourClassFontCodepoints(
        string zhSlfContent,
        string enSlfContent,
        string zhSourceName = "m_chs.slf",
        string enSourceName = "m_eng.slf")
    {
        ArgumentNullException.ThrowIfNull(zhSlfContent);
        ArgumentNullException.ThrowIfNull(enSlfContent);
        var messageCodepoints = new HashSet<int>();
        CollectMessageCodepointsFromSlf(zhSlfContent, zhSourceName, messageCodepoints);
        CollectMessageCodepointsFromSlf(enSlfContent, enSourceName, messageCodepoints);
        return CollectFourClassFontCodepoints(messageCodepoints, zhSlfContent, enSlfContent, zhSourceName, enSourceName);
    }

    private static IReadOnlySet<int> CollectFourClassFontCodepoints(
        IEnumerable<int> messageCodepoints,
        string zhSlfContent,
        string enSlfContent,
        string zhSourceName,
        string enSourceName)
    {
        var union = new HashSet<int>(messageCodepoints);

        // Class 2: [BEGIN WORDS] vocabulary from both SLF files
        foreach (CampaignWordEntry entry in CampaignDataExporter.ParseSlfWords(zhSlfContent, zhSourceName))
            DesktopExtensionUiStrings.AddRunes(union, entry.Text);
        foreach (CampaignWordEntry entry in CampaignDataExporter.ParseSlfWords(enSlfContent, enSourceName))
            DesktopExtensionUiStrings.AddRunes(union, entry.Text);

        // Class 3: Full printable ASCII (0x20..0x7E)
        union.UnionWith(DesktopExtensionUiStrings.CollectPrintableAsciiCodepoints());

        // Class 4: Separated desktop-extension UI string manifest
        union.UnionWith(DesktopExtensionUiStrings.CollectDesktopExtensionCodepoints());

        return union;
    }

    private static string ReadStrictUtf8(string path)
    {
        if (!File.Exists(path)) throw new InvalidDataException($"Missing required language source '{Path.GetFileName(path)}'.");
        byte[] bytes = File.ReadAllBytes(path);
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException exception)
        {
            throw new InvalidDataException($"{Path.GetFileName(path)} is not valid UTF-8.", exception);
        }
    }

    private static void CollectMessageCodepointsFromSlf(string source, string sourceName, ISet<int> target)
    {
        using var reader = new StringReader(source);
        string? line;
        string state = "outside";
        int lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (state == "outside")
            {
                if (line.StartsWith("[BEGIN MESSAGE]", StringComparison.Ordinal))
                    state = "message";
                else if (line.StartsWith("[BEGIN ", StringComparison.Ordinal))
                    state = OtherSectionName(line);
                continue;
            }
            if (state == "message")
            {
                if (line.StartsWith("[END MESSAGE]", StringComparison.Ordinal))
                    state = "outside";
                else if (line != "[CLEAR MESSAGE]")
                    DesktopExtensionUiStrings.AddRunes(target, line);
                continue;
            }
            if (line.StartsWith("[END ", StringComparison.Ordinal))
                state = "outside";
        }
        if (state == "message")
            throw new InvalidDataException($"{sourceName}:{lineNumber}: message section is not terminated.");
    }

    private static object Parse(string path, string source, string language)
    {
        byte[] bytes = File.ReadAllBytes(path);

        var messages = new List<object>();
        var identities = new HashSet<(int Start, int End)>();
        using var reader = new StringReader(source);
        string? line;
        string state = "outside";
        int sectionStart = 0;
        bool hasTargetRange = false;
        List<object>? entries = null;
        int lineNumber = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNumber++;
            if (state == "outside")
            {
                if (line.StartsWith("[BEGIN MESSAGE]", StringComparison.Ordinal))
                {
                    if (!TryMarker(line, "[BEGIN MESSAGE]", out int start))
                        throw Invalid(path, lineNumber, "message start ID is invalid");
                    if (start is < 0 or > ushort.MaxValue)
                        throw Invalid(path, lineNumber, "message start ID is outside the WORD range");
                    sectionStart = start;
                    entries = [];
                    state = "message";
                }
                else if (line.StartsWith("[BEGIN ", StringComparison.Ordinal))
                {
                    state = OtherSectionName(line);
                }
                continue;
            }
            if (state == "message")
            {
                if (line.StartsWith("[END MESSAGE]", StringComparison.Ordinal))
                {
                    if (!TryMarker(line, "[END MESSAGE]", out int end))
                        throw Invalid(path, lineNumber, "message end ID is invalid");
                    if (end < sectionStart || end > ushort.MaxValue)
                        throw Invalid(path, lineNumber, "message range is invalid");
                    if (entries!.Count == 0)
                        throw Invalid(path, lineNumber, "message range has no entries");
                    if (!identities.Add((sectionStart, end)))
                        throw Invalid(path, lineNumber, "duplicate message range");
                    messages.Add(new
                    {
                        startMessageId = sectionStart,
                        endMessageId = end,
                        entries = entries
                    });
                    if (sectionStart == 61 && end == 62) hasTargetRange = true;
                    entries = null;
                    state = "outside";
                }
                else if (line == "[CLEAR MESSAGE]")
                {
                    entries!.Add(new { kind = "clear", text = (string?)null });
                }
                else
                {
                    entries!.Add(new { kind = "text", text = line });
                }
                continue;
            }
            if (line.StartsWith("[END ", StringComparison.Ordinal)) state = "outside";
        }
        if (state == "message") throw Invalid(path, lineNumber, "message section is not terminated");
        if (messages.Count == 0) throw new InvalidDataException($"{Path.GetFileName(path)} contains no message sections.");
        if (!hasTargetRange) throw new InvalidDataException($"{Path.GetFileName(path)} is missing required target message range 61+1.");

        return new
        {
            formatVersion = 1,
            language,
            source = new { file = Path.GetFileName(path), sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes)) },
            words = CampaignDataExporter.ParseSlfWords(source, Path.GetFileName(path))
                .Select(word => new { id = word.Id, text = word.Text }),
            messages
        };
    }

    private static string OtherSectionName(string marker)
    {
        int end = marker.IndexOf(']');
        return end > 7 ? marker[7..end] : "ignored";
    }

    private static bool TryMarker(string line, string marker, out int value)
    {
        value = 0;
        if (!line.StartsWith(marker, StringComparison.Ordinal)) return false;
        string remainder = line[marker.Length..].Trim();
        return int.TryParse(remainder, System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out value);
    }

    private static InvalidDataException Invalid(string path, int line, string reason) =>
        new($"{Path.GetFileName(path)}:{line}: {reason}.");

    private static IEnumerable<int> ReadMessageCodepoints(params string[] paths)
    {
        var codepoints = new HashSet<int>();
        foreach (string path in paths)
        {
            using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(path));
            foreach (JsonElement message in document.RootElement.GetProperty("messages").EnumerateArray())
                foreach (JsonElement entry in message.GetProperty("entries").EnumerateArray())
                    if (entry.GetProperty("kind").GetString() == "text")
                        foreach (Rune rune in entry.GetProperty("text").GetString()!.EnumerateRunes())
                            codepoints.Add(rune.Value);
        }
        return codepoints;
    }

    private static void Write(string path, object document)
    {
        using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        JsonSerializer.Serialize(stream, document, new JsonSerializerOptions { WriteIndented = true });
    }
}
