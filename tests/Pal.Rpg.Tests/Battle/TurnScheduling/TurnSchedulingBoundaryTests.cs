using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Pal.Rpg.Battle.TurnScheduling;
using Xunit;

namespace Pal.Rpg.Tests.Battle.TurnScheduling;

public sealed class TurnSchedulingBoundaryTests
{
    private const string TurnSchedulingNamespace = "Pal.Rpg.Battle.TurnScheduling";
    private const string CoverletTrackerNamespace = "Coverlet.Core.Instrumentation.Tracker";

    private static readonly HashSet<string> AllowedPalRpgAssemblyReferences = new(StringComparer.Ordinal)
    {
        "Pal.Gameplay.GAS",
        "Pal.Gameplay.Interaction",
        "Pal.Gameplay.Inventory",
        "Pal.Gameplay.TableData",
    };

    private static readonly HashSet<string> ForbiddenRelease1Assemblies = new(StringComparer.OrdinalIgnoreCase)
    {
        "Pal.Core",
        "Pal.Game",
        "Pal.BattleSolver",
        "Pal.Extract",
    };

    private static readonly Dictionary<short, OpCode> SingleByteOpCodes = BuildOpCodeMap(singleByte: true);
    private static readonly Dictionary<short, OpCode> MultiByteOpCodes = BuildOpCodeMap(singleByte: false);

    [Fact]
    public void PalRpgAssembly_HasZeroGodotOrRelease1ReferencesAndNoInternalsVisibleTo()
    {
        var assembly = typeof(TurnActionScheduler<>).Assembly;
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.NotEmpty(referencedNames);
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("GdUnit4", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => ForbiddenRelease1Assemblies.Contains(name));

        var palReferences = referencedNames
            .Where(name => name.StartsWith("Pal.", StringComparison.OrdinalIgnoreCase))
            .ToArray();
        Assert.All(palReferences, name => Assert.Contains(name, AllowedPalRpgAssemblyReferences));

        Assert.Empty(assembly.GetCustomAttributes<InternalsVisibleToAttribute>());
    }

    [Fact]
    public void TurnSchedulingNamespace_HasZeroReferencesToGameplayOrNonTurnSchedulingTypes()
    {
        var assembly = typeof(TurnActionScheduler<>).Assembly;
        var turnSchedulingTypes = assembly
            .GetTypes()
            .Where(IsTurnSchedulingType)
            .ToArray();

        Assert.Contains(typeof(TurnActionScheduler<>), turnSchedulingTypes);
        Assert.Contains(typeof(TurnActionSlot<>), turnSchedulingTypes);
        Assert.Contains(typeof(TurnActionRequest<>), turnSchedulingTypes);
        Assert.Contains(typeof(TurnSchedulerState), turnSchedulingTypes);
        Assert.Contains(typeof(TurnActionSlotStatus), turnSchedulingTypes);
        Assert.Contains(typeof(TurnScheduleError), turnSchedulingTypes);

        var violations = new List<string>();
        foreach (var type in turnSchedulingTypes)
        {
            foreach (var referenced in CollectReferencedTypes(type))
            {
                if (TryGetDisallowedDependencyReason(referenced, out var reason))
                {
                    violations.Add($"{type.FullName} -> {referenced.FullName} ({reason})");
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void BoundaryInspector_DetectsDisallowedTypeReferenceInsideMethodBody()
    {
        var referenced = CollectReferencedTypes(typeof(DisallowedBodyReferenceProbe));
        Assert.Contains(referenced, type => TryGetDisallowedDependencyReason(type, out _));
    }

    private static bool IsTurnSchedulingType(Type type)
    {
        var root = type;
        while (root.IsNested && root.DeclaringType is not null)
        {
            root = root.DeclaringType;
        }

        var ns = root.Namespace ?? string.Empty;
        return string.Equals(ns, TurnSchedulingNamespace, StringComparison.Ordinal) ||
               ns.StartsWith(TurnSchedulingNamespace + ".", StringComparison.Ordinal);
    }

    private static bool TryGetDisallowedDependencyReason(Type type, out string reason)
    {
        var asmName = type.Assembly.GetName().Name ?? string.Empty;
        if (asmName.StartsWith("Pal.Gameplay.", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"forbids Pal.Gameplay.* assembly '{asmName}'";
            return true;
        }

        if (asmName.StartsWith("Godot", StringComparison.OrdinalIgnoreCase) ||
            asmName.StartsWith("GdUnit4", StringComparison.OrdinalIgnoreCase))
        {
            reason = $"forbids engine/test assembly '{asmName}'";
            return true;
        }

        if (ForbiddenRelease1Assemblies.Contains(asmName))
        {
            reason = $"forbids Release 1.0 assembly '{asmName}'";
            return true;
        }

        if (string.Equals(asmName, "Pal.Rpg", StringComparison.OrdinalIgnoreCase) &&
            !IsTurnSchedulingType(type) &&
            !IsCoverletInstrumentationTracker(type, asmName))
        {
            reason = $"forbids non-TurnScheduling Pal.Rpg type in namespace '{type.Namespace}'";
            return true;
        }

        reason = string.Empty;
        return false;
    }

    private static bool IsCoverletInstrumentationTracker(Type type, string assemblyName)
    {
        if (!string.Equals(type.Namespace, CoverletTrackerNamespace, StringComparison.Ordinal))
        {
            return false;
        }

        if (!type.IsNotPublic || !type.IsAbstract || !type.IsSealed || type.IsNested)
        {
            return false;
        }

        var expectedPrefix = assemblyName + "_";
        return type.Name.StartsWith(expectedPrefix, StringComparison.Ordinal) &&
               Guid.TryParse(type.Name.AsSpan(expectedPrefix.Length), out _);
    }

    private static HashSet<Type> CollectReferencedTypes(Type rootType)
    {
        var found = new HashSet<Type>();
        const BindingFlags AllDeclared =
            BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.Instance | BindingFlags.Static |
            BindingFlags.DeclaredOnly;

        AddTypeRecursive(rootType.BaseType, found);
        foreach (var iface in rootType.GetInterfaces())
        {
            AddTypeRecursive(iface, found);
        }

        foreach (var genericArg in rootType.GetGenericArguments())
        {
            foreach (var constraint in genericArg.GetGenericParameterConstraints())
            {
                AddTypeRecursive(constraint, found);
            }

            AddCustomAttributeTypes(genericArg.GetCustomAttributesData(), found);
        }

        AddCustomAttributeTypes(rootType.GetCustomAttributesData(), found);

        foreach (var field in rootType.GetFields(AllDeclared))
        {
            AddTypeRecursive(field.FieldType, found);
            AddCustomAttributeTypes(field.GetCustomAttributesData(), found);
        }

        foreach (var property in rootType.GetProperties(AllDeclared))
        {
            AddTypeRecursive(property.PropertyType, found);
            AddCustomAttributeTypes(property.GetCustomAttributesData(), found);
        }

        foreach (var evt in rootType.GetEvents(AllDeclared))
        {
            AddTypeRecursive(evt.EventHandlerType, found);
            AddCustomAttributeTypes(evt.GetCustomAttributesData(), found);
        }

        foreach (var ctor in rootType.GetConstructors(AllDeclared))
        {
            InspectMethodBase(ctor, rootType, found);
        }

        foreach (var method in rootType.GetMethods(AllDeclared))
        {
            AddTypeRecursive(method.ReturnType, found);
            foreach (var genericArg in method.GetGenericArguments())
            {
                foreach (var constraint in genericArg.GetGenericParameterConstraints())
                {
                    AddTypeRecursive(constraint, found);
                }
            }

            InspectMethodBase(method, rootType, found);
        }

        return found;
    }

    private static void InspectMethodBase(MethodBase method, Type declaringType, HashSet<Type> found)
    {
        AddCustomAttributeTypes(method.GetCustomAttributesData(), found);
        foreach (var parameter in method.GetParameters())
        {
            AddTypeRecursive(parameter.ParameterType, found);
            AddCustomAttributeTypes(parameter.GetCustomAttributesData(), found);
        }

        var body = method.GetMethodBody();
        if (body is null)
        {
            return;
        }

        foreach (var local in body.LocalVariables)
        {
            AddTypeRecursive(local.LocalType, found);
        }

        foreach (var clause in body.ExceptionHandlingClauses)
        {
            if (clause.Flags == ExceptionHandlingClauseOptions.Clause)
            {
                AddTypeRecursive(clause.CatchType, found);
            }
        }

        var il = body.GetILAsByteArray();
        if (il is null || il.Length == 0)
        {
            return;
        }

        var genericTypeArgs = declaringType.IsGenericType ? declaringType.GetGenericArguments() : Type.EmptyTypes;
        var genericMethodArgs = method.IsGenericMethod ? method.GetGenericArguments() : Type.EmptyTypes;
        var module = method.Module;

        var offset = 0;
        while (offset < il.Length)
        {
            var code = il[offset++];
            OpCode opCode;
            if (code == 0xFE)
            {
                if (offset >= il.Length)
                {
                    break;
                }

                var second = il[offset++];
                if (!MultiByteOpCodes.TryGetValue(second, out opCode))
                {
                    break;
                }
            }
            else if (!SingleByteOpCodes.TryGetValue(code, out opCode))
            {
                break;
            }

            switch (opCode.OperandType)
            {
                case OperandType.InlineNone:
                    break;
                case OperandType.ShortInlineBrTarget:
                case OperandType.ShortInlineI:
                case OperandType.ShortInlineVar:
                    offset += 1;
                    break;
                case OperandType.InlineVar:
                    offset += 2;
                    break;
                case OperandType.InlineI:
                case OperandType.InlineBrTarget:
                case OperandType.ShortInlineR:
                case OperandType.InlineString:
                case OperandType.InlineSig:
                    offset += 4;
                    break;
                case OperandType.InlineI8:
                case OperandType.InlineR:
                    offset += 8;
                    break;
                case OperandType.InlineSwitch:
                    var count = BitConverter.ToInt32(il, offset);
                    offset += 4 + (count * 4);
                    break;
                case OperandType.InlineType:
                {
                    var token = BitConverter.ToInt32(il, offset);
                    offset += 4;
                    AddTypeRecursive(module.ResolveType(token, genericTypeArgs, genericMethodArgs), found);
                    break;
                }
                case OperandType.InlineField:
                case OperandType.InlineMethod:
                case OperandType.InlineTok:
                {
                    var token = BitConverter.ToInt32(il, offset);
                    offset += 4;
                    var member = module.ResolveMember(token, genericTypeArgs, genericMethodArgs);
                    AddMemberTypes(member, found);
                    break;
                }
            }
        }
    }

    private static void AddMemberTypes(MemberInfo? member, HashSet<Type> found)
    {
        if (member is null)
        {
            return;
        }

        AddTypeRecursive(member.DeclaringType, found);
        switch (member)
        {
            case Type t:
                AddTypeRecursive(t, found);
                break;
            case FieldInfo f:
                AddTypeRecursive(f.FieldType, found);
                break;
            case MethodInfo m:
                AddTypeRecursive(m.ReturnType, found);
                if (m.IsGenericMethod)
                {
                    foreach (var arg in m.GetGenericArguments())
                    {
                        AddTypeRecursive(arg, found);
                    }
                }

                break;
        }
    }

    private static void AddCustomAttributeTypes(IList<CustomAttributeData> attributes, HashSet<Type> found)
    {
        foreach (var attr in attributes)
        {
            AddTypeRecursive(attr.AttributeType, found);
            foreach (var arg in attr.ConstructorArguments)
            {
                AddTypeRecursive(arg.ArgumentType, found);
                if (arg.Value is Type valueType)
                {
                    AddTypeRecursive(valueType, found);
                }
            }

            foreach (var named in attr.NamedArguments)
            {
                AddTypeRecursive(named.TypedValue.ArgumentType, found);
                if (named.TypedValue.Value is Type valueType)
                {
                    AddTypeRecursive(valueType, found);
                }
            }
        }
    }

    private static void AddTypeRecursive(Type? type, HashSet<Type> found)
    {
        if (type is null || type.IsGenericParameter)
        {
            return;
        }

        if (type.HasElementType)
        {
            AddTypeRecursive(type.GetElementType(), found);
            return;
        }

        if (type.IsGenericType)
        {
            var definition = type.GetGenericTypeDefinition();
            if (found.Add(definition))
            {
                AddTypeRecursive(definition.DeclaringType, found);
            }

            foreach (var arg in type.GetGenericArguments())
            {
                AddTypeRecursive(arg, found);
            }

            return;
        }

        if (found.Add(type))
        {
            AddTypeRecursive(type.DeclaringType, found);
        }
    }

    private static Dictionary<short, OpCode> BuildOpCodeMap(bool singleByte)
    {
        var map = new Dictionary<short, OpCode>();
        foreach (var field in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.GetValue(null) is not OpCode opCode)
            {
                continue;
            }

            if (singleByte && opCode.Size == 1)
            {
                map[opCode.Value] = opCode;
            }
            else if (!singleByte && opCode.Size == 2)
            {
                map[(short)(opCode.Value & 0xFF)] = opCode;
            }
        }

        return map;
    }

    private sealed class DisallowedBodyReferenceProbe
    {
        public static string TouchGameplayTagInBodyOnly()
        {
            return Pal.Gameplay.GAS.GameplayTag.Parse("Battle.Rule.Test").Value;
        }
    }
}
