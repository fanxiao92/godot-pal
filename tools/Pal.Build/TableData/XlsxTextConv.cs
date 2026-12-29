using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Pal.Build.TableData;

public static class XlsxTextConv
{
    private static readonly XNamespace MainNs = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace OfficeRelNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace PackageRelNs = "http://schemas.openxmlformats.org/package/2006/relationships";

    public static string ConvertFile(string xlsxPath)
    {
        if (string.IsNullOrWhiteSpace(xlsxPath))
        {
            throw new ArgumentException("XLSX file path must not be empty.", nameof(xlsxPath));
        }

        var fullPath = Path.GetFullPath(xlsxPath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"XLSX file not found: {xlsxPath}", fullPath);
        }

        using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return ConvertStream(stream, xlsxPath);
    }

    public static string ConvertStream(Stream stream, string sourceLabel = "<stream>")
    {
        ArgumentNullException.ThrowIfNull(stream);

        ZipArchive archive;
        try
        {
            archive = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
        }
        catch (InvalidDataException ex)
        {
            throw new InvalidDataException($"Invalid XLSX archive '{sourceLabel}': {ex.Message}", ex);
        }

        using (archive)
        {
            var entries = BuildEntryLookup(archive);

            var workbookDoc = LoadRequiredXml(entries, "xl/workbook.xml", sourceLabel);
            var relsDoc = LoadRequiredXml(entries, "xl/_rels/workbook.xml.rels", sourceLabel);
            var relationships = ParseRelationships(relsDoc, sourceLabel);
            var sharedStrings = LoadOptionalSharedStrings(entries, sourceLabel);
            var sheets = ParseSheetDescriptors(workbookDoc, relationships, sourceLabel);

            var sb = new StringBuilder();
            for (var i = 0; i < sheets.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('\n');
                }

                var sheet = sheets[i];
                sb.Append("=== Sheet: ");
                sb.Append(EscapeSingleLine(sheet.Name));
                sb.Append(" ===\n");

                var sheetDoc = LoadRequiredXml(entries, sheet.EntryPath, $"{sourceLabel} (sheet '{sheet.Name}')");
                RenderWorksheet(sb, sheetDoc, sharedStrings, sourceLabel, sheet.Name);
            }

            return sb.ToString();
        }
    }

    private static Dictionary<string, ZipArchiveEntry> BuildEntryLookup(ZipArchive archive)
    {
        var map = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in archive.Entries)
        {
            var normalized = NormalizeZipEntryPath(entry.FullName);
            if (!string.IsNullOrEmpty(normalized))
            {
                map[normalized] = entry;
            }
        }

        return map;
    }

    private static XDocument LoadRequiredXml(
        Dictionary<string, ZipArchiveEntry> entries,
        string entryPath,
        string sourceLabel)
    {
        if (!entries.TryGetValue(entryPath, out var entry))
        {
            throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': missing required entry '{entryPath}'.");
        }

        return LoadXmlEntry(entry, entryPath, sourceLabel);
    }

    private static XDocument LoadXmlEntry(ZipArchiveEntry entry, string entryPath, string sourceLabel)
    {
        try
        {
            using var entryStream = entry.Open();
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            };
            using var reader = XmlReader.Create(entryStream, settings);
            return XDocument.Load(reader, LoadOptions.PreserveWhitespace);
        }
        catch (Exception ex) when (ex is XmlException or InvalidDataException or IOException)
        {
            throw new InvalidDataException(
                $"Invalid XLSX XML in '{sourceLabel}' entry '{entryPath}': {ex.Message}",
                ex);
        }
    }

    private static Dictionary<string, string> ParseRelationships(XDocument relsDoc, string sourceLabel)
    {
        var root = relsDoc.Root;
        if (root is null || root.Name != PackageRelNs + "Relationships")
        {
            throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': malformed xl/_rels/workbook.xml.rels root.");
        }

        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var rel in root.Elements(PackageRelNs + "Relationship"))
        {
            var id = rel.Attribute("Id")?.Value;
            var target = rel.Attribute("Target")?.Value;
            if (!string.IsNullOrWhiteSpace(id) && !string.IsNullOrWhiteSpace(target))
            {
                result[id] = ResolveWorkbookTargetPath(target);
            }
        }

        return result;
    }

    private static List<SheetDescriptor> ParseSheetDescriptors(
        XDocument workbookDoc,
        Dictionary<string, string> relationships,
        string sourceLabel)
    {
        var root = workbookDoc.Root;
        if (root is null || root.Name != MainNs + "workbook")
        {
            throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': malformed xl/workbook.xml root.");
        }

        var sheetsElement = root.Element(MainNs + "sheets");
        if (sheetsElement is null)
        {
            throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': missing <sheets> element in xl/workbook.xml.");
        }

        var descriptors = new List<SheetDescriptor>();
        var orderIndex = 0;
        foreach (var sheetEl in sheetsElement.Elements(MainNs + "sheet"))
        {
            var name = sheetEl.Attribute("name")?.Value;
            var relId = sheetEl.Attribute(OfficeRelNs + "id")?.Value;
            if (string.IsNullOrEmpty(name))
            {
                throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': <sheet> entry is missing 'name'.");
            }

            if (string.IsNullOrEmpty(relId) || !relationships.TryGetValue(relId, out var targetPath))
            {
                throw new InvalidDataException(
                    $"Invalid XLSX workbook '{sourceLabel}': sheet '{name}' references unknown relationship '{relId ?? "<missing>"}'.");
            }

            descriptors.Add(new SheetDescriptor(name, targetPath, orderIndex++));
        }

        descriptors.Sort(static (left, right) =>
        {
            var cmp = StringComparer.Ordinal.Compare(left.Name, right.Name);
            return cmp != 0 ? cmp : left.OriginalOrder.CompareTo(right.OriginalOrder);
        });

        return descriptors;
    }

    private static IReadOnlyList<string>? LoadOptionalSharedStrings(
        Dictionary<string, ZipArchiveEntry> entries,
        string sourceLabel)
    {
        if (!entries.TryGetValue("xl/sharedStrings.xml", out var entry))
        {
            return null;
        }

        var doc = LoadXmlEntry(entry, "xl/sharedStrings.xml", sourceLabel);
        var root = doc.Root;
        if (root is null || root.Name != MainNs + "sst")
        {
            throw new InvalidDataException($"Invalid XLSX workbook '{sourceLabel}': malformed xl/sharedStrings.xml root.");
        }

        var strings = new List<string>();
        foreach (var si in root.Elements(MainNs + "si"))
        {
            strings.Add(ExtractRichTextContainer(si));
        }

        return strings;
    }

    private static void RenderWorksheet(
        StringBuilder sb,
        XDocument sheetDoc,
        IReadOnlyList<string>? sharedStrings,
        string sourceLabel,
        string sheetName)
    {
        var root = sheetDoc.Root;
        if (root is null || root.Name != MainNs + "worksheet")
        {
            throw new InvalidDataException(
                $"Invalid XLSX workbook '{sourceLabel}': malformed worksheet root for sheet '{sheetName}'.");
        }

        var sheetData = root.Element(MainNs + "sheetData");
        if (sheetData is null)
        {
            sb.Append("(empty)\n");
            return;
        }

        var parsedRows = new List<(int RowNumber, SortedDictionary<int, string> Cells)>();
        var lastRowNumber = 0;

        foreach (var rowEl in sheetData.Elements(MainNs + "row"))
        {
            var rowAttr = rowEl.Attribute("r")?.Value;
            int rowNumber;
            if (!string.IsNullOrWhiteSpace(rowAttr))
            {
                if (!int.TryParse(rowAttr, NumberStyles.Integer, CultureInfo.InvariantCulture, out rowNumber) || rowNumber <= 0)
                {
                    throw new InvalidDataException(
                        $"Invalid XLSX row index '{rowAttr}' in '{sourceLabel}' sheet '{sheetName}'.");
                }
            }
            else
            {
                rowNumber = lastRowNumber + 1;
            }

            lastRowNumber = rowNumber;

            var cells = new SortedDictionary<int, string>();
            var lastColIndex = -1;

            foreach (var cellEl in rowEl.Elements(MainNs + "c"))
            {
                var cellRef = cellEl.Attribute("r")?.Value;
                var colIndex = !string.IsNullOrWhiteSpace(cellRef)
                    ? ParseColumnIndex(cellRef, sourceLabel, sheetName)
                    : lastColIndex + 1;
                lastColIndex = colIndex;

                var renderedCell = RenderCell(cellEl, sharedStrings, sourceLabel, sheetName, cellRef ?? $"R{rowNumber}C{colIndex + 1}");
                if (!string.IsNullOrEmpty(renderedCell))
                {
                    cells[colIndex] = renderedCell;
                }
            }

            if (cells.Count > 0)
            {
                parsedRows.Add((rowNumber, cells));
            }
        }

        if (parsedRows.Count == 0)
        {
            sb.Append("(empty)\n");
            return;
        }

        parsedRows.Sort(static (a, b) => a.RowNumber.CompareTo(b.RowNumber));

        foreach (var (rowNumber, cells) in parsedRows)
        {
            var maxCol = cells.Keys.Max();
            sb.Append('R');
            sb.Append(rowNumber.ToString(CultureInfo.InvariantCulture));
            for (var col = 0; col <= maxCol; col++)
            {
                sb.Append('\t');
                if (cells.TryGetValue(col, out var value))
                {
                    sb.Append(EscapeSingleLine(value));
                }
            }

            sb.Append('\n');
        }
    }

    private static string RenderCell(
        XElement cellEl,
        IReadOnlyList<string>? sharedStrings,
        string sourceLabel,
        string sheetName,
        string cellRef)
    {
        var type = cellEl.Attribute("t")?.Value;
        var formulaEl = cellEl.Element(MainNs + "f");
        var valueEl = cellEl.Element(MainNs + "v");
        var inlineStrEl = cellEl.Element(MainNs + "is");

        string? valueText = type switch
        {
            "s" => ResolveSharedString(valueEl?.Value, sharedStrings, sourceLabel, sheetName, cellRef),
            "inlineStr" => inlineStrEl is null ? string.Empty : ExtractRichTextContainer(inlineStrEl),
            "b" => FormatBoolean(valueEl?.Value),
            "str" or "e" or "n" or null or "" => valueEl?.Value,
            _ => valueEl?.Value,
        };

        if (formulaEl is not null)
        {
            var formulaText = formulaEl.Value;
            string formulaDisplay;
            if (!string.IsNullOrEmpty(formulaText))
            {
                formulaDisplay = "=" + formulaText;
            }
            else
            {
                var sharedIndex = formulaEl.Attribute("si")?.Value;
                formulaDisplay = !string.IsNullOrEmpty(sharedIndex)
                    ? $"=[shared#{sharedIndex}]"
                    : "=";
            }

            return !string.IsNullOrEmpty(valueText)
                ? $"{formulaDisplay} [cached={valueText}]"
                : formulaDisplay;
        }

        return valueText ?? string.Empty;
    }

    private static string ResolveSharedString(
        string? rawIndex,
        IReadOnlyList<string>? sharedStrings,
        string sourceLabel,
        string sheetName,
        string cellRef)
    {
        if (string.IsNullOrWhiteSpace(rawIndex))
        {
            return string.Empty;
        }

        if (sharedStrings is null)
        {
            throw new InvalidDataException(
                $"Invalid XLSX workbook '{sourceLabel}': sheet '{sheetName}' cell '{cellRef}' references shared string '{rawIndex}' but xl/sharedStrings.xml is missing.");
        }

        if (!int.TryParse(rawIndex, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx)
            || idx < 0
            || idx >= sharedStrings.Count)
        {
            throw new InvalidDataException(
                $"Invalid XLSX workbook '{sourceLabel}': sheet '{sheetName}' cell '{cellRef}' has out-of-range shared string index '{rawIndex}' (count={sharedStrings.Count}).");
        }

        return sharedStrings[idx];
    }

    private static string FormatBoolean(string? raw) => raw switch
    {
        "1" => "TRUE",
        "0" => "FALSE",
        null => string.Empty,
        _ => raw,
    };

    private static string ExtractRichTextContainer(XElement container)
    {
        var sb = new StringBuilder();
        foreach (var child in container.Elements())
        {
            if (child.Name == MainNs + "t")
            {
                sb.Append(child.Value);
            }
            else if (child.Name == MainNs + "r")
            {
                foreach (var runText in child.Elements(MainNs + "t"))
                {
                    sb.Append(runText.Value);
                }
            }
        }

        return sb.ToString();
    }

    private static int ParseColumnIndex(string cellRef, string sourceLabel, string sheetName)
    {
        var index = 0;
        var letterCount = 0;
        foreach (var ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                index = (index * 26) + (ch - 'A' + 1);
                letterCount++;
            }
            else if (ch is >= 'a' and <= 'z')
            {
                index = (index * 26) + (ch - 'a' + 1);
                letterCount++;
            }
            else
            {
                break;
            }
        }

        if (letterCount == 0)
        {
            throw new InvalidDataException(
                $"Invalid XLSX cell reference '{cellRef}' in '{sourceLabel}' sheet '{sheetName}'.");
        }

        return index - 1;
    }

    private static string ResolveWorkbookTargetPath(string rawTarget)
    {
        var normalized = rawTarget.Replace('\\', '/');
        if (normalized.StartsWith('/'))
        {
            return NormalizeZipEntryPath(normalized);
        }

        return NormalizeZipEntryPath("xl/" + normalized);
    }

    private static string NormalizeZipEntryPath(string path)
    {
        var parts = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>(parts.Length);
        foreach (var part in parts)
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }

                continue;
            }

            stack.Add(part);
        }

        return string.Join('/', stack);
    }

    private static string EscapeSingleLine(string value)
    {
        if (value.IndexOfAny(['\r', '\n', '\t']) < 0)
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 4);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '\r')
            {
                if (i + 1 < value.Length && value[i + 1] == '\n')
                {
                    i++;
                }

                sb.Append("\\n");
            }
            else if (ch == '\n')
            {
                sb.Append("\\n");
            }
            else if (ch == '\t')
            {
                sb.Append("\\t");
            }
            else
            {
                sb.Append(ch);
            }
        }

        return sb.ToString();
    }

    private sealed record SheetDescriptor(string Name, string EntryPath, int OriginalOrder);
}
