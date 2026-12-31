using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Text;

namespace Pal.Build.Testing;

// Wire compatibility only: xUnit 2.9.3 TestMethodTestCase.GetUniqueID and VS 3.1.4 VsDiscoverySink.
// This is an adapter identifier, never a receipt digest or proof of the assembly's provenance.
internal sealed class CiXunitRowId(MetadataReader metadata, string assembly, string directory)
{
    internal static Guid ForCase(string assembly, string type, string method, string? arguments = null)
    {
        var fields = $"{assembly}\0{type}\0{method}\0";
        if (arguments != null) fields += arguments + "\0";
        var unique = Convert.ToHexStringLower(SHA1.HashData(Encoding.UTF8.GetBytes(fields)));
        var adapter = Encoding.Unicode.GetBytes("executor://xunit/VsTestRunner3/netcore/" + unique);
        return new Guid(SHA1.HashData(adapter).AsSpan(0, 16));
    }

    private static readonly (string Name, string FileName)[] FixedEnumAssemblies =
    [
        ("Pal.Core", "Pal.Core.dll"),
        ("Pal.Gameplay.GAS", "Pal.Gameplay.GAS.dll"),
        ("Pal.Gameplay.Inventory", "Pal.Gameplay.Inventory.dll"),
        ("Pal.Gameplay.Interaction", "Pal.Gameplay.Interaction.dll"),
        ("Pal.Gameplay.Narrative", "Pal.Gameplay.Narrative.dll"),
        ("Pal.Gameplay.TableData", "Pal.Gameplay.TableData.dll"),
        ("Pal.Rpg", "Pal.Rpg.dll"),
    ];

    private sealed record Parameter(string Type, bool Nullable, string? Default);
    private Dictionary<string, HashSet<string>>? dependencyEnums;

    internal Guid[]? InlineRows(MethodDefinition method, string type, string name, IEnumerable<CustomAttribute> attributes)
    {
        var signature = metadata.GetBlobReader(method.Signature);
        if (signature.ReadSignatureHeader().IsGeneric) return null;
        var count = signature.ReadCompressedInteger();
        if (count is < 1 or > 64) return null;
        var result = signature.ReadSignatureTypeCode();
        if (result == SignatureTypeCode.TypeHandle) signature.ReadTypeHandle(); // e.g. Task
        else if (result != SignatureTypeCode.Void) return null;
        var parameters = new Parameter[count];
        var pack = false;
        var index = 0;
        foreach (var handle in method.GetParameters())
        {
            var parameter = metadata.GetParameter(handle);
            if (parameter.SequenceNumber == 0) continue;
            if (parameter.SequenceNumber != index + 1 || index >= count) return null;
            var kind = signature.ReadSignatureTypeCode();
            var nullable = kind == SignatureTypeCode.GenericTypeInstance;
            if (nullable)
            {
                if (signature.ReadSignatureTypeCode() != SignatureTypeCode.TypeHandle ||
                    !IsSystemType(metadata, signature.ReadTypeHandle(), "Nullable`1") || signature.ReadCompressedInteger() != 1) return null;
                kind = signature.ReadSignatureTypeCode();
            }
            var target = kind switch
            {
                SignatureTypeCode.TypeHandle => EnumName(signature.ReadTypeHandle()),
                SignatureTypeCode.SZArray when !nullable => signature.ReadSignatureTypeCode() switch
                {
                    SignatureTypeCode.Byte => "System.Byte[]",
                    SignatureTypeCode.String => "System.String[]",
                    _ => null,
                },
                >= SignatureTypeCode.Boolean and <= SignatureTypeCode.String or SignatureTypeCode.Object => "System." + kind,
                _ => null,
            };
            if (target == null) return null;
            foreach (var item in parameter.GetCustomAttributes())
            {
                var ctor = metadata.GetCustomAttribute(item).Constructor;
                if (ctor.Kind != HandleKind.MemberReference ||
                    !IsSystemType(metadata, metadata.GetMemberReference((MemberReferenceHandle)ctor).Parent, "ParamArrayAttribute")) continue;
                // The repository only needs standalone params string[]. Do not guess about mixed or nested params.
                if (count != 1 || target != "System.String[]") return null;
                pack = true;
            }
            string? fallback = null;
            if (!parameter.GetDefaultValue().IsNil)
            {
                var constant = metadata.GetConstant(parameter.GetDefaultValue());
                var reader = metadata.GetBlobReader(constant.Value);
                fallback = constant.TypeCode switch
                {
                    ConstantTypeCode.Int32 when target == "System.Int32" => Scalar("Int32", reader.ReadInt32()),
                    ConstantTypeCode.Boolean when target == "System.Boolean" => Scalar("Boolean", reader.ReadBoolean()),
                    _ => null,
                };
            }
            parameters[index++] = new(target, nullable || target is "System.String" or "System.Object", fallback);
        }
        if (index != count || signature.RemainingBytes != 0) return null;
        var ids = new HashSet<Guid>();
        foreach (var attribute in attributes)
        {
            var blob = metadata.GetBlobReader(attribute.Value);
            var arguments = Arguments(ref blob, parameters, pack);
            if (arguments == null || !ids.Add(ForCase(assembly, type, name, arguments))) return null;
        }
        return ids.Count == 0 ? null : ids.Order().ToArray();
    }

    private static bool IsSystemType(MetadataReader reader, EntityHandle handle, string name)
    {
        if (handle.Kind != HandleKind.TypeReference) return false;
        var type = reader.GetTypeReference((TypeReferenceHandle)handle);
        return reader.StringComparer.Equals(type.Namespace, "System") && reader.StringComparer.Equals(type.Name, name);
    }

    // Only Int32-backed enums from this module or fixed repository dependencies. Never open a path from an attribute.
    private string? EnumName(EntityHandle handle)
    {
        if (handle.Kind == HandleKind.TypeDefinition)
        {
            var type = metadata.GetTypeDefinition((TypeDefinitionHandle)handle);
            if (!Int32Enum(metadata, type)) return null;
            var name = metadata.GetString(type.Name);
            if (type.IsNested)
            {
                type = metadata.GetTypeDefinition(type.GetDeclaringType());
                if (type.IsNested) return null;
                name = metadata.GetString(type.Name) + "+" + name;
            }
            return $"{metadata.GetString(type.Namespace)}.{name}, {assembly}";
        }
        if (handle.Kind != HandleKind.TypeReference) return null;
        var reference = metadata.GetTypeReference((TypeReferenceHandle)handle);
        if (reference.ResolutionScope.Kind != HandleKind.AssemblyReference) return null;
        var referenceName = metadata.GetAssemblyReference((AssemblyReferenceHandle)reference.ResolutionScope).Name;
        var dependency = FixedEnumAssemblies.FirstOrDefault(item => metadata.StringComparer.Equals(referenceName, item.Name));
        if (dependency.Name == null) return null;
        var fullName = metadata.GetString(reference.Namespace) + "." + metadata.GetString(reference.Name);
        dependencyEnums ??= new(StringComparer.Ordinal);
        if (!dependencyEnums.TryGetValue(dependency.Name, out var enums))
            dependencyEnums[dependency.Name] = enums = ReadDependencyEnums(dependency.Name, dependency.FileName);
        return enums.Contains(fullName) ? $"{fullName}, {dependency.Name}" : null;
    }

    private HashSet<string> ReadDependencyEnums(string dependencyName, string fileName)
    {
        var path = Path.Combine(directory, fileName);
        if (!File.Exists(path)) return [];
        using var stream = File.OpenRead(path);
        using var image = new PEReader(stream);
        var reader = image.GetMetadataReader();
        if (!reader.StringComparer.Equals(reader.GetAssemblyDefinition().Name, dependencyName)) return [];
        return reader.TypeDefinitions.Select(reader.GetTypeDefinition).Where(t => !t.IsNested && Int32Enum(reader, t))
            .Select(t => reader.GetString(t.Namespace) + "." + reader.GetString(t.Name)).ToHashSet(StringComparer.Ordinal);
    }

    private static bool Int32Enum(MetadataReader reader, TypeDefinition type)
    {
        if (!IsSystemType(reader, type.BaseType, "Enum")) return false;
        var fields = type.GetFields().Select(reader.GetFieldDefinition).Where(f => reader.StringComparer.Equals(f.Name, "value__")).ToArray();
        if (fields.Length != 1) return false;
        var signature = reader.GetBlobReader(fields[0].Signature);
        return signature.ReadSignatureHeader().Kind == SignatureKind.Field && signature.ReadSignatureTypeCode() == SignatureTypeCode.Int32 &&
            signature.RemainingBytes == 0;
    }

    private static string? Arguments(ref BlobReader blob, Parameter[] parameters, bool pack)
    {
        if (blob.ReadUInt16() != 1) return null;
        var count = blob.ReadInt32();
        if (count is < -1 or > 64 || !pack && count > parameters.Length) return null;
        var items = new List<string>();
        if (pack)
        {
            if (count < 0) return null;
            var values = new List<string>();
            for (var i = 0; i < count; i++)
            {
                if (blob.ReadSerializationTypeCode() != SerializationTypeCode.String || blob.ReadSerializedString() is not { } text) return null;
                values.Add(Text(text));
            }
            items.Add("System.String[]:" + ArrayData("System.String", values));
        }
        else for (var i = 0; i < parameters.Length; i++)
        {
            var parameter = parameters[i];
            var value = i < count ? Item(ref blob, parameter) : count == -1 && i == 0 ?
                (parameter.Nullable ? "System.Object" : null) : parameter.Default;
            if (value == null) return null;
            items.Add(value);
        }
        if (blob.RemainingBytes != 2 || blob.ReadUInt16() != 0) return null;
        return "System.Object[]:" + ArrayData("System.Object", items);
    }

    private static string? Item(ref BlobReader blob, Parameter parameter)
    {
        var kind = blob.ReadSerializationTypeCode();
        var target = parameter.Type;
        if (kind == SerializationTypeCode.String)
        {
            var value = blob.ReadSerializedString();
            if (value == null) return parameter.Nullable ? "System.Object" : null;
            return target is "System.String" or "System.Object" ? Text(value) : null;
        }
        if (kind == SerializationTypeCode.Enum)
        {
            var serialized = blob.ReadSerializedString();
            var local = target.Split(',')[0];
            if (!target.Contains(", ") || serialized == null || serialized != local && serialized != target &&
                !serialized.StartsWith(target + ", Version=", StringComparison.Ordinal)) return null;
            return target + ":" + blob.ReadInt32().ToString(CultureInfo.InvariantCulture);
        }
        if (kind == SerializationTypeCode.SZArray)
        {
            var element = blob.ReadSerializationTypeCode();
            var length = blob.ReadInt32();
            if (length is < 0 or > 4096 || target != $"System.{element}[]") return null;
            if (element == SerializationTypeCode.Byte) return target + ":" + Bytes(blob.ReadBytes(length));
            if (element != SerializationTypeCode.String) return null;
            var values = new List<string>();
            for (var i = 0; i < length; i++) values.Add(blob.ReadSerializedString() is { } text ? Text(text) : "System.Object");
            return target + ":" + ArrayData("System.String", values);
        }
        // ResolveMethodArguments retains the boxed literal until invocation, even for narrower integer parameters.
        if (kind == SerializationTypeCode.Int32)
        {
            var value = blob.ReadInt32();
            var fits = target switch
            {
                "System.Object" or "System.Int32" or "System.Int64" => true,
                "System.Byte" => value is >= byte.MinValue and <= byte.MaxValue,
                "System.Int16" => value is >= short.MinValue and <= short.MaxValue,
                "System.UInt16" => value is >= ushort.MinValue and <= ushort.MaxValue,
                "System.UInt32" => value >= 0,
                _ => false,
            };
            return fits ? Scalar("Int32", value) : null;
        }
        if (target != "System.Object" && target != "System." + kind) return null;
        return kind switch
        {
            SerializationTypeCode.Boolean => Scalar("Boolean", blob.ReadBoolean()),
            SerializationTypeCode.Char => Scalar("Char", blob.ReadUInt16()),
            SerializationTypeCode.SByte => Scalar("SByte", blob.ReadSByte()),
            SerializationTypeCode.Byte => Scalar("Byte", blob.ReadByte()),
            SerializationTypeCode.Int16 => Scalar("Int16", blob.ReadInt16()),
            SerializationTypeCode.UInt16 => Scalar("UInt16", blob.ReadUInt16()),
            SerializationTypeCode.UInt32 => Scalar("UInt32", blob.ReadUInt32()),
            SerializationTypeCode.Int64 => Scalar("Int64", blob.ReadInt64()),
            SerializationTypeCode.UInt64 => Scalar("UInt64", blob.ReadUInt64()),
            SerializationTypeCode.Single => "System.Single:" + Bytes(blob.ReadBytes(4)),
            SerializationTypeCode.Double => "System.Double:" + Bytes(blob.ReadBytes(8)),
            _ => null,
        };
    }

    // xUnit v2 XunitSerializationInfo.ArraySerializer: one dimension, no trailing newline.
    // Neither the serialized bytes nor the original values leave the declaration reader.
    private static string ArrayData(string element, IReadOnlyList<string> values)
    {
        var length = values.Count.ToString(CultureInfo.InvariantCulture);
        var data = new StringBuilder("ElementType:System.String:").Append(Base64(element))
            .Append("\nRank:System.Int32:1\nTotalLength:System.Int32:").Append(length)
            .Append("\nLength0:System.Int32:").Append(length).Append("\nLowerBound0:System.Int32:0");
        for (var i = 0; i < values.Count; i++)
            data.Append("\nItem").Append(i.ToString(CultureInfo.InvariantCulture)).Append(':').Append(values[i]);
        return Base64(data.ToString());
    }

    private static string Scalar(string kind, object value) => $"System.{kind}:" + Convert.ToString(value, CultureInfo.InvariantCulture);
    private static string Bytes(byte[] bytes) => ArrayData("System.Byte", bytes.Select(b => Scalar("Byte", b)).ToArray());
    private static string Text(string value) => "System.String:" + Base64(value);
    private static string Base64(string value) => Convert.ToBase64String(Encoding.UTF8.GetBytes(value));
}
