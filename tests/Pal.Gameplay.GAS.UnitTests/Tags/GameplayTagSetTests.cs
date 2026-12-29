using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GameplayTagSetTests
{
    private static readonly GameplayTag Status = new("Status");
    private static readonly GameplayTag StatusDebuff = new("Status.Debuff");
    private static readonly GameplayTag StatusDebuffPoison = new("Status.Debuff.Poison");
    private static readonly GameplayTag StatusDebuffBurn = new("Status.Debuff.Burn");
    private static readonly GameplayTag InputBlock = new("Input.Block");
    private static readonly GameplayTag InputBlockExploration = new("Input.Block.Exploration");

    [Fact]
    public void MultiSourceHierarchicalRefCounting_MatchesAncestorsAndExactDistinction_UntilLastSourceRevoked()
    {
        var tags = new GameplayTagSet();
        var sourceA = new GrantSource("skill.venom", "Effect");
        var sourceB = new GrantSource("trap.swamp", "Environment");

        var grantA = tags.Grant(StatusDebuffPoison, sourceA);
        var grantB = tags.Grant(new GameplayTag("status.debuff.poison"), sourceB);

        Assert.True(grantA.IsSuccess);
        Assert.True(grantB.IsSuccess);
        Assert.Equal(new GrantHandle(1), grantA.Handle);
        Assert.Equal(new GrantHandle(2), grantB.Handle);

        Assert.True(tags.HasTag(StatusDebuffPoison));
        Assert.True(tags.HasTagExact(StatusDebuffPoison));
        Assert.True(tags.HasTag(StatusDebuff));
        Assert.False(tags.HasTagExact(StatusDebuff));
        Assert.True(tags.HasTag(Status));
        Assert.False(tags.HasTagExact(Status));
        Assert.True(tags.HasTag(new GameplayTag("STATUS.DEBUFF")));

        Assert.Equal(2, tags.GetTagCount(StatusDebuffPoison));
        Assert.Equal(2, tags.GetExactTagCount(StatusDebuffPoison));
        Assert.Equal(2, tags.GetTagCount(StatusDebuff));
        Assert.Equal(0, tags.GetExactTagCount(StatusDebuff));
        Assert.Equal(2, tags.GetTagCount(Status));
        Assert.Equal(0, tags.GetExactTagCount(Status));

        var revokeA = tags.Revoke(grantA.Handle);
        Assert.True(revokeA.IsSuccess);
        Assert.True(tags.HasTag(StatusDebuffPoison));
        Assert.True(tags.HasTag(StatusDebuff));
        Assert.True(tags.HasTag(Status));
        Assert.Equal(1, tags.GetTagCount(StatusDebuffPoison));
        Assert.Equal(1, tags.GetTagCount(StatusDebuff));
        Assert.Equal(1, tags.GetTagCount(Status));

        var revokeB = tags.Revoke(grantB.Handle);
        Assert.True(revokeB.IsSuccess);
        Assert.False(tags.HasTag(StatusDebuffPoison));
        Assert.False(tags.HasTagExact(StatusDebuffPoison));
        Assert.False(tags.HasTag(StatusDebuff));
        Assert.False(tags.HasTag(Status));
        Assert.Equal(0, tags.GetTagCount(StatusDebuffPoison));
        Assert.Equal(0, tags.GetTagCount(StatusDebuff));
        Assert.Equal(0, tags.GetTagCount(Status));
        Assert.Equal(0, tags.ActiveGrantCount);
    }

    [Fact]
    public void ParentAndChildGrantedTogether_TrackExactAndHierarchicalCountsIndependently()
    {
        var tags = new GameplayTagSet();
        var src1 = new GrantSource("buff.parent");
        var src2 = new GrantSource("buff.child");

        var parentGrant = tags.Grant(StatusDebuff, src1);
        var childGrant = tags.Grant(StatusDebuffPoison, src2);

        Assert.True(tags.HasTagExact(StatusDebuff));
        Assert.True(tags.HasTagExact(StatusDebuffPoison));
        Assert.False(tags.HasTagExact(Status));

        Assert.Equal(2, tags.GetTagCount(Status));
        Assert.Equal(0, tags.GetExactTagCount(Status));
        Assert.Equal(2, tags.GetTagCount(StatusDebuff));
        Assert.Equal(1, tags.GetExactTagCount(StatusDebuff));
        Assert.Equal(1, tags.GetTagCount(StatusDebuffPoison));
        Assert.Equal(1, tags.GetExactTagCount(StatusDebuffPoison));

        Assert.True(tags.Revoke(parentGrant.Handle).IsSuccess);
        Assert.False(tags.HasTagExact(StatusDebuff));
        Assert.True(tags.HasTag(StatusDebuff));
        Assert.Equal(1, tags.GetTagCount(StatusDebuff));
        Assert.Equal(0, tags.GetExactTagCount(StatusDebuff));

        Assert.True(tags.Revoke(childGrant.Handle).IsSuccess);
        Assert.False(tags.HasTag(Status));
        Assert.Equal(0, tags.GetTagCount(Status));
    }

    [Fact]
    public void SameSourceDuplicateGrants_ReceiveDistinctHandles_RevokeIndependently_AndRevokeBySourceClearsAll()
    {
        var tags = new GameplayTagSet();
        var cutscene = new GrantSource("story.intro", "Cutscene");
        var battle = new GrantSource("battle.boss", "Battle");

        var first = tags.Grant(InputBlockExploration, cutscene);
        var second = tags.Grant(InputBlockExploration, cutscene);
        var otherTagSameSource = tags.Grant(StatusDebuffPoison, cutscene);
        var battleGrant = tags.Grant(InputBlockExploration, battle);

        Assert.True(first.IsSuccess);
        Assert.True(second.IsSuccess);
        Assert.NotEqual(first.Handle, second.Handle);
        Assert.Equal(3, tags.GetTagCount(InputBlockExploration));
        Assert.Equal(4, tags.ActiveGrantCount);

        // Revoking one handle from same source keeps the remaining handle active.
        Assert.True(tags.Revoke(first.Handle).IsSuccess);
        Assert.Equal(2, tags.GetTagCount(InputBlockExploration));
        Assert.True(tags.TryGetGrant(second.Handle, out _));
        Assert.False(tags.TryGetGrant(first.Handle, out _));

        // RevokeBySource clears all remaining grants of cutscene without touching battle.
        var revoked = tags.RevokeBySource(cutscene);
        Assert.True(revoked.IsSuccess);
        Assert.Equal(cutscene, revoked.Source);
        Assert.Equal(2, revoked.RevokedCount);
        Assert.Equal([second.Handle, otherTagSameSource.Handle], revoked.RevokedGrants.Select(g => g.Handle).ToArray());

        Assert.True(tags.HasTag(InputBlockExploration));
        Assert.Equal(1, tags.GetTagCount(InputBlockExploration));
        Assert.False(tags.HasTag(StatusDebuffPoison));
        Assert.True(tags.TryGetGrant(battleGrant.Handle, out var remaining));
        Assert.Equal(battle, remaining.Source);

        // Revoking a valid source that currently has no active grants succeeds cleanly with 0 revoked.
        var emptyRevoke = tags.RevokeBySource(cutscene);
        Assert.True(emptyRevoke.IsSuccess);
        Assert.Equal(0, emptyRevoke.RevokedCount);
        Assert.Empty(emptyRevoke.RevokedGrants);
    }

    [Fact]
    public void InvalidInputsAndHandles_ReturnExplicitFailureReasons_WithoutCorruptingState()
    {
        var tags = new GameplayTagSet();
        var validSource = new GrantSource("equip.ring", "Equipment");
        var active = tags.Grant(StatusDebuffPoison, validSource);

        // Invalid tag
        var invalidTagResult = tags.Grant(GameplayTag.Invalid, validSource);
        Assert.True(invalidTagResult.IsFailure);
        Assert.Equal(GasFailureReason.InvalidValue, invalidTagResult.FailureReason);
        Assert.Equal(GrantHandle.Invalid, invalidTagResult.Handle);

        // Invalid source on Grant
        var invalidSourceGrant = tags.Grant(StatusDebuffBurn, default);
        Assert.True(invalidSourceGrant.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidSourceGrant.FailureReason);

        // Invalid source on RevokeBySource
        var invalidSourceRevoke = tags.RevokeBySource(default);
        Assert.True(invalidSourceRevoke.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidSourceRevoke.FailureReason);
        Assert.Empty(invalidSourceRevoke.RevokedGrants);

        // Invalid / zero handle
        var zeroHandleResult = tags.Revoke(GrantHandle.Invalid);
        Assert.True(zeroHandleResult.IsFailure);
        Assert.Equal(GasFailureReason.InvalidHandle, zeroHandleResult.FailureReason);

        // Unknown / foreign handle never issued by this container
        var unknownHandleResult = tags.Revoke(new GrantHandle(999));
        Assert.True(unknownHandleResult.IsFailure);
        Assert.Equal(GasFailureReason.InvalidHandle, unknownHandleResult.FailureReason);

        // Existing valid grant remains intact
        Assert.Equal(1, tags.ActiveGrantCount);
        Assert.True(tags.HasTagExact(StatusDebuffPoison));

        // Revoking active handle once succeeds; revoking again returns AlreadyRevoked
        Assert.True(tags.Revoke(active.Handle).IsSuccess);
        var alreadyRevoked = tags.Revoke(active.Handle);
        Assert.True(alreadyRevoked.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, alreadyRevoked.FailureReason);

        // Revoking a handle previously cleared by RevokeBySource also returns AlreadyRevoked
        var second = tags.Grant(StatusDebuffBurn, validSource);
        Assert.True(tags.RevokeBySource(validSource).IsSuccess);
        var revokedBySourceAgain = tags.Revoke(second.Handle);
        Assert.True(revokedBySourceAgain.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, revokedBySourceAgain.FailureReason);
    }

    [Fact]
    public void ProvenanceQueries_EnumerateActiveGrantsByHandleSourceAndCategoryDeterministically()
    {
        var tags = new GameplayTagSet();
        var sword = new GrantSource("equip.sword", "Equipment");
        var armor = new GrantSource("equip.armor", "Equipment");
        var buff = new GrantSource("buff.shield", "Effect");
        var uncategorized = new GrantSource("script.opening");

        var g1 = tags.Grant(StatusDebuffPoison, sword);
        var g2 = tags.Grant(StatusDebuffBurn, armor);
        var g3 = tags.Grant(InputBlockExploration, buff);
        var g4 = tags.Grant(StatusDebuff, sword);
        var g5 = tags.Grant(InputBlock, uncategorized);

        Assert.Equal(5, tags.ActiveGrantCount);

        Assert.True(tags.TryGetGrant(g2.Handle, out var record2));
        Assert.Equal(new TagGrantRecord(g2.Handle, StatusDebuffBurn, armor), record2);
        Assert.False(tags.TryGetGrant(GrantHandle.Invalid, out _));

        var all = tags.GetActiveGrants();
        Assert.Equal([g1.Handle, g2.Handle, g3.Handle, g4.Handle, g5.Handle], all.Select(r => r.Handle).ToArray());

        var bySword = tags.GetGrantsBySource(sword);
        Assert.Equal([g1.Handle, g4.Handle], bySword.Select(r => r.Handle).ToArray());

        var byEquipment = tags.GetGrantsByCategory("Equipment");
        Assert.Equal([g1.Handle, g2.Handle, g4.Handle], byEquipment.Select(r => r.Handle).ToArray());

        Assert.Empty(tags.GetGrantsBySource(default));
        Assert.Empty(tags.GetGrantsByCategory("NonExistent"));
        Assert.Empty(tags.GetGrantsByCategory(""));

        var activeTags = tags.GetActiveTags();
        Assert.Equal(
            [InputBlock, InputBlockExploration, StatusDebuff, StatusDebuffBurn, StatusDebuffPoison],
            activeTags);
    }

    [Fact]
    public void ContainerQueries_HasAnyHasAllHasNone_AndExactVariants_HandleEmptyPartialHierarchyAndInvalidBoundaries()
    {
        var tags = new GameplayTagSet();
        var src = new GrantSource("test.queries");

        // Empty set vs empty query
        Assert.False(tags.HasAny(Array.Empty<GameplayTag>()));
        Assert.False(tags.HasAnyExact(Array.Empty<GameplayTag>()));
        Assert.True(tags.HasAll(Array.Empty<GameplayTag>()));
        Assert.True(tags.HasAllExact(Array.Empty<GameplayTag>()));
        Assert.True(tags.HasNone(Array.Empty<GameplayTag>()));
        Assert.True(tags.HasNoneExact(Array.Empty<GameplayTag>()));

        // Empty set vs non-empty query
        GameplayTag[] nonEmpty = [StatusDebuff, InputBlock];
        Assert.False(tags.HasAny(nonEmpty));
        Assert.False(tags.HasAnyExact(nonEmpty));
        Assert.False(tags.HasAll(nonEmpty));
        Assert.False(tags.HasAllExact(nonEmpty));
        Assert.True(tags.HasNone(nonEmpty));
        Assert.True(tags.HasNoneExact(nonEmpty));

        // Grant child tag Status.Debuff.Poison
        tags.Grant(StatusDebuffPoison, src);

        // Hierarchical queries match ancestor Status.Debuff; exact queries do not
        Assert.True(tags.HasAny([StatusDebuff, InputBlock]));
        Assert.False(tags.HasAnyExact([StatusDebuff, InputBlock]));
        Assert.True(tags.HasAnyExact([StatusDebuffPoison, InputBlock]));

        Assert.True(tags.HasAll([Status, StatusDebuff, StatusDebuffPoison]));
        Assert.False(tags.HasAllExact([Status, StatusDebuff, StatusDebuffPoison]));
        Assert.True(tags.HasAllExact([StatusDebuffPoison]));
        Assert.False(tags.HasAll([StatusDebuff, InputBlock]));

        Assert.False(tags.HasNone([StatusDebuff, InputBlock]));
        Assert.True(tags.HasNoneExact([StatusDebuff, InputBlock]));
        Assert.False(tags.HasNoneExact([StatusDebuffPoison, InputBlock]));
        Assert.True(tags.HasNone([StatusDebuffBurn, InputBlock]));

        // Invalid tag inside query never matches
        Assert.False(tags.HasTag(GameplayTag.Invalid));
        Assert.False(tags.HasTagExact(GameplayTag.Invalid));
        Assert.Equal(0, tags.GetTagCount(GameplayTag.Invalid));
        Assert.Equal(0, tags.GetExactTagCount(GameplayTag.Invalid));
        Assert.False(tags.HasAny([GameplayTag.Invalid]));
        Assert.False(tags.HasAll([StatusDebuffPoison, GameplayTag.Invalid]));
        Assert.True(tags.HasNone([GameplayTag.Invalid]));

        // Null enumerable arguments throw ArgumentNullException
        Assert.Throws<ArgumentNullException>(() => tags.HasAny((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => tags.HasAnyExact((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => tags.HasAll((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => tags.HasAllExact((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => tags.HasNone((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => tags.HasNoneExact((IEnumerable<GameplayTag>)null!));
    }

    [Fact]
    public void IdenticalOperationSequences_ProduceIdenticalHandlesCountsAndProvenanceAcrossInstances()
    {
        static (GrantHandle[] Handles, TagGrantRecord[] Active, int[] Counts) RunSequence()
        {
            var set = new GameplayTagSet();
            var srcA = new GrantSource("source.a", "Cat1");
            var srcB = new GrantSource("source.b", "Cat2");

            var h1 = set.Grant(StatusDebuffPoison, srcA).Handle;
            var h2 = set.Grant(StatusDebuffBurn, srcB).Handle;
            var h3 = set.Grant(StatusDebuffPoison, srcB).Handle;
            set.Revoke(h1);
            var h4 = set.Grant(InputBlockExploration, srcA).Handle;

            return (
                [h1, h2, h3, h4],
                set.GetActiveGrants().ToArray(),
                [set.GetTagCount(Status), set.GetTagCount(StatusDebuff), set.GetTagCount(StatusDebuffPoison), set.GetTagCount(InputBlock)]);
        }

        var run1 = RunSequence();
        var run2 = RunSequence();

        Assert.Equal(run1.Handles, run2.Handles);
        Assert.Equal(run1.Active, run2.Active);
        Assert.Equal(run1.Counts, run2.Counts);
    }
}