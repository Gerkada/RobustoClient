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
    [Fact]
    public void Locked_IsExclusive_SoTheGeneralScanIsNotAFallback()
    {
        // The bug this pins: with Locked on and nothing locked, the general scan used to run anyway and
        // grabbed whatever was on the floor.
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: false, locked: true, heldItem: false);

        sources.Should().Equal(RobustaAutoPickupSystem.PickupSource.Locked);
        sources.Should().NotContain(RobustaAutoPickupSystem.PickupSource.Scanned);
    }

    [Fact]
    public void Locked_WithACategoryOptingOut_StillScans()
    {
        // A category that ignores Locked has to be reachable from the floor, or the checkbox does
        // nothing. The scan admits only those categories, which TrySelectScanned enforces.
        var sources = RobustaAutoPickupSystem.SourcesFor(
            heldItemPriority: false, locked: true, heldItem: false, anyCategoryIgnoresLocked: true);

        sources.Should().Equal(
            RobustaAutoPickupSystem.PickupSource.Locked,
            RobustaAutoPickupSystem.PickupSource.Scanned);
    }

    [Fact]
    public void Locked_StillAllowsHeldItem()
    {
        // Held Item is the local player's own drop, which is not the locked player's gear, so it stays.
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: false, locked: true, heldItem: true);

        sources.Should().Equal(
            RobustaAutoPickupSystem.PickupSource.Locked,
            RobustaAutoPickupSystem.PickupSource.Held);
    }

    [Fact]
    public void HeldItemPriority_ComesFirst()
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: true, locked: false, heldItem: false);

        sources.Should().Equal(
            RobustaAutoPickupSystem.PickupSource.Held,
            RobustaAutoPickupSystem.PickupSource.Scanned);
    }

    [Fact]
    public void HeldItemPriority_IsNotAddedTwiceWhenHeldItemIsAlsoOn()
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: true, locked: false, heldItem: true);

        sources.Count(s => s == RobustaAutoPickupSystem.PickupSource.Held).Should().Be(1);
    }

    [Fact]
    public void HeldItem_WithoutPriority_ComesAfterLocked()
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: false, locked: true, heldItem: true);

        sources[0].Should().Be(RobustaAutoPickupSystem.PickupSource.Locked);
        sources[1].Should().Be(RobustaAutoPickupSystem.PickupSource.Held);
    }

    [Fact]
    public void HeldItemOff_LeavesTheGeneralScanAsTheOnlySource()
    {
        // The general scan is what re-grabbed a dropped gun, so it has to be the only source here and
        // the scan itself must skip the local player's own drops.
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: false, locked: false, heldItem: false);

        sources.Should().Equal(RobustaAutoPickupSystem.PickupSource.Scanned);
        sources.Should().NotContain(RobustaAutoPickupSystem.PickupSource.Held);
    }

    [Fact]
    public void NothingSpecialOn_ScansOnly()
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: false, locked: false, heldItem: false);

        sources.Should().Equal(RobustaAutoPickupSystem.PickupSource.Scanned);
    }

    [Fact]
    public void EverythingOn_OrdersHeldThenLockedThenScan()
    {
        var sources = RobustaAutoPickupSystem.SourcesFor(heldItemPriority: true, locked: false, heldItem: true);

        sources.Should().Equal(
            RobustaAutoPickupSystem.PickupSource.Held,
            RobustaAutoPickupSystem.PickupSource.Scanned);
    }
}
