using FluentAssertions;
using RobustoClient.Systems.AutoPickup;
using Xunit;

namespace RobustoClient.Tests.Systems.AutoPickup;

/// <summary>
/// The per-category caps, the Always Equip Best swap rule, and the Ammo Priority threshold. Pure, so
/// none of it needs a client.
/// </summary>
public class PickupLimitTests
{
    [Fact]
    public void UnderTheCap_AllowsTheItem()
    {
        RobustaAutoPickupSystem.Decide(carried: 0, max: 1, alwaysEquipBest: false, candidateBeatsWorst: false)
            .Should().Be(PickupVerdict.Allow);
    }

    [Fact]
    public void ZeroMax_IsUnlimited()
    {
        // The default config: every category unlimited, so nothing is ever refused.
        RobustaAutoPickupSystem.Decide(carried: 40, max: 0, alwaysEquipBest: false, candidateBeatsWorst: false)
            .Should().Be(PickupVerdict.Allow);
    }

    [Fact]
    public void AtTheCap_WithoutAlwaysEquipBest_Skips()
    {
        // The reported case: one gun carried, max one, so a second gun is left on the floor.
        RobustaAutoPickupSystem.Decide(carried: 1, max: 1, alwaysEquipBest: false, candidateBeatsWorst: true)
            .Should().Be(PickupVerdict.Skip);
    }

    [Fact]
    public void AtTheCap_WithAlwaysEquipBest_AndABetterItem_Swaps()
    {
        RobustaAutoPickupSystem.Decide(carried: 1, max: 1, alwaysEquipBest: true, candidateBeatsWorst: true)
            .Should().Be(PickupVerdict.Swap);
    }

    [Fact]
    public void AtTheCap_WithAlwaysEquipBest_AndAWorseItem_Skips()
    {
        // Always Equip Best must not churn: a worse gun never displaces the one already carried.
        RobustaAutoPickupSystem.Decide(carried: 1, max: 1, alwaysEquipBest: true, candidateBeatsWorst: false)
            .Should().Be(PickupVerdict.Skip);
    }

    [Fact]
    public void OverTheCap_NeverSwaps()
    {
        // A swap stores the item it displaces, so the count does not fall. Swapping again from over the
        // cap accumulated one extra item per scan and looped forever.
        RobustaAutoPickupSystem.Decide(carried: 2, max: 1, alwaysEquipBest: true, candidateBeatsWorst: true)
            .Should().Be(PickupVerdict.Skip);
    }

    [Fact]
    public void AmmoAllowance_ScalesWithTheGunCount()
    {
        // Two guns at a max of three magazines each allow six.
        RobustaAutoPickupSystem.AmmoAllowance(maxPerGun: 3, gunCount: 2).Should().Be(6);
    }

    [Fact]
    public void AmmoAllowance_ZeroIsUnlimited()
    {
        RobustaAutoPickupSystem.AmmoAllowance(maxPerGun: 0, gunCount: 2).Should().Be(0);
    }

    [Fact]
    public void AmmoAllowance_WithNoGun_StillAllowsOneGunsWorth()
    {
        // Otherwise the allowance would collapse to zero and block the first magazine of a new gun.
        RobustaAutoPickupSystem.AmmoAllowance(maxPerGun: 3, gunCount: 0).Should().Be(3);
    }

    [Fact]
    public void AmmoUnits_CountsAFullMagazineInTheGun()
    {
        RobustaAutoPickupSystem.AmmoUnits(gunFullyLoaded: true, spare: 0).Should().Be(1);
    }

    [Fact]
    public void AmmoUnits_DoesNotCountAnEmptyGun()
    {
        RobustaAutoPickupSystem.AmmoUnits(gunFullyLoaded: false, spare: 0).Should().Be(0);
    }

    [Fact]
    public void AmmoUnits_AddsSparesToTheLoadedMagazine()
    {
        RobustaAutoPickupSystem.AmmoUnits(gunFullyLoaded: true, spare: 2).Should().Be(3);
    }

    [Fact]
    public void HasEnoughAmmo_MeetsTheThreshold()
    {
        RobustaAutoPickupSystem.HasEnoughAmmo(units: 1, minimum: 1).Should().BeTrue();
        RobustaAutoPickupSystem.HasEnoughAmmo(units: 0, minimum: 1).Should().BeFalse();
        RobustaAutoPickupSystem.HasEnoughAmmo(units: 2, minimum: 3).Should().BeFalse();
    }

    [Fact]
    public void HasEnoughAmmo_ZeroAsksForNothing()
    {
        RobustaAutoPickupSystem.HasEnoughAmmo(units: 0, minimum: 0).Should().BeTrue();
    }

    [Fact]
    public void Beats_IgnoresFloatNoise()
    {
        // Damage totals come back through reflection as floats, so a hair of noise is not a better gun.
        RobustaAutoPickupSystem.Beats(candidate: 20.004f, worst: 20f).Should().BeFalse();
        RobustaAutoPickupSystem.Beats(candidate: 30f, worst: 20f).Should().BeTrue();
    }

    [Fact]
    public void JitteredInterval_SpreadsSymmetricallyAroundTheBase()
    {
        // A roll of 0 is the low end, 0.5 is the base itself, and 1 is the high end. The base is chosen
        // so the whole spread sits inside the clamp, which is what makes the symmetry observable.
        RobustaAutoPickupSystem.JitteredInterval(interval: 0.5f, noise: 0.1f, roll: 0f)
            .Should().BeApproximately(0.4f, 0.0001f);

        RobustaAutoPickupSystem.JitteredInterval(interval: 0.5f, noise: 0.1f, roll: 0.5f)
            .Should().BeApproximately(0.5f, 0.0001f);

        RobustaAutoPickupSystem.JitteredInterval(interval: 0.5f, noise: 0.1f, roll: 1f)
            .Should().BeApproximately(0.6f, 0.0001f);
    }

    [Fact]
    public void JitteredInterval_ZeroNoise_IsTheBaseInterval()
    {
        RobustaAutoPickupSystem.JitteredInterval(interval: 0.15f, noise: 0f, roll: 0.37f)
            .Should().BeApproximately(0.15f, 0.0001f);
    }

    [Fact]
    public void JitteredInterval_NeverDropsBelowTheFloor()
    {
        // Noise wider than the base would otherwise produce an interval under the server's budget.
        RobustaAutoPickupSystem.JitteredInterval(interval: 0.15f, noise: 1f, roll: 0f)
            .Should().Be(RobustaAutoPickupSystem.MinInterval);
    }

    [Fact]
    public void JitteredInterval_NeverRisesAboveTheCeiling()
    {
        // The other end of the same clamp: noise must not push the wait past the slider's maximum.
        RobustaAutoPickupSystem.JitteredInterval(interval: 2f, noise: 1f, roll: 1f)
            .Should().Be(RobustaAutoPickupSystem.MaxInterval);
    }

    [Fact]
    public void JitteredInterval_StaysInsideTheSliderRange()
    {
        // Every roll, at the extremes of both sliders, lands inside the range the UI can express.
        foreach (float baseInterval in new[] { 0.15f, 0.5f, 2f })
        {
            foreach (float noise in new[] { 0f, 0.5f, 1f })
            {
                for (int i = 0; i <= 10; i++)
                {
                    float result = RobustaAutoPickupSystem.JitteredInterval(baseInterval, noise, i / 10f);

                    result.Should().BeGreaterThanOrEqualTo(RobustaAutoPickupSystem.MinInterval);
                    result.Should().BeLessThanOrEqualTo(RobustaAutoPickupSystem.MaxInterval);
                }
            }
        }
    }

    [Fact]
    public void IsFirstPickupOfBurst_TrueWhenNothingPickedUpYet()
    {
        // The very first pickup of a session is always the first of its burst.
        RobustaAutoPickupSystem.IsFirstPickupOfBurst(
                lastPickupAt: TimeSpan.MinValue, now: TimeSpan.FromSeconds(10), gap: 3f)
            .Should().BeTrue();
    }

    [Fact]
    public void IsFirstPickupOfBurst_FalseInsideTheGap()
    {
        // A pile of items picked up in quick succession is one burst, so only the first waits.
        RobustaAutoPickupSystem.IsFirstPickupOfBurst(
                lastPickupAt: TimeSpan.FromSeconds(10), now: TimeSpan.FromSeconds(12), gap: 3f)
            .Should().BeFalse();
    }

    [Fact]
    public void IsFirstPickupOfBurst_TrueOnceTheGapHasPassed()
    {
        // Three seconds of quiet starts a new burst, which is the reported bug: this used to be
        // treated as a follow-up because the flag was re-armed after every grab.
        RobustaAutoPickupSystem.IsFirstPickupOfBurst(
                lastPickupAt: TimeSpan.FromSeconds(10), now: TimeSpan.FromSeconds(14), gap: 3f)
            .Should().BeTrue();
    }

    [Fact]
    public void IsFirstPickupOfBurst_ExactlyAtTheGap_IsStillTheSameBurst()
    {
        RobustaAutoPickupSystem.IsFirstPickupOfBurst(
                lastPickupAt: TimeSpan.FromSeconds(10), now: TimeSpan.FromSeconds(13), gap: 3f)
            .Should().BeFalse();
    }
}
