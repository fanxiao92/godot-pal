using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GasResultTests
{
    [Fact]
    public void GasResult_Success_HasExpectedState()
    {
        var result = GasResult.Success();

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(GasFailureReason.None, result.FailureReason);
        Assert.Null(result.Message);
    }

    [Theory]
    [InlineData(GasFailureReason.UnknownAttribute)]
    [InlineData(GasFailureReason.InvalidHandle)]
    [InlineData(GasFailureReason.AlreadyRevoked)]
    [InlineData(GasFailureReason.InvalidValue)]
    [InlineData(GasFailureReason.InvalidSource)]
    [InlineData(GasFailureReason.UnknownEffect)]
    [InlineData(GasFailureReason.UnknownAbility)]
    [InlineData(GasFailureReason.DuplicateDefinition)]
    [InlineData(GasFailureReason.MissingRegistry)]
    [InlineData(GasFailureReason.ApplicationRequirementNotMet)]
    [InlineData(GasFailureReason.BlockedByImmunity)]
    [InlineData(GasFailureReason.MissingParameter)]
    [InlineData(GasFailureReason.InvalidDuration)]
    [InlineData(GasFailureReason.InvalidStepCount)]
    [InlineData(GasFailureReason.AbilityNotGranted)]
    [InlineData(GasFailureReason.ActivationRequirementNotMet)]
    [InlineData(GasFailureReason.InsufficientCost)]
    [InlineData(GasFailureReason.InvalidSnapshot)]
    [InlineData(GasFailureReason.InvalidDefinition)]
    public void GasResult_Failure_PreservesReasonAndMessage(GasFailureReason reason)
    {
        var result = GasResult.Failure(reason, "operation rejected");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(reason, result.FailureReason);
        Assert.Equal("operation rejected", result.Message);
    }

    [Fact]
    public void GasFailureReason_PreservesGasCoreNumericValues()
    {
        Assert.Equal(0, (int)GasFailureReason.None);
        Assert.Equal(1, (int)GasFailureReason.UnknownAttribute);
        Assert.Equal(2, (int)GasFailureReason.InvalidHandle);
        Assert.Equal(3, (int)GasFailureReason.AlreadyRevoked);
        Assert.Equal(4, (int)GasFailureReason.InvalidValue);
        Assert.Equal(5, (int)GasFailureReason.InvalidSource);
    }

    [Theory]
    [InlineData(GasFailureReason.None)]
    [InlineData((GasFailureReason)999)]
    public void GasResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException(GasFailureReason invalidReason)
    {
        Assert.Throws<ArgumentException>(() => GasResult.Failure(invalidReason));
    }

    [Fact]
    public void GasResult_DefaultValue_IsNotSuccess()
    {
        GasResult uninitialized = default;

        Assert.False(uninitialized.IsSuccess);
        Assert.True(uninitialized.IsFailure);
    }

    [Fact]
    public void GrantResult_Success_PreservesHandleAndConvertsToGasResult()
    {
        var handle = new GrantHandle(42);
        var grant = GrantResult.Success(handle);

        Assert.True(grant.IsSuccess);
        Assert.False(grant.IsFailure);
        Assert.Equal(handle, grant.Handle);
        Assert.Equal(GasFailureReason.None, grant.FailureReason);
        Assert.Null(grant.Message);
        Assert.Equal(GasResult.Success(), grant.ToResult());
    }

    [Fact]
    public void GrantResult_Success_WithInvalidHandle_ThrowsArgumentException()
    {
        var ex = Assert.Throws<ArgumentException>(() => GrantResult.Success(GrantHandle.Invalid));
        Assert.Equal("handle", ex.ParamName);
    }

    [Fact]
    public void GrantResult_Failure_HasInvalidHandleAndConvertsToGasResult()
    {
        var grant = GrantResult.Failure(GasFailureReason.UnknownAttribute, "Attribute 'MP' is not declared.");

        Assert.False(grant.IsSuccess);
        Assert.True(grant.IsFailure);
        Assert.Equal(GrantHandle.Invalid, grant.Handle);
        Assert.Equal(GasFailureReason.UnknownAttribute, grant.FailureReason);
        Assert.Equal("Attribute 'MP' is not declared.", grant.Message);
        Assert.Equal(
            GasResult.Failure(GasFailureReason.UnknownAttribute, "Attribute 'MP' is not declared."),
            grant.ToResult());
    }

    [Theory]
    [InlineData(GasFailureReason.None)]
    [InlineData((GasFailureReason)999)]
    public void GrantResult_Failure_WithNoneOrUndefinedReason_ThrowsArgumentException(GasFailureReason invalidReason)
    {
        Assert.Throws<ArgumentException>(() => GrantResult.Failure(invalidReason));
    }

    [Fact]
    public void GrantResult_DefaultValue_IsNotSuccessAndHasInvalidHandle()
    {
        GrantResult uninitialized = default;

        Assert.False(uninitialized.IsSuccess);
        Assert.True(uninitialized.IsFailure);
        Assert.Equal(GrantHandle.Invalid, uninitialized.Handle);
    }
}
