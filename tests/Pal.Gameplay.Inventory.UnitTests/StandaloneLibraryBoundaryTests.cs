using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Inventory.UnitTests;

public sealed class StandaloneLibraryBoundaryTests
{
    [Fact]
    public void InventoryAssembly_HasZeroEngineGameOrSiblingLibraryReferences()
    {
        var assembly = Assembly.Load("Pal.Gameplay.Inventory");
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.NotEmpty(referencedNames);
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Pal.", StringComparison.OrdinalIgnoreCase));
    }
}