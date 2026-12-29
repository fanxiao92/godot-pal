using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class GameplayTagQueryTests
{
    private static readonly GameplayTag Status = new("Status");
    private static readonly GameplayTag StatusDebuff = new("Status.Debuff");
    private static readonly GameplayTag StatusDebuffPoison = new("Status.Debuff.Poison");
    private static readonly GameplayTag StatusDebuffBurn = new("Status.Debuff.Burn");
    private static readonly GameplayTag StatusDebuffSilence = new("Status.Debuff.Silence");
    private static readonly GameplayTag StatusBuffShield = new("Status.Buff.Shield");
    private static readonly GameplayTag StatusImmune = new("Status.Immune");
    private static readonly GameplayTag StatusImmunePoison = new("Status.Immune.Poison");
    private static readonly GameplayTag InputBlock = new("Input.Block");
    private static readonly GameplayTag InputBlockExploration = new("Input.Block.Exploration");
    private static readonly GameplayTag CombatActionCast = new("Combat.Action.Cast");
    private static readonly GameplayTag QuestReady = new("Quest.Ready");

    [Fact]
    public void LeafQueries_AllAnyNo_SupportIndependentHierarchicalAndExactMatchModes()
    {
        var tags = new GameplayTagSet();
        var source = new GrantSource("skill.venom", "Effect");
        tags.Grant(StatusDebuffPoison, source);
        tags.Grant(CombatActionCast, source);

        // Hierarchical AllTags matches ancestor + leaf
        var allHierarchical = GameplayTagQuery.AllTags(StatusDebuff, CombatActionCast);
        Assert.Equal(GameplayTagQueryKind.AllTags, allHierarchical.Kind);
        Assert.Equal(GameplayTagMatchMode.Hierarchical, allHierarchical.MatchMode);
        Assert.True(tags.Matches(allHierarchical));
        Assert.True(allHierarchical.Matches(tags));

        // Exact AllTags rejects ancestor Status.Debuff when only Status.Debuff.Poison is granted
        var allExactAncestor = GameplayTagQuery.AllTagsExact(StatusDebuff, CombatActionCast);
        Assert.Equal(GameplayTagQueryKind.AllTags, allExactAncestor.Kind);
        Assert.Equal(GameplayTagMatchMode.Exact, allExactAncestor.MatchMode);
        Assert.False(tags.Matches(allExactAncestor));

        var allExactLeaf = GameplayTagQuery.AllTags(GameplayTagMatchMode.Exact, StatusDebuffPoison, CombatActionCast);
        Assert.True(tags.Matches(allExactLeaf));

        // AnyTags hierarchical vs exact
        var anyHierarchical = GameplayTagQuery.AnyTags(StatusDebuffBurn, StatusDebuff);
        Assert.True(tags.Matches(anyHierarchical));

        var anyExact = GameplayTagQuery.AnyTagsExact(StatusDebuffBurn, StatusDebuff);
        Assert.False(tags.Matches(anyExact));

        var anyExactLeaf = GameplayTagQuery.AnyTagsExact(StatusDebuffBurn, new GameplayTag("status.debuff.poison"));
        Assert.True(tags.Matches(anyExactLeaf));

        // NoTags hierarchical vs exact
        var noHierarchical = GameplayTagQuery.NoTags(Status);
        Assert.False(tags.Matches(noHierarchical));

        var noExactAncestor = GameplayTagQuery.NoTagsExact(Status);
        Assert.True(tags.Matches(noExactAncestor));

        var noExactLeaf = GameplayTagQuery.NoTagsExact(StatusDebuffPoison);
        Assert.False(tags.Matches(noExactLeaf));

        var noAbsent = GameplayTagQuery.NoTags(StatusImmunePoison, InputBlockExploration);
        Assert.True(tags.Matches(noAbsent));
    }

    [Theory]
    [InlineData(true, false, false, false, false, true)]   // Can cast: ready, no silence, no input block
    [InlineData(false, false, false, false, false, false)] // Not ready
    [InlineData(true, true, false, false, false, false)]   // Silenced without shield override
    [InlineData(true, true, true, false, false, true)]     // Silenced, but has Shield + Poison immunity override branch
    [InlineData(true, true, true, true, false, false)]     // Blocked by Input.Block.Exploration (outer And fails)
    [InlineData(true, false, false, false, true, false)]   // Exact Status.Immune blocks via Not(AllTagsExact(Status.Immune))
    public void NestedAndOrNot_EvaluatesComplexSkillAndImmunityTruthTable(
        bool hasCastReady,
        bool hasSilence,
        bool hasShieldAndPoisonImmune,
        bool hasInputBlock,
        bool hasExactRootImmune,
        bool expectedMatch)
    {
        // Rule:
        //   Must have Combat.Action.Cast (hierarchical)
        //   AND must have NO Input.Block (hierarchical)
        //   AND NOT exact Status.Immune
        //   AND (
        //       NoTags(Status.Debuff.Silence)
        //       OR AllTags(Status.Buff.Shield, Status.Immune.Poison)
        //   )
        var query = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(CombatActionCast),
            GameplayTagQuery.NoTags(InputBlock),
            GameplayTagQuery.Not(GameplayTagQuery.AllTagsExact(StatusImmune)),
            GameplayTagQuery.Or(
                GameplayTagQuery.NoTags(StatusDebuffSilence),
                GameplayTagQuery.AllTags(StatusBuffShield, StatusImmunePoison)));

        var tags = new GameplayTagSet();
        var src = new GrantSource("test.state");

        if (hasCastReady)
        {
            tags.Grant(CombatActionCast, src);
        }

        if (hasSilence)
        {
            tags.Grant(StatusDebuffSilence, src);
        }

        if (hasShieldAndPoisonImmune)
        {
            tags.Grant(StatusBuffShield, src);
            tags.Grant(StatusImmunePoison, src);
        }

        if (hasInputBlock)
        {
            tags.Grant(InputBlockExploration, src);
        }

        if (hasExactRootImmune)
        {
            tags.Grant(StatusImmune, src);
        }

        Assert.Equal(expectedMatch, tags.Matches(query));
    }

    [Fact]
    public void ReusableQuery_EvaluatesDeterministicallyAcrossMultipleTagSetsAndTurns_WithoutMutation()
    {
        // Event trigger condition: Quest.Ready AND no Input.Block AND (no Status.Debuff OR Status.Buff.Shield)
        var inputTags = new List<GameplayTag> { QuestReady };
        var sharedQuery = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(inputTags),
            GameplayTagQuery.NoTags(InputBlock),
            GameplayTagQuery.Or(
                GameplayTagQuery.NoTags(StatusDebuff),
                GameplayTagQuery.AnyTagsExact(StatusBuffShield)));

        // Mutating the caller's list after query creation must not alter the query.
        inputTags.Add(StatusDebuffBurn);
        Assert.Single(sharedQuery.Children[0].Tags);
        var beforeText = sharedQuery.ToString();

        var actorA = new GameplayTagSet();
        var actorB = new GameplayTagSet();
        var questSrc = new GrantSource("quest.main");
        var cutsceneSrc = new GrantSource("cutscene.intro");
        var venomSrc = new GrantSource("enemy.venom");
        var shieldSrc = new GrantSource("item.amulet");

        // Turn 1: actorA ready, actorB not ready
        actorA.Grant(QuestReady, questSrc);
        Assert.True(actorA.Matches(sharedQuery));
        Assert.False(actorB.Matches(sharedQuery));

        // Turn 2: actorA enters cutscene (blocked), actorB becomes ready and poisoned (blocked by debuff)
        var blockHandle = actorA.Grant(InputBlockExploration, cutsceneSrc).Handle;
        actorB.Grant(QuestReady, questSrc);
        var poisonHandle = actorB.Grant(StatusDebuffPoison, venomSrc).Handle;
        Assert.False(actorA.Matches(sharedQuery));
        Assert.False(actorB.Matches(sharedQuery));

        // Turn 3: actorA leaves cutscene, actorB gains shield (satisfies Or branch)
        actorA.Revoke(blockHandle);
        actorB.Grant(StatusBuffShield, shieldSrc);
        Assert.True(actorA.Matches(sharedQuery));
        Assert.True(actorB.Matches(sharedQuery));

        // Turn 4: actorB loses poison and shield -> still matches via NoTags(Status.Debuff)
        actorB.Revoke(poisonHandle);
        actorB.RevokeBySource(shieldSrc);
        Assert.True(actorB.Matches(sharedQuery));

        // Query remained completely immutable and unchanged
        Assert.Equal(beforeText, sharedQuery.ToString());
        Assert.Equal(3, sharedQuery.Children.Count);
    }

    [Fact]
    public void HotPathEvaluation_AllocatesZeroBytesAcrossRepeatedMatches()
    {
        var query = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(StatusDebuff, CombatActionCast),
            GameplayTagQuery.AnyTagsExact(StatusDebuffPoison, StatusDebuffBurn),
            GameplayTagQuery.NoTags(InputBlock),
            GameplayTagQuery.Not(GameplayTagQuery.AllTagsExact(StatusImmune)));

        var tags = new GameplayTagSet();
        var src = new GrantSource("combat.turn");
        tags.Grant(StatusDebuffPoison, src);
        tags.Grant(CombatActionCast, src);

        // Warmup JIT
        Assert.True(tags.Matches(query));

        var before = GC.GetAllocatedBytesForCurrentThread();
        var matchCount = 0;
        for (var i = 0; i < 1000; i++)
        {
            if (tags.Matches(query))
            {
                matchCount++;
            }
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(1000, matchCount);
        Assert.Equal(0, after - before);
    }

    [Fact]
    public void EmptyNodesAndInvalidTagEntries_FollowConsistentBooleanIdentitySemantics()
    {
        var tags = new GameplayTagSet();
        tags.Grant(StatusDebuffPoison, new GrantSource("src"));

        // Empty leaf nodes mirror GameplayTagSet.HasAll/HasAny/HasNone on empty span
        Assert.True(tags.Matches(GameplayTagQuery.AllTags()));
        Assert.True(tags.Matches(GameplayTagQuery.AllTagsExact()));
        Assert.False(tags.Matches(GameplayTagQuery.AnyTags()));
        Assert.False(tags.Matches(GameplayTagQuery.AnyTagsExact()));
        Assert.True(tags.Matches(GameplayTagQuery.NoTags()));
        Assert.True(tags.Matches(GameplayTagQuery.NoTagsExact()));

        // Empty composite nodes follow boolean identity
        Assert.True(tags.Matches(GameplayTagQuery.And()));
        Assert.False(tags.Matches(GameplayTagQuery.Or()));

        // Invalid tag inside leaf never matches and never throws
        Assert.False(tags.Matches(GameplayTagQuery.AllTags(GameplayTag.Invalid)));
        Assert.False(tags.Matches(GameplayTagQuery.AnyTags(GameplayTag.Invalid)));
        Assert.True(tags.Matches(GameplayTagQuery.NoTags(GameplayTag.Invalid)));
    }

    [Fact]
    public void StructuralEqualityAndToString_WorkAcrossEquivalentAsts_AndGuardsRejectNullOrInvalidArguments()
    {
        var q1 = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(new List<GameplayTag> { StatusDebuff }),
            GameplayTagQuery.Not(GameplayTagQuery.AnyTagsExact(new List<GameplayTag> { StatusDebuffPoison })));
        var q2 = GameplayTagQuery.And(
            new List<GameplayTagQuery>
            {
                GameplayTagQuery.AllTags(new GameplayTag("status.debuff")),
                GameplayTagQuery.Not(GameplayTagQuery.AnyTagsExact(new GameplayTag("STATUS.DEBUFF.POISON"))),
            });
        var qDifferentMode = GameplayTagQuery.And(
            GameplayTagQuery.AllTagsExact(StatusDebuff),
            GameplayTagQuery.Not(GameplayTagQuery.AnyTagsExact(StatusDebuffPoison)));

        Assert.Equal(q1, q2);
        Assert.Equal(q1.GetHashCode(), q2.GetHashCode());
        Assert.NotEqual(q1, qDifferentMode);
        Assert.Equal("And(AllTags(Status.Debuff), Not(AnyTags[Exact](Status.Debuff.Poison)))", q1.ToString());

        var tags = new GameplayTagSet();
        Assert.Throws<ArgumentNullException>(() => tags.Matches(null!));
        Assert.Throws<ArgumentNullException>(() => q1.Matches(null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagQuery.AllTags((GameplayTag[])null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagQuery.AllTags((IEnumerable<GameplayTag>)null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagQuery.And((GameplayTagQuery[])null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagQuery.Or((IEnumerable<GameplayTagQuery>)null!));
        Assert.Throws<ArgumentNullException>(() => GameplayTagQuery.Not(null!));
        Assert.Throws<ArgumentException>(() => GameplayTagQuery.And(q1, null!));
        Assert.Throws<ArgumentException>(() => GameplayTagQuery.Or(new GameplayTagQuery[] { q1, null! }.AsEnumerable()));
        Assert.Throws<ArgumentException>(() => GameplayTagQuery.AllTags((GameplayTagMatchMode)99, Status));
    }

    [Fact]
    public void MatchesSpanAndTagCollection_MirrorsTagSetSemanticsAcrossHierarchicalExactCompositeAndEdgeCases()
    {
        var query = GameplayTagQuery.And(
            GameplayTagQuery.AllTags(StatusDebuff),
            GameplayTagQuery.AnyTagsExact(StatusDebuffPoison, StatusDebuffBurn),
            GameplayTagQuery.NoTags(InputBlock),
            GameplayTagQuery.Not(GameplayTagQuery.AllTagsExact(StatusDebuff)));

        GameplayTag[] matchingArray = [StatusDebuffPoison, CombatActionCast];
        IReadOnlyList<GameplayTag> matchingList = Array.AsReadOnly(matchingArray);
        GameplayTag[] parentOnlyArray = [StatusDebuff];
        GameplayTag[] blockedArray = [StatusDebuffPoison, InputBlockExploration];
        GameplayTag[] emptyArray = [];

        Assert.True(query.MatchesTags(matchingArray.AsSpan()));
        Assert.True(query.MatchesTags(matchingList));
        Assert.True(query.MatchesTags(matchingArray.Select(static t => t)));

        Assert.False(query.MatchesTags(parentOnlyArray.AsSpan()));
        Assert.False(query.MatchesTags(parentOnlyArray));
        Assert.False(query.MatchesTags(blockedArray.AsSpan()));
        Assert.False(query.MatchesTags(blockedArray));
        Assert.False(query.MatchesTags(emptyArray.AsSpan()));
        Assert.False(query.MatchesTags(emptyArray));

        // Hierarchical parent query matches descendant tag; descendant query does not match parent-only tag
        var debuffQuery = GameplayTagQuery.AnyTags(StatusDebuff);
        var poisonQuery = GameplayTagQuery.AnyTags(StatusDebuffPoison);
        Assert.True(debuffQuery.MatchesTags(matchingArray.AsSpan()));
        Assert.False(poisonQuery.MatchesTags(parentOnlyArray.AsSpan()));

        // Empty and invalid tag edge cases match GameplayTagSet identity rules
        Assert.True(GameplayTagQuery.AllTags().MatchesTags(emptyArray.AsSpan()));
        Assert.False(GameplayTagQuery.AnyTags().MatchesTags(emptyArray.AsSpan()));
        Assert.True(GameplayTagQuery.NoTags().MatchesTags(emptyArray.AsSpan()));
        Assert.True(GameplayTagQuery.And().MatchesTags(emptyArray.AsSpan()));
        Assert.False(GameplayTagQuery.Or().MatchesTags(emptyArray.AsSpan()));
        Assert.False(GameplayTagQuery.AnyTags(GameplayTag.Invalid).MatchesTags(matchingArray.AsSpan()));
        Assert.False(GameplayTagQuery.AnyTags(StatusDebuff).MatchesTags([GameplayTag.Invalid]));

        Assert.Throws<ArgumentNullException>(() => query.MatchesTags((IEnumerable<GameplayTag>)null!));

        // Hot-path zero allocation on both ReadOnlySpan and IReadOnlyList
        var before = GC.GetAllocatedBytesForCurrentThread();
        var count = 0;
        for (var i = 0; i < 1000; i++)
        {
            if (query.MatchesTags(matchingArray.AsSpan()) && query.MatchesTags(matchingList))
            {
                count++;
            }
        }

        var after = GC.GetAllocatedBytesForCurrentThread();
        Assert.Equal(1000, count);
        Assert.Equal(0, after - before);
    }
}