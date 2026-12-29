using System.Collections.ObjectModel;
using Xunit;

namespace Pal.Gameplay.GAS.UnitTests;

public sealed class AbilityContainerGrantAndRevocationTests
{
    private static AttributeSetDefinition CreateCombatAttributes() => new(
    [
        new AttributeDefinition("HP", defaultBaseValue: 100.0, minValue: 0.0),
        new AttributeDefinition("MP", defaultBaseValue: 50.0, minValue: 0.0),
    ]);

    private static GasDefinitionRegistry CreateRegistry() => new(
        effects: [],
        abilities:
        [
            new AbilityDefinition("Ability.Fireball"),
            new AbilityDefinition("Ability.Heal"),
            new AbilityDefinition("Ability.Slash"),
        ]);

    private static (GameplayTagSet Tags, AttributeSet Attributes, EffectContainer Effects, AbilityContainer Abilities)
        CreateStandaloneContainer(GasDefinitionRegistry? registry = null)
    {
        var tags = new GameplayTagSet();
        var attributes = new AttributeSet(CreateCombatAttributes());
        var effectiveRegistry = registry ?? CreateRegistry();
        var effects = new EffectContainer(tags, attributes, effectiveRegistry);
        var abilities = new AbilityContainer(tags, attributes, effects, effectiveRegistry);
        return (tags, attributes, effects, abilities);
    }

    [Fact]
    public void Constructor_ValidatesNonNullDependencies()
    {
        var tags = new GameplayTagSet();
        var attributes = new AttributeSet(CreateCombatAttributes());
        var registry = CreateRegistry();
        var effects = new EffectContainer(tags, attributes, registry);

        Assert.Throws<ArgumentNullException>(() => new AbilityContainer(null!, attributes, effects, registry));
        Assert.Throws<ArgumentNullException>(() => new AbilityContainer(tags, null!, effects, registry));
        Assert.Throws<ArgumentNullException>(() => new AbilityContainer(tags, attributes, null!, registry));
        Assert.Throws<ArgumentNullException>(() => new AbilityContainer(tags, attributes, effects, null!));
    }

    [Fact]
    public void MultiSourceGrant_DeduplicatesExposedAbilities_PreservesFullProvenance_AndRemovesOnlyAfterLastSourceRevoked()
    {
        var (_, _, _, abilities) = CreateStandaloneContainer();
        var ringA = new GrantSource("equip.fire_ring_left", "Equipment");
        var levelUnlock = new GrantSource("progression.level_5", "Progression");
        var ringB = new GrantSource("equip.fire_ring_right", "Equipment");

        // Grant same ability from two sources (case-insensitive canonical resolution)
        var g1 = abilities.GrantAbility("Ability.Fireball", ringA);
        var g2 = abilities.GrantAbility("ability.fireball", levelUnlock);
        var g3 = abilities.GrantAbility("Ability.Heal", ringB);

        Assert.True(g1.IsSuccess);
        Assert.True(g2.IsSuccess);
        Assert.True(g3.IsSuccess);
        Assert.NotEqual(g1.Handle, g2.Handle);

        // Exposed available abilities are deduplicated by AbilityId
        Assert.Equal(3, abilities.ActiveGrantCount);
        Assert.Equal(2, abilities.GrantedAbilityCount);
        Assert.True(abilities.HasAbility("Ability.Fireball"));
        Assert.True(abilities.HasAbility("ABILITY.FIREBALL"));
        Assert.True(abilities.HasAbility("Ability.Heal"));
        Assert.False(abilities.HasAbility("Ability.Slash"));

        var available = abilities.GetGrantedAbilities();
        Assert.IsType<ReadOnlyCollection<AbilityDefinition>>(available);
        Assert.Equal(["Ability.Fireball", "Ability.Heal"], available.Select(static a => a.AbilityId).ToArray());

        // Full provenance lists both sources with canonical AbilityId in ascending handle order
        var fireballGrants = abilities.GetAbilityGrants("ABILITY.FIREBALL");
        Assert.IsType<ReadOnlyCollection<AbilityGrantRecord>>(fireballGrants);
        Assert.Equal(2, fireballGrants.Count);
        Assert.Equal(g1.Handle, fireballGrants[0].Handle);
        Assert.Equal("Ability.Fireball", fireballGrants[0].AbilityId);
        Assert.Equal(ringA, fireballGrants[0].Source);
        Assert.Equal(g2.Handle, fireballGrants[1].Handle);
        Assert.Equal("Ability.Fireball", fireballGrants[1].AbilityId);
        Assert.Equal(levelUnlock, fireballGrants[1].Source);

        // Lookup by handle, source, category, and all active grants
        Assert.True(abilities.TryGetGrant(g2.Handle, out var lookedUp));
        Assert.Equal(new AbilityGrantRecord(g2.Handle, "Ability.Fireball", levelUnlock), lookedUp);
        Assert.False(abilities.TryGetGrant(GrantHandle.Invalid, out _));
        Assert.False(abilities.TryGetGrant(new GrantHandle(999), out _));

        Assert.Equal([g1.Handle, g2.Handle, g3.Handle], abilities.GetActiveGrants().Select(static g => g.Handle).ToArray());
        Assert.Equal([g1.Handle], abilities.GetGrantsBySource(ringA).Select(static g => g.Handle).ToArray());
        Assert.Equal([g1.Handle, g3.Handle], abilities.GetGrantsByCategory("Equipment").Select(static g => g.Handle).ToArray());
        Assert.Equal([g2.Handle], abilities.GetGrantsByCategory("Progression").Select(static g => g.Handle).ToArray());
        Assert.Empty(abilities.GetGrantsByCategory("equipment")); // exact ordinal category match
        Assert.Empty(abilities.GetGrantsByCategory(" "));
        Assert.Empty(abilities.GetGrantsBySource(default));

        // Revoking one source keeps the ability available via the remaining source
        Assert.True(abilities.Revoke(g1.Handle).IsSuccess);
        Assert.True(abilities.HasAbility("Ability.Fireball"));
        Assert.Equal(2, abilities.ActiveGrantCount);
        Assert.Equal(2, abilities.GrantedAbilityCount);
        Assert.Single(abilities.GetAbilityGrants("Ability.Fireball"));
        Assert.Equal(g2.Handle, abilities.GetAbilityGrants("Ability.Fireball")[0].Handle);

        // Re-revoking same handle returns AlreadyRevoked
        var repeatRevoke = abilities.Revoke(g1.Handle);
        Assert.True(repeatRevoke.IsFailure);
        Assert.Equal(GasFailureReason.AlreadyRevoked, repeatRevoke.FailureReason);

        // Revoking last source removes the ability completely
        Assert.True(abilities.Revoke(g2.Handle).IsSuccess);
        Assert.False(abilities.HasAbility("Ability.Fireball"));
        Assert.Equal(1, abilities.ActiveGrantCount);
        Assert.Equal(1, abilities.GrantedAbilityCount);
        Assert.Empty(abilities.GetAbilityGrants("Ability.Fireball"));
        Assert.Equal(["Ability.Heal"], abilities.GetGrantedAbilities().Select(static a => a.AbilityId).ToArray());
    }

    [Fact]
    public void GrantAbility_RejectsUnknownAbilityAndInvalidSource_WithZeroSideEffects()
    {
        var (_, _, _, abilities) = CreateStandaloneContainer();
        var validSource = new GrantSource("equip.staff", "Equipment");

        var unknown = abilities.GrantAbility("Ability.Meteor", validSource);
        Assert.True(unknown.IsFailure);
        Assert.Equal(GasFailureReason.UnknownAbility, unknown.FailureReason);
        Assert.False(unknown.Handle.IsValid);

        var blank = abilities.GrantAbility("   ", validSource);
        Assert.True(blank.IsFailure);
        Assert.Equal(GasFailureReason.UnknownAbility, blank.FailureReason);

        var invalidSource = abilities.GrantAbility("Ability.Fireball", default);
        Assert.True(invalidSource.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidSource.FailureReason);

        Assert.Equal(0, abilities.ActiveGrantCount);
        Assert.Equal(0, abilities.GrantedAbilityCount);
        Assert.Empty(abilities.GetGrantedAbilities());

        // Handle generator was not advanced by rejected grants
        var firstValid = abilities.GrantAbility("Ability.Fireball", validSource);
        Assert.True(firstValid.IsSuccess);
        Assert.Equal(new GrantHandle(1), firstValid.Handle);
    }

    [Fact]
    public void RevokeBySource_RemovesAllGrantsForSourceInDeterministicHandleOrder_AndPreservesOtherSources()
    {
        var (_, _, _, abilities) = CreateStandaloneContainer();
        var staff = new GrantSource("equip.archmage_staff", "Equipment");
        var robe = new GrantSource("equip.mage_robe", "Equipment");

        var g1 = abilities.GrantAbility("Ability.Fireball", staff);
        var g2 = abilities.GrantAbility("Ability.Fireball", robe);
        var g3 = abilities.GrantAbility("Ability.Heal", staff);
        var g4 = abilities.GrantAbility("Ability.Slash", staff);

        // Invalid source rejected cleanly
        var invalidRevoke = abilities.RevokeBySource(default);
        Assert.True(invalidRevoke.IsFailure);
        Assert.Equal(GasFailureReason.InvalidSource, invalidRevoke.FailureReason);
        Assert.True(invalidRevoke.ToResult().IsFailure);
        Assert.Equal(4, abilities.ActiveGrantCount);

        // Missing source succeeds with zero revoked
        var missingSource = new GrantSource("equip.missing", "Equipment");
        var missingRevoke = abilities.RevokeBySource(missingSource);
        Assert.True(missingRevoke.IsSuccess);
        Assert.Equal(missingSource, missingRevoke.Source);
        Assert.Equal(0, missingRevoke.RevokedCount);
        Assert.Empty(missingRevoke.RevokedGrants);

        // Revoke staff removes g1, g3, g4 while robe still keeps Ability.Fireball alive
        var staffRevoke = abilities.RevokeBySource(staff);
        Assert.True(staffRevoke.IsSuccess);
        Assert.True(staffRevoke.ToResult().IsSuccess);
        Assert.Equal(staff, staffRevoke.Source);
        Assert.Equal(3, staffRevoke.RevokedCount);
        Assert.Equal([g1.Handle, g3.Handle, g4.Handle], staffRevoke.RevokedGrants.Select(static g => g.Handle).ToArray());

        Assert.True(abilities.HasAbility("Ability.Fireball"));
        Assert.False(abilities.HasAbility("Ability.Heal"));
        Assert.False(abilities.HasAbility("Ability.Slash"));
        Assert.Equal(1, abilities.ActiveGrantCount);
        Assert.Equal(1, abilities.GrantedAbilityCount);

        // All revoked handles report AlreadyRevoked
        Assert.Equal(GasFailureReason.AlreadyRevoked, abilities.Revoke(g1.Handle).FailureReason);
        Assert.Equal(GasFailureReason.AlreadyRevoked, abilities.Revoke(g3.Handle).FailureReason);
        Assert.Equal(GasFailureReason.AlreadyRevoked, abilities.Revoke(g4.Handle).FailureReason);

        // Invalid / unknown handle returns InvalidHandle
        Assert.Equal(GasFailureReason.InvalidHandle, abilities.Revoke(GrantHandle.Invalid).FailureReason);
        Assert.Equal(GasFailureReason.InvalidHandle, abilities.Revoke(new GrantHandle(999)).FailureReason);

        // Remaining robe grant is still active
        Assert.True(abilities.TryGetGrant(g2.Handle, out var remaining));
        Assert.Equal(robe, remaining.Source);
    }
}
