using Xunit;

namespace Pal.Gameplay.Interaction.UnitTests;

public sealed class InteractionResultTests
{
    [Fact]
    public void InteractionTriggerSources_MatchesExpectedBitFlags()
    {
        Assert.Equal(0, (int)InteractionTriggerSources.None);
        Assert.NotEqual(InteractionTriggerSources.Manual, InteractionTriggerSources.Contact);
        Assert.Equal(
            InteractionTriggerSources.Manual | InteractionTriggerSources.Contact,
            InteractionTriggerSources.Both);
        Assert.True(InteractionTriggerSources.Both.HasFlag(InteractionTriggerSources.Manual));
        Assert.True(InteractionTriggerSources.Both.HasFlag(InteractionTriggerSources.Contact));
    }

    [Fact]
    public void InteractionSource_AndCompletionMode_ExposeExpectedMembers()
    {
        Assert.True(Enum.IsDefined(InteractionSource.Manual));
        Assert.True(Enum.IsDefined(InteractionSource.Contact));
        Assert.NotEqual(InteractionSource.Manual, InteractionSource.Contact);

        Assert.True(Enum.IsDefined(InteractionCompletionMode.External));
        Assert.True(Enum.IsDefined(InteractionCompletionMode.Immediate));
        Assert.NotEqual(InteractionCompletionMode.External, InteractionCompletionMode.Immediate);
    }

    [Fact]
    public void InteractionResult_Success_HasNoFailureReason()
    {
        var result = InteractionResult.Success("ok");

        Assert.True(result.IsSuccess);
        Assert.False(result.IsFailure);
        Assert.Equal(InteractionFailureReason.None, result.FailureReason);
        Assert.Equal("ok", result.Message);
    }

    [Theory]
    [InlineData(InteractionFailureReason.InvalidArgument)]
    [InlineData(InteractionFailureReason.InvalidSpec)]
    [InlineData(InteractionFailureReason.DuplicateInteractable)]
    [InlineData(InteractionFailureReason.TargetNotRegistered)]
    [InlineData(InteractionFailureReason.NoFocus)]
    [InlineData(InteractionFailureReason.OptionUnavailable)]
    [InlineData(InteractionFailureReason.RequestNotFound)]
    [InlineData(InteractionFailureReason.RequestAlreadyResolved)]
    [InlineData(InteractionFailureReason.InteractorBusy)]
    [InlineData(InteractionFailureReason.VerificationFailed)]
    [InlineData(InteractionFailureReason.SessionNotFound)]
    [InlineData(InteractionFailureReason.SessionAlreadyEnded)]
    public void InteractionResult_Failure_PreservesReasonAndMessage(InteractionFailureReason reason)
    {
        var result = InteractionResult.Failure(reason, "failed");

        Assert.False(result.IsSuccess);
        Assert.True(result.IsFailure);
        Assert.Equal(reason, result.FailureReason);
        Assert.Equal("failed", result.Message);
    }

    [Theory]
    [InlineData(InteractionFailureReason.None)]
    [InlineData((InteractionFailureReason)999)]
    [InlineData((InteractionFailureReason)(-1))]
    public void InteractionResult_Failure_RejectsNoneOrUndefinedReason(InteractionFailureReason invalidReason)
    {
        Assert.Throws<ArgumentException>(() => InteractionResult.Failure(invalidReason));
        Assert.Throws<ArgumentException>(() => InteractionResult<int>.Failure(invalidReason));
    }

    [Fact]
    public void GenericInteractionResult_CarriesValueOnSuccess_AndDefaultOnFailure()
    {
        var handle = new InteractionSessionId(7UL);
        var ok = InteractionResult<InteractionSessionId>.Success(handle, "started");

        Assert.True(ok.IsSuccess);
        Assert.False(ok.IsFailure);
        Assert.Equal(handle, ok.Value);
        Assert.Equal(InteractionFailureReason.None, ok.FailureReason);
        Assert.Equal("started", ok.Message);

        var fail = InteractionResult<InteractionSessionId>.Failure(InteractionFailureReason.InteractorBusy, "busy");

        Assert.False(fail.IsSuccess);
        Assert.True(fail.IsFailure);
        Assert.Equal(default, fail.Value);
        Assert.Equal(InteractionFailureReason.InteractorBusy, fail.FailureReason);
        Assert.Equal("busy", fail.Message);
    }
}