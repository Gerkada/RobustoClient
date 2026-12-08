using System;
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
    [Theory]
    [InlineData(0, 1, false, false, "Allow")] // Under the cap
    [InlineData(40, 0, false, false, "Allow")] // Zero max is unlimited (default config)
    [InlineData(1, 1, false, true, "Skip")] // At the cap without Always Equip Best
    [InlineData(1, 1, true, true, "Swap")] // At the cap with Always Equip Best and a better item
    [InlineData(1, 1, true, false, "Skip")] // At the cap with a worse item must not churn
    [InlineData(2, 1, true, true, "Skip")] // Over the cap never swaps (avoids infinite loop)
    public void Decide_ReturnsExpectedVerdict(
        int carried,
        int max,
        bool alwaysEquipBest,
        bool candidateBeatsWorst,
        string expected)
    {
        RobustaAutoPickupSystem.Decide(carried, max, alwaysEquipBest, candidateBeatsWorst)
            .Should().Be(Enum.Parse<PickupVerdict>(expected));
    }

    [Theory]
    [InlineData(3, 2, 6)] // Scales with gun count
    [InlineData(0, 2, 0)] // Zero per-gun cap is unlimited
    [InlineData(3, 0, 3)] // With no gun yet, still allows one gun's worth
    public void AmmoAllowance_ReturnsExpectedLimit(int maxPerGun, int gunCount, int expected)
    {
        RobustaAutoPickupSystem.AmmoAllowance(maxPerGun, gunCount).Should().Be(expected);
    }

    [Theory]
    [InlineData(true, 0, 1)] // Full magazine in gun counts as 1
    [InlineData(false, 0, 0)] // Empty gun counts as 0
    [InlineData(true, 2, 3)] // Adds spares to loaded magazine
    public void AmmoUnits_CountsLoadedMagazineAndSpares(bool gunFullyLoaded, int spare, int expected)
    {
        RobustaAutoPickupSystem.AmmoUnits(gunFullyLoaded, spare).Should().Be(expected);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(0, 1, false)]
    [InlineData(2, 3, false)]
    [InlineData(0, 0, true)] // Zero minimum asks for nothing
    public void HasEnoughAmmo_ChecksThreshold(int units, int minimum, bool expected)
    {
        RobustaAutoPickupSystem.HasEnoughAmmo(units, minimum).Should().Be(expected);
    }

    [Fact]
    public void Beats_IgnoresFloatNoise()
    {
        // Damage totals come back through reflection as floats, so a hair of noise is not a better gun.
        RobustaAutoPickupSystem.Beats(candidate: 20.004f, worst: 20f).Should().BeFalse();
        RobustaAutoPickupSystem.Beats(candidate: 30f, worst: 20f).Should().BeTrue();
    }

    [Theory]
    // Spreads symmetrically inside the clamp (0 = low, 0.5 = base, 1 = high), zero noise returns base, and extremes clamp.
    [InlineData(0.5f, 0.1f, 0f, 0.4f)]
    [InlineData(0.5f, 0.1f, 0.5f, 0.5f)]
    [InlineData(0.5f, 0.1f, 1f, 0.6f)]
    [InlineData(0.15f, 0f, 0.37f, 0.15f)]
    [InlineData(0.15f, 1f, 0f, RobustaAutoPickupSystem.MinInterval)]
    [InlineData(2f, 1f, 1f, RobustaAutoPickupSystem.MaxInterval)]
    public void JitteredInterval_AppliesNoiseAndClampsToSliderBounds(
        float interval,
        float noise,
        float roll,
        float expected)
    {
        RobustaAutoPickupSystem.JitteredInterval(interval, noise, roll)
            .Should().BeApproximately(expected, 0.0001f);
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

    [Theory]
    [InlineData(null, 10d, 3f, true)] // Very first pickup of a session starts a burst
    [InlineData(10d, 12d, 3f, false)] // Inside the gap is the same burst
    [InlineData(10d, 14d, 3f, true)] // Once the gap has passed, a new burst begins
    [InlineData(10d, 13d, 3f, false)] // Exactly at the gap stays in the same burst
    public void IsFirstPickupOfBurst_RespectsQuietGap(
        double? lastPickupSeconds,
        double nowSeconds,
        float gap,
        bool expected)
    {
        var lastPickupAt = lastPickupSeconds is double s ? TimeSpan.FromSeconds(s) : TimeSpan.MinValue;

        RobustaAutoPickupSystem.IsFirstPickupOfBurst(lastPickupAt, TimeSpan.FromSeconds(nowSeconds), gap)
            .Should().Be(expected);
    }
}
