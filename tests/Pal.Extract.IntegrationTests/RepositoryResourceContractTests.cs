using System.Text.RegularExpressions;
using Xunit;

namespace Pal.Extract.Tests;

public sealed class RepositoryResourceContractTests
{
    [Fact]
    public void Core_script_executors_never_bypass_named_command_fields_via_Source_Operands()
    {
        string root = OpcodeRegistryCompletenessTests.FindRepositoryRootForTests();
        foreach (string rel in new[]
        {
            "src/Pal.Core/Events/TriggerScriptSession.cs",
            "src/Pal.Core/Events/DynamicEventSession.cs",
            "src/Pal.Core/Events/SharedScriptInterpreter.cs",
        })
        {
            string source = File.ReadAllText(Path.Combine(root, rel));
            Assert.DoesNotContain("Source.Operands", source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PalGameResources_keeps_stable_Resource_type_count_and_equipment_exports()
    {
        string root = OpcodeRegistryCompletenessTests.FindRepositoryRootForTests();
        string resourcesDir = Path.Combine(root, "src", "Pal.Game", "Scripts", "Resources");
        string[] files = Directory.GetFiles(resourcesDir, "Pal*.cs")
            .Select(Path.GetFileNameWithoutExtension)
            .Where(n => n is not null)
            .Select(n => n!)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(72, files.Length);

        string[] coreRootFiles = Directory.GetFiles(Path.Combine(root, "src", "Pal.Core"), "*.cs")
            .Select(Path.GetFileName)
            .Where(n => n is not null)
            .Select(n => n!)
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(new[] { "ExternalAssetPackPolicy.cs", "Startup.cs" }, coreRootFiles);

        string equipEffect = File.ReadAllText(Path.Combine(resourcesDir, "PalBattleEquipmentEffect.cs"));
        foreach (string requiredProp in new[] { "Attack", "Defense", "Dexterity", "BattleSprite", "Statuses", "MagicPower", "FleeRate", "PoisonResistance", "AttackAll", "CooperativeMagic" })
        {
            Assert.Matches($@"\[Export\]\s+public\s+\S+\s+{Regex.Escape(requiredProp)}\b", equipEffect);
        }
    }

    [Fact]
    public void Legacy_static_fixtures_and_samples_directories_are_retired()
    {
        string root = OpcodeRegistryCompletenessTests.FindRepositoryRootForTests();
        Assert.False(Directory.Exists(Path.Combine(root, "tests", "Pal.Game.Tests", "Tests", "Fixtures")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "Pal.Game", "Samples")));
        Assert.False(Directory.Exists(Path.Combine(root, "src", "Pal.Core", "Legacy")));
        // Top-level samples/ hosts Release 2.0 multi-library samples (e.g. Pal.Rpg.Demo, #866)
        // and is governed by ProjectGuardrailChecker + RepoHygieneChecker.
    }
}
