using System.Reflection;
using Xunit;

namespace Pal.Gameplay.Narrative.UnitTests;

public sealed class StandaloneLibraryBoundaryTests
{
    [Fact]
    public void NarrativeAssembly_HasZeroEngineGameOrSiblingLibraryReferences()
    {
        var assembly = Assembly.Load("Pal.Gameplay.Narrative");
        var referencedNames = assembly
            .GetReferencedAssemblies()
            .Select(name => name.Name ?? string.Empty)
            .ToArray();

        Assert.NotEmpty(referencedNames);
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Godot", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(referencedNames, name => name.StartsWith("Pal.", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("YarnSpinner", referencedNames, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("YarnSpinner.Compiler", referencedNames, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(NarrativeDiagnosticSeverity.Info)]
    [InlineData(NarrativeDiagnosticSeverity.Warning)]
    [InlineData(NarrativeDiagnosticSeverity.Error)]
    public void Diagnostic_PreservesAllDefinedSeverityEnumValues(NarrativeDiagnosticSeverity severity)
    {
        var diagnostic = new NarrativeDiagnostic(severity, "TEST001", "Sample diagnostic", "sample.yarn", 1, 1);

        Assert.Equal(severity, diagnostic.Severity);
        Assert.Equal("TEST001", diagnostic.Code);
        Assert.Equal("sample.yarn", diagnostic.DocumentName);
        Assert.Equal(1, diagnostic.Line);
        Assert.Equal(1, diagnostic.Column);
    }
}
