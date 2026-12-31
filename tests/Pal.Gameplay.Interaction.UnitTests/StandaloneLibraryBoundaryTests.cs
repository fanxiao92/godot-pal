using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class StandaloneLibraryBoundaryTests
{
    [Fact]
    public void InteractionAssembly_HasZeroEngineGameSiblingOrThirdPartyReferences()
    {
        var assembly = Assembly.Load("Pal.Gameplay.Interaction");
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.NotEmpty(referencedNames);
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Pal.", StringComparison.OrdinalIgnoreCase));
        Assert.All(
            referencedNames,
            name => Assert.True(
                name.StartsWith("System.", StringComparison.Ordinal) ||
                string.Equals(name, "System", StringComparison.Ordinal) ||
                string.Equals(name, "netstandard", StringComparison.Ordinal) ||
                string.Equals(name, "mscorlib", StringComparison.Ordinal),
                $"Unexpected non-BCL runtime dependency '{name}' in Pal.Gameplay.Interaction."));
    }
}