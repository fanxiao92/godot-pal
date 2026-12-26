using System.Reflection;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class StandaloneLibraryBoundaryTests
{
    [Fact]
    public void GasAssembly_HasZeroEngineGameOrSiblingLibraryReferences()
    {
        var assembly = Assembly.Load("Pal.Gameplay.GAS");
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.NotEmpty(referencedNames);
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Pal.", StringComparison.OrdinalIgnoreCase));
    }
}
