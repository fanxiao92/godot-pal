using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pal.Build.Testing;

// A definition slot is scoped to the tested commit. GdUnit's attribute index is not TRX result order.
internal sealed record CiDeclaration(string Type, string Method, bool Parameterized, string[] Categories, Guid? AdapterId = null)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? PlatformException { get; init; }

    internal string Key(string check) => Key(check, Type, Method, AdapterId);
    internal static string Key(string check, string type, string method, Guid? adapterId) =>
        adapterId == null ? $"{check}/{type}/{method}" : $"{check}/{type}/{method}/{adapterId:N}";
}

internal sealed record CiDeclaredRows(string Check, string? AssemblySha256, CiDeclaration[] Rows, int Unresolved)
{
    internal bool Complete => Unresolved == 0 && Rows.Length != 0 && ShadowIdentity.Digest(AssemblySha256);

    internal static bool IsGdUnitCheck(string check) => check is "game:*" or "gas-godot";

    internal bool ValidSupersetExtraRows()
    {
        if (string.IsNullOrWhiteSpace(Check) || Unresolved < 0 || Rows == null ||
            Rows.Any(r => r == null || string.IsNullOrEmpty(r.Type) || string.IsNullOrEmpty(r.Method) ||
                r.Categories == null || r.AdapterId == Guid.Empty) ||
            !ShadowComparison.Unique(Rows.Select(r => r.Key(Check))))
            return false;
        return !Rows.Any(r => r.PlatformException != null);
    }

    // Recheck the declaration grammar on replay. Matching results cannot legitimize a gapped set of slots.
    internal bool ValidRows()
    {
        var gdunit = IsGdUnitCheck(Check);
        var game = Check == "game:*";
        if (Unresolved < 0 || Rows == null || Rows.Any(r => r == null || string.IsNullOrEmpty(r.Type) ||
            string.IsNullOrEmpty(r.Method) || r.Categories == null || gdunit != (r.AdapterId == null) || r.AdapterId == Guid.Empty) ||
            !ShadowComparison.Unique(Rows.Select(r => r.Key(Check)))) return false;
        var exceptions = Rows.Where(r => r.PlatformException != null).ToArray();
        if (exceptions.Length != 0 && (exceptions.Length != 2 || exceptions.Any(r => r.Parameterized ||
            r.PlatformException != CiExtractSkips.Collision || !CiExtractSkips.Eligible(Check, r.Type, r.Method)))) return false;
        if (!gdunit)
        {
            var assembly = VerificationPlan.TestProjectName(Check)!;
            return Rows.Select(r => r.AdapterId).Distinct().Count() == Rows.Length && Rows.All(r => r.Categories.Length == 0 &&
                r.Parameterized != (r.AdapterId == CiXunitRowId.ForCase(assembly, r.Type, r.Method)));
        }

        if (!game && Rows.Any(r => r.Categories.Length != 0)) return false;

        foreach (var group in Rows.GroupBy(r => (r.Type, Name: r.Method.Split(':')[0])))
        {
            var name = group.Key.Name;
            var count = group.Count();
            if (count == 1)
            {
                if (group.Single().Method != name) return false;
                continue;
            }
            var slots = group.Select(r => r.Method).ToHashSet(StringComparer.Ordinal);
            if (group.Any(r => !r.Parameterized) || !slots.SetEquals(Enumerable.Range(0, count).Select(i => $"{name}:{i}")))
                return false;
        }
        return true;
    }

    // Read the already-built solution, never a test result or an assembly supplied by an artifact.
    // No assembly loading, MemberData execution, extra build, engine launch or test discovery process.
    internal static CiDeclaredRows[] Capture(string root, CancellationToken token)
    {
        var projects = new List<CiDeclaredRows>();
        foreach (var check in VerificationPlan.FullTestChecks)
        {
            token.ThrowIfCancellationRequested();
            var name = VerificationPlan.TestProjectName(check)!;
            var path = Path.Combine(root, "tests", name,
                IsGdUnitCheck(check) ? ".godot/mono/temp/bin/Debug" : "bin/Debug/net10.0", name + ".dll");
            try
            {
                var digest = VerificationStep.Digest(path);
                using var stream = File.OpenRead(path);
                using var image = new PEReader(stream);
                var metadata = image.GetMetadataReader();
                if (metadata.GetString(metadata.GetAssemblyDefinition().Name) != name) throw new InvalidDataException();
                var inventory = Read(check, digest, metadata, Path.GetDirectoryName(path)!);
                if (VerificationStep.Digest(path) != digest) throw new InvalidDataException();
                projects.Add(inventory);
            }
            catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
            {
                // Inventory quality cannot change the outcome of the existing solution build.
                projects.Add(new(check, null, [], 1));
            }
        }
        return projects.ToArray();
    }

    private static CiDeclaredRows Read(string check, string digest, MetadataReader metadata, string directory)
    {
        var gdunit = IsGdUnitCheck(check);
        var game = check == "game:*";
        var assembly = metadata.GetString(metadata.GetAssemblyDefinition().Name);
        var adapter = new CiXunitRowId(metadata, assembly, directory);
        var rows = new List<CiDeclaration>();
        var conditional = new List<int>();
        var unresolved = 0;
        foreach (var handle in metadata.TypeDefinitions)
        {
            var type = metadata.GetTypeDefinition(handle);
            var typeName = metadata.GetString(type.Namespace) + "." + metadata.GetString(type.Name);
            var attributes = Attributes(type.GetCustomAttributes());
            if (gdunit && !attributes.Contains("GdUnit4.TestSuiteAttribute")) continue;
            foreach (var methodHandle in type.GetMethods())
            {
                var method = metadata.GetMethodDefinition(methodHandle);
                var tags = Attributes(method.GetCustomAttributes());
                var theory = !gdunit && tags.Contains("Xunit.TheoryAttribute");
                var definitions = gdunit ? tags["GdUnit4.TestCaseAttribute"].ToArray() :
                    tags["Xunit.FactAttribute"].Concat(tags[CiExtractSkips.Attribute]).ToArray();
                if (!theory && definitions.Length == 0) continue;
                var name = metadata.GetString(method.Name);
                if (!Regex.IsMatch(typeName, @"\APal\.[\w.]{1,200}\z") || !Regex.IsMatch(name, @"\A[\p{L}_]\w{0,239}\z") ||
                    type.IsNested || !gdunit && definitions.Length != (theory ? 0 : 1) || tags.Contains("GdUnit4.DataPointAttribute"))
                {
                    unresolved++;
                    continue;
                }
                if (theory)
                {
                    // A provider or a non-serializable row can collapse the entire method into one runtime case.
                    var ids = tags.Contains("Xunit.MemberDataAttribute") || tags.Contains("Xunit.ClassDataAttribute") ? null :
                        adapter.InlineRows(method, typeName, name, tags["Xunit.InlineDataAttribute"]);
                    if (ids == null) unresolved++;
                    else foreach (var id in ids) rows.Add(new(typeName, name, true, [], id));
                    continue;
                }
                if (!gdunit)
                {
                    if (tags.Contains(CiExtractSkips.Attribute) && definitions[0].Constructor.Kind == HandleKind.MethodDefinition &&
                        CiExtractSkips.Eligible(check, typeName, name)) conditional.Add(rows.Count);
                    rows.Add(new(typeName, name, false, [], CiXunitRowId.ForCase(assembly, typeName, name)));
                    continue;
                }
                string[] categories = [];
                if (game)
                {
                    const string category = "GdUnit4.TestCategoryAttribute";
                    categories = attributes[category].Concat(tags[category]).Select(item =>
                    {
                        var blob = metadata.GetBlobReader(item.Value);
                        if (blob.ReadUInt16() != 1 || blob.ReadSerializedString() is not { } value ||
                            !Regex.IsMatch(value, @"\A[A-Za-z][A-Za-z0-9_-]{0,79}\z")) throw new InvalidDataException();
                        return value;
                    }).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
                    if (categories.Length == 0) throw new InvalidDataException();
                    if (categories.Contains("E2E") || categories.Contains("RealAssets")) continue;
                }
                for (var i = 0; i < definitions.Length; i++)
                {
                    var slot = definitions.Length == 1 ? name : $"{name}:{i}";
                    // The pinned TestCaseAttribute ctor has a single params object[] argument.
                    var blob = metadata.GetBlobReader(definitions[i].Value);
                    if (blob.ReadUInt16() != 1) throw new InvalidDataException();
                    var parameterized = definitions.Length > 1 || blob.ReadInt32() != 0;
                    rows.Add(new(typeName, slot, parameterized, categories));
                }
            }
        }
        if (!ShadowComparison.Unique(rows.Select(row => row.Key(check)))) throw new InvalidDataException();
        if (conditional.Count == 2 && CiExtractSkips.CannotCoexist())
            foreach (var index in conditional) rows[index] = rows[index] with { PlatformException = CiExtractSkips.Collision };
        return new(check, digest, rows.ToArray(), unresolved);

        ILookup<string, CustomAttribute> Attributes(CustomAttributeHandleCollection handles) =>
            handles.Select(h => metadata.GetCustomAttribute(h)).ToLookup(item =>
            {
                if (item.Constructor.Kind == HandleKind.MethodDefinition)
                {
                    var declaring = metadata.GetTypeDefinition(metadata.GetMethodDefinition((MethodDefinitionHandle)item.Constructor).GetDeclaringType());
                    return metadata.GetString(declaring.Namespace) + "." + metadata.GetString(declaring.Name);
                }
                var parent = metadata.GetMemberReference((MemberReferenceHandle)item.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference) return "";
                var reference = metadata.GetTypeReference((TypeReferenceHandle)parent);
                return metadata.GetString(reference.Namespace) + "." + metadata.GetString(reference.Name);
            }, StringComparer.Ordinal);
    }
}
