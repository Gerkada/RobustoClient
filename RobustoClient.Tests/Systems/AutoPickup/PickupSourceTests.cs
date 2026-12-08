using System.Linq;
using FluentAssertions;
using RobustoClient.Systems.AutoPickup;
using Xunit;

namespace RobustoClient.Tests.Systems.AutoPickup;

/// <summary>
/// Which sources the pickup system consults, and in what order. Pure, so it needs no client.
/// </summary>
public class PickupSourceTests
{
    [Theory]
    // Locked without an opting-out category excludes Scanned so it never falls back to floor loot.
    [InlineData(false, true, false, false, new[] { "Locked" })]
    // A category that ignores Locked must still reach the floor scan.
    [InlineData(false, true, false, true, new[] { "Locked", "Scanned" })]
    // Held Item is the local player's own drop, so Locked keeps it after Locked.
    [InlineData(false, true, true, false, new[] { "Locked", "Held" })]
    // Held Item Priority puts Held first and is not added twice when Held Item is also on.
    [InlineData(true, false, false, false, new[] { "Held", "Scanned" })]
    [InlineData(true, false, true, false, new[] { "Held", "Scanned" })]
    [InlineData(true, true, true, true, new[] { "Held", "Locked", "Scanned" })]
    // With nothing special enabled, only the general scan runs.
    [InlineData(false, false, false, false, new[] { "Scanned" })]
    public void SourcesFor_OrdersEnabledSourcesCorrectly(
        bool heldItemPriority,
        bool locked,
        bool heldItem,
        bool anyCategoryIgnoresLocked,
        string[] expected)
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(
            heldItemPriority, locked, heldItem, anyCategoryIgnoresLocked);

        sources.Select(s => s.ToString()).Should().Equal(expected);
    }

    [Fact]
    public void FillSources_ClearsReusedDestinationBufferAcrossCalls()
    {
        var buffer = new System.Collections.Generic.List<RobustaAutoPickupSystem.PickupSource>
        {
            RobustaAutoPickupSystem.PickupSource.Held,
            RobustaAutoPickupSystem.PickupSource.Locked
        };

        RobustaAutoPickupSystem.FillSources(buffer, heldItemPriority: false, locked: false, heldItem: false);

        buffer.Should().Equal(RobustaAutoPickupSystem.PickupSource.Scanned);
    }
}
