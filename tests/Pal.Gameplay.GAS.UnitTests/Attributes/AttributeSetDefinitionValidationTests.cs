using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AttributeSetDefinitionValidationTests
{
    [Fact]
    public void Validate_ValidSchemaWithDynamicUpperBounds_ReturnsValidAndTopologicalEvaluationOrder()
    {
        var definitions = new[]
        {
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "maxhp", clampBaseValue: true),
            new AttributeDefinition("Attack", defaultBaseValue: 15.0, minValue: 0.0),
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0, maxAttributeId: "HardCapHP"),
            new AttributeDefinition("HardCapHP", defaultBaseValue: 999.0, minValue: 1.0, maxValue: 9999.0),
        };

        var report = AttributeSetValidator.Validate(definitions);

        Assert.True(report.IsValid);
        Assert.False(report.HasErrors);
        Assert.Equal(GasValidationStatus.Valid, report.Status);
        Assert.Empty(report.Diagnostics);

        var setDefinition = new AttributeSetDefinition(definitions);
        Assert.Equal(4, setDefinition.Count);
        Assert.Equal(["HP", "Attack", "MaxHP", "HardCapHP"], setDefinition.Attributes.Select(a => a.AttributeId).ToArray());

        var evalIds = setDefinition.EvaluationOrder.Select(a => a.AttributeId).ToArray();
        Assert.Equal(4, evalIds.Length);
        Assert.True(Array.IndexOf(evalIds, "HardCapHP") < Array.IndexOf(evalIds, "MaxHP"));
        Assert.True(Array.IndexOf(evalIds, "MaxHP") < Array.IndexOf(evalIds, "HP"));

        Assert.True(setDefinition.Contains("hp"));
        Assert.True(setDefinition.Contains("MAXHP"));
        Assert.False(setDefinition.Contains("MP"));
        Assert.False(setDefinition.Contains(" "));

        Assert.True(setDefinition.TryGetDefinition("hardcaphp", out var hardCap));
        Assert.NotNull(hardCap);
        Assert.Equal("HardCapHP", hardCap!.AttributeId);

        var existingReport = AttributeSetValidator.Validate(setDefinition);
        Assert.True(existingReport.IsValid);
        Assert.Empty(existingReport.Diagnostics);
    }

    [Fact]
    public void EmptyAttributeSetDefinition_IsValid()
    {
        var report = AttributeSetValidator.Validate(Array.Empty<AttributeDefinition>());
        Assert.True(report.IsValid);
        Assert.Empty(report.Diagnostics);

        var definition = new AttributeSetDefinition([]);
        Assert.Equal(0, definition.Count);
        Assert.Empty(definition.Attributes);
        Assert.Empty(definition.EvaluationOrder);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" HP")]
    [InlineData("HP ")]
    public void AttributeDefinition_Constructor_WithInvalidId_ThrowsArgumentException(string? invalidId)
    {
        var ex = Assert.Throws<ArgumentException>(() => new AttributeDefinition(invalidId!));
        Assert.Equal("attributeId", ex.ParamName);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void AttributeDefinition_Constructor_WithNonFiniteValues_ThrowsArgumentException(double nonFinite)
    {
        Assert.Equal("defaultBaseValue", Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", defaultBaseValue: nonFinite)).ParamName);
        Assert.Equal("minValue", Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", minValue: nonFinite)).ParamName);
        Assert.Equal("maxValue", Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", maxValue: nonFinite)).ParamName);
    }

    [Fact]
    public void AttributeDefinition_Constructor_WithInvertedBoundsOrInvalidMaxAttributeId_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", defaultBaseValue: 50.0, minValue: 100.0, maxValue: 10.0));
        Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", maxAttributeId: ""));
        Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", maxAttributeId: "  "));
        Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", maxAttributeId: " MaxHP"));
        Assert.Throws<ArgumentException>(() => new AttributeDefinition("HP", maxAttributeId: "hp"));
    }

    [Fact]
    public void Validate_DescriptorsWithDuplicateIdsNonFiniteValuesInvertedBoundsMissingTargetAndCycles_ReportsAllErrorsWithTargets()
    {
        var descriptors = new[]
        {
            new AttributeDefinitionDescriptor("Attack", DefaultBaseValue: 10.0),
            new AttributeDefinitionDescriptor("attack", DefaultBaseValue: 20.0),
            new AttributeDefinitionDescriptor("BrokenDefault", DefaultBaseValue: double.NaN),
            new AttributeDefinitionDescriptor("BrokenMin", DefaultBaseValue: 10.0, MinValue: double.NegativeInfinity),
            new AttributeDefinitionDescriptor("BrokenMax", DefaultBaseValue: 10.0, MaxValue: double.PositiveInfinity),
            new AttributeDefinitionDescriptor("Inverted", DefaultBaseValue: 50.0, MinValue: 100.0, MaxValue: 20.0),
            new AttributeDefinitionDescriptor("OrphanHP", DefaultBaseValue: 50.0, MaxAttributeId: "MissingMaxHP"),
            new AttributeDefinitionDescriptor("SelfLoop", DefaultBaseValue: 10.0, MaxAttributeId: "selfloop"),
            new AttributeDefinitionDescriptor("CycleA", DefaultBaseValue: 10.0, MaxAttributeId: "CycleB"),
            new AttributeDefinitionDescriptor("CycleB", DefaultBaseValue: 10.0, MaxAttributeId: "cyclea"),
        };

        var report = AttributeSetValidator.Validate(descriptors);

        Assert.False(report.IsValid);
        Assert.True(report.HasErrors);
        Assert.Equal(GasValidationStatus.Invalid, report.Status);

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.DuplicateAttributeId &&
            d.TargetId == "attack");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.NonFiniteValue &&
            d.TargetId == "BrokenDefault");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.NonFiniteValue &&
            d.TargetId == "BrokenMin");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.NonFiniteValue &&
            d.TargetId == "BrokenMax");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.InvalidBounds &&
            d.TargetId == "Inverted");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.MissingMaxAttribute &&
            d.TargetId == "OrphanHP");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.DependencyCycle &&
            d.TargetId == "SelfLoop");

        Assert.Contains(report.Diagnostics, d =>
            d.Severity == GasValidationSeverity.Error &&
            d.Code == AttributeValidationCodes.DependencyCycle &&
            d.TargetId == "CycleA");
    }

    [Fact]
    public void AttributeSetDefinition_DirectConstructionWithInvalidSchemas_ThrowsArgumentExceptionFailFast()
    {
        // Duplicate AttributeId (case-insensitive)
        Assert.Throws<ArgumentException>(() => new AttributeSetDefinition(
        [
            new AttributeDefinition("Attack", 10.0),
            new AttributeDefinition("ATTACK", 20.0),
        ]));

        // Missing MaxAttributeId target
        Assert.Throws<ArgumentException>(() => new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", 100.0, maxAttributeId: "MaxHP"),
        ]));

        // Two-node cycle A -> B -> A
        Assert.Throws<ArgumentException>(() => new AttributeSetDefinition(
        [
            new AttributeDefinition("A", 10.0, maxAttributeId: "B"),
            new AttributeDefinition("B", 10.0, maxAttributeId: "A"),
        ]));

        // Three-node cycle A -> B -> C -> A
        Assert.Throws<ArgumentException>(() => new AttributeSetDefinition(
        [
            new AttributeDefinition("A", 10.0, maxAttributeId: "B"),
            new AttributeDefinition("B", 10.0, maxAttributeId: "C"),
            new AttributeDefinition("C", 10.0, maxAttributeId: "a"),
        ]));

        // Null definition entry
        Assert.Throws<ArgumentException>(() => new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", 100.0),
            null!,
        ]));
    }

    [Fact]
    public void TryCreate_ReturnsDefinitionWhenValidAndReportWhenInvalid()
    {
        var validDescriptors = new[]
        {
            new AttributeDefinitionDescriptor("HP", DefaultBaseValue: 80.0, MinValue: 0.0, MaxAttributeId: "MaxHP"),
            new AttributeDefinitionDescriptor("MaxHP", DefaultBaseValue: 100.0, MinValue: 1.0),
        };

        var created = AttributeSetDefinition.TryCreate(validDescriptors, out var definition, out var validReport);
        Assert.True(created);
        Assert.NotNull(definition);
        Assert.True(validReport.IsValid);
        Assert.Equal(["MaxHP", "HP"], definition!.EvaluationOrder.Select(a => a.AttributeId).ToArray());

        var invalidDescriptors = new[]
        {
            new AttributeDefinitionDescriptor("A", DefaultBaseValue: 10.0, MaxAttributeId: "B"),
            new AttributeDefinitionDescriptor("B", DefaultBaseValue: 10.0, MaxAttributeId: "A"),
        };

        var failed = AttributeSetDefinition.TryCreate(invalidDescriptors, out var nullDefinition, out var errorReport);
        Assert.False(failed);
        Assert.Null(nullDefinition);
        Assert.True(errorReport.HasErrors);
        Assert.Contains(errorReport.Diagnostics, d => d.Code == AttributeValidationCodes.DependencyCycle);
    }

    [Fact]
    public void AttributeSetDefinition_AttributesAndEvaluationOrder_CannotBeMutatedViaArrayOrIListCast()
    {
        var setDefinition = new AttributeSetDefinition(
        [
            new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0, maxAttributeId: "MaxHP"),
            new AttributeDefinition("MaxHP", defaultBaseValue: 100.0, minValue: 1.0),
        ]);

        Assert.False(setDefinition.Attributes is AttributeDefinition[]);
        Assert.False(setDefinition.EvaluationOrder is AttributeDefinition[]);

        var attributesList = Assert.IsAssignableFrom<IList<AttributeDefinition>>(setDefinition.Attributes);
        var evalList = Assert.IsAssignableFrom<IList<AttributeDefinition>>(setDefinition.EvaluationOrder);
        Assert.True(attributesList.IsReadOnly);
        Assert.True(evalList.IsReadOnly);

        var replacement = new AttributeDefinition("Tampered", defaultBaseValue: 999.0);
        Assert.Throws<NotSupportedException>(() => attributesList[0] = replacement);
        Assert.Throws<NotSupportedException>(() => attributesList.Clear());
        Assert.Throws<NotSupportedException>(() => evalList[0] = replacement);
        Assert.Throws<NotSupportedException>(() => evalList.Clear());

        Assert.Equal(["HP", "MaxHP"], setDefinition.Attributes.Select(a => a.AttributeId).ToArray());
        Assert.Equal(["MaxHP", "HP"], setDefinition.EvaluationOrder.Select(a => a.AttributeId).ToArray());

        var empty = new AttributeSetDefinition([]);
        Assert.False(empty.Attributes is AttributeDefinition[]);
        Assert.False(empty.EvaluationOrder is AttributeDefinition[]);
    }
}