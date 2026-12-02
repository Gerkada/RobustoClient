using FluentAssertions;
using RobustoClient.Systems.AutoPickup;
using Xunit;

namespace RobustoClient.Tests.Systems.AutoPickup;

/// <summary>
/// The pickup ranking rule. Pure, so it needs no client: the tier decides first, then the score, then
/// the distance.
/// </summary>
public class PickupCandidateTests
{
    private static PickupCandidate Candidate(PickupTier tier, float score, float distance) =>
        new(default, tier, score, distance);

    [Fact]
    public void Gun_OutranksMelee_WhateverTheDamage()
    {
        // A pistol doing 20 must still beat a fire axe doing 40: a gun is a gun.
        var pistol = Candidate(PickupTier.Gun, 20f, 1.4f);
        var axe = Candidate(PickupTier.Melee, 40f, 0.2f);

        PickupCandidate.IsBetter(pistol, axe).Should().BeTrue();
        PickupCandidate.IsBetter(axe, pistol).Should().BeFalse();
    }

    [Fact]
    public void Melee_OutranksUtility()
    {
        var knife = Candidate(PickupTier.Melee, 16f, 1.4f);
        var handcuffs = Candidate(PickupTier.Utility, 0f, 0.1f);

        PickupCandidate.IsBetter(knife, handcuffs).Should().BeTrue();
        PickupCandidate.IsBetter(handcuffs, knife).Should().BeFalse();
    }

    [Fact]
    public void HigherDamageGun_WinsEvenWhenFurtherAway()
    {
        // The WT550 over the pistol, which is the case the feature exists for.
        var wt550 = Candidate(PickupTier.Gun, 30f, 1.4f);
        var pistol = Candidate(PickupTier.Gun, 20f, 0.1f);

        PickupCandidate.IsBetter(wt550, pistol).Should().BeTrue();
        PickupCandidate.IsBetter(pistol, wt550).Should().BeFalse();
    }

    [Fact]
    public void EqualScore_FallsBackToDistance()
    {
        var near = Candidate(PickupTier.Gun, 20f, 0.3f);
        var far = Candidate(PickupTier.Gun, 20f, 1.2f);

        PickupCandidate.IsBetter(near, far).Should().BeTrue();
        PickupCandidate.IsBetter(far, near).Should().BeFalse();
    }

    [Fact]
    public void IdenticalCandidates_DoNotDisplaceTheIncumbent()
    {
        // Two pistols side by side must not make the scan flip between them every frame.
        var first = Candidate(PickupTier.Gun, 20f, 0.5f);
        var second = Candidate(PickupTier.Gun, 20f, 0.5f);

        PickupCandidate.IsBetter(second, first).Should().BeFalse();
    }

    [Fact]
    public void ScoreComparison_ToleratesFloatNoise()
    {
        // Damage totals come back through reflection as floats, so a hair of noise is not a better gun.
        var a = Candidate(PickupTier.Gun, 20f, 0.5f);
        var b = Candidate(PickupTier.Gun, 20.004f, 0.5f);

        PickupCandidate.IsBetter(b, a).Should().BeFalse();
    }
}
