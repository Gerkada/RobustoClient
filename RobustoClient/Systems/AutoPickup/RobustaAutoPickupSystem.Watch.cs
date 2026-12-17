using System;
using System.Collections.Generic;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;

namespace RobustoClient.Systems.AutoPickup;

/// <summary>
/// Sources outside the general scan, like locked player targetting.
/// </summary>
public sealed partial class RobustaAutoPickupSystem
{
    private static readonly TimeSpan LockGrace = TimeSpan.FromSeconds(5);

    private static readonly TimeSpan HeldGrace = TimeSpan.FromSeconds(5);

    // Long enough that walking away and coming back does not re-grab the local player's own drop.
    private static readonly TimeSpan HeldExclusion = TimeSpan.FromSeconds(60);

    // Re-indexed so loot picked up after the lock is covered.
    private const float LockedRefreshInterval = 0.5f;

    private EntityUid? _lockedPlayer;

    private readonly Dictionary<EntityUid, TimeSpan> _lockedItems = new();

    private readonly Dictionary<EntityUid, TimeSpan> _heldItems = new();
    private readonly List<EntityUid> _lockedScanUids = new();
    private readonly HashSet<EntityUid> _scanSeen = new();
    private readonly List<PickupSource> _sources = new(3);
    private readonly List<EntityUid> _expired = new();

    private TimeSpan _nextLockedRefreshAt;

    // Runs every frame, before any scan.
    private void UpdateWatch()
    {
        UpdateLocked();
        PruneExpired(_heldItems);
        PruneExpired(_lockedItems);
    }

    private void UpdateLocked()
    {
        var settings = RobustaConfig.AutoPickup;
        var locked = settings.Locked ? _aim.LockedTarget : null;

        if (locked is { } target && Exists(target))
        {
            if (_lockedPlayer != target)
            {
                _lockedPlayer = target;
                _lockedItems.Clear();
                _nextLockedRefreshAt = TimeSpan.Zero;
            }

            if (_timing.CurTime >= _nextLockedRefreshAt)
            {
                _nextLockedRefreshAt = _timing.CurTime + TimeSpan.FromSeconds(LockedRefreshInterval);
                IndexLockedItems(target);
            }

            return;
        }

        // The index survives the grace period, which keeps the locked player's dropped gear eligible
        // after the key is released.
        if (_lockedPlayer == null)
            return;

        var until = _timing.CurTime + LockGrace;
        foreach (var item in _lockedItems.Keys)
            _lockedItems[item] = until;

        _lockedPlayer = null;
    }

    private void IndexLockedItems(EntityUid target)
    {
        _inventoryViewer.CollectInventoryUids(target, _lockedScanUids, _scanSeen);
        foreach (var uid in _lockedScanUids)
        {
            if (Exists(uid))
                _lockedItems[uid] = _timing.CurTime + LockGrace;
        }
    }
    private bool TrySelectTarget(EntityUid local, out EntityUid target, out bool maySwap, out EntityUid? displace)
    {
        target = default;
        maySwap = false;
        displace = null;

        var settings = RobustaConfig.AutoPickup;

        bool anyIgnoresLocked = settings.Locked && AnyCategoryIgnoresLocked();

        FillSources(_sources, settings.HeldItemPriority, settings.Locked, settings.HeldItem, anyIgnoresLocked);
        foreach (var source in _sources)
        {
            bool found;
            switch (source)
            {
                case PickupSource.Held:
                    found = TrySelectHeld(local, out target);
                    break;

                case PickupSource.Locked:
                    found = TrySelectLocked(local, out target);
                    break;

                default:
                    found = TrySelectScanned(local, settings.Locked, out target, out displace);
                    break;
            }

            if (!found)
                continue;

            // A swap needs hand room by definition, so it does not wait for Priority.
            maySwap = source != PickupSource.Scanned || settings.Priority || displace != null;
            return true;
        }

        return false;
    }

    /// <summary>Where a candidate may come from.</summary>
    internal enum PickupSource
    {
        Held,
        Locked,
        Scanned
    }

    internal static IReadOnlyList<PickupSource> SourcesFor(
        bool heldItemPriority,
        bool locked,
        bool heldItem,
        bool anyCategoryIgnoresLocked = false)
    {
        var sources = new List<PickupSource>(3);
        FillSources(sources, heldItemPriority, locked, heldItem, anyCategoryIgnoresLocked);
        return sources;
    }

    internal static void FillSources(
        List<PickupSource> sources,
        bool heldItemPriority,
        bool locked,
        bool heldItem,
        bool anyCategoryIgnoresLocked = false)
    {
        sources.Clear();

        if (heldItemPriority)
            sources.Add(PickupSource.Held);

        if (locked)
            sources.Add(PickupSource.Locked);

        // Already first in the list when Held Item Priority is on, so it is not added twice.
        if (heldItem && !heldItemPriority)
            sources.Add(PickupSource.Held);

        if (!locked || anyCategoryIgnoresLocked)
            sources.Add(PickupSource.Scanned);
    }

    // The dictionary holds the longer exclusion window, so the shorter Held Item grace is applied here.
    private bool TrySelectHeld(EntityUid local, out EntityUid target)
    {
        target = default;
        var best = float.MaxValue;

        foreach (var (item, until) in _heldItems)
        {
            // The value is the exclusion expiry, so the drop time is that minus the exclusion window.
            var droppedAt = until - HeldExclusion;
            if (_timing.CurTime >= droppedAt + HeldGrace)
                continue;

            if (!Exists(item) || IsSelfDropped(item) || !IsOnFloor(item))
                continue;

            if (DistanceTo(local, item) is not { } distance || distance > PickupRange)
                continue;

            if (Classify(item, distance, 0f) is not { } candidate)
                continue;

            if (distance >= best)
                continue;

            best = distance;
            target = candidate.Item;
        }

        return target != default;
    }

    private bool TrySelectLocked(EntityUid local, out EntityUid target)
    {
        target = default;
        PickupCandidate? best = null;

        foreach (var (item, _) in _lockedItems)
        {
            if (!Exists(item) || IsSelfDropped(item) || !IsOnFloor(item))
                continue;

            if (DistanceTo(local, item) is not { } distance || distance > PickupRange)
                continue;

            // Locked overrides Minimum Melee, so the floor is zero.
            if (Classify(item, distance, 0f) is not { } candidate)
                continue;

            if (best == null || PickupCandidate.IsBetter(candidate, best.Value))
                best = candidate;
        }

        if (best is not { } found)
            return false;

        target = found.Item;
        return true;
    }

    // With Locked on, the scan admits only the categories that opted out of it.
    private bool TrySelectScanned(EntityUid local, bool locked, out EntityUid target, out EntityUid? displace)
    {
        target = default;
        displace = null;

        if (_timing.CurTime < _nextScanAt)
            return false;

        _nextScanAt = _timing.CurTime + TimeSpan.FromSeconds(ScanInterval);
        _scanRan = true;

        // The caps count what is already carried, so the tally is rebuilt once per scan rather than
        // once per candidate.
        TallyCarried(local);

        var origin = Transform(local).Coordinates;
        _nearby.Clear();
        _lookup.GetEntitiesInRange(origin, PickupRange, _nearby, LookupFlags.Uncontained);

        PickupCandidate? best = null;
        EntityUid? bestDisplaced = null;
        float minimumMelee = RobustaConfig.AutoPickup.MinimumMelee;

        foreach (var item in _nearby)
        {
            if (item == local || IsSelfDropped(item))
                continue;

            if (_heldItems.ContainsKey(item))
                continue;

            if (DistanceTo(local, item) is not { } distance)
                continue;

            if (Classify(item, distance, minimumMelee) is not { } candidate)
                continue;

            if (locked && !RobustaConfig.AutoPickup.For(candidate.Category).IgnoreLocked)
                continue;

            var verdict = VerdictFor(candidate, out var displaced);
            if (verdict == PickupVerdict.Skip)
                continue;

            if (best != null && !PickupCandidate.IsBetter(candidate, best.Value))
                continue;

            best = candidate;
            bestDisplaced = verdict == PickupVerdict.Swap ? displaced : null;
        }

        if (best is not { } found)
            return false;

        target = found.Item;
        displace = bestDisplaced;
        return true;
    }

    private float? DistanceTo(EntityUid from, EntityUid to)
    {
        var origin = _transform.GetMapCoordinates(from);
        var other = _transform.GetMapCoordinates(to);

        return origin.MapId == other.MapId ? (other.Position - origin.Position).Length() : null;
    }

    // A hand losing an item also fires when it is stowed into a backpack, and the locked index holds
    // items still inside the target, so both need this filter.
    private bool IsOnFloor(EntityUid item) => !_container.TryGetContainingContainer((item, null, null), out _);
    private void PruneExpired(Dictionary<EntityUid, TimeSpan> items)
    {
        if (items.Count == 0)
            return;

        _expired.Clear();
        foreach (var (item, until) in items)
        {
            if (_timing.CurTime < until && Exists(item))
                continue;

            _expired.Add(item);
        }

        foreach (var item in _expired)
            items.Remove(item);
    }

    // The record is kept even while Held Item is off. Without it the item falls through to the general
    // scan, which cannot tell it came from the local player, and a dropped gun came back by its own
    // category.
    private void OnHandEmptied(EntRemovedFromContainerMessage args)
    {
        if (!RobustaConfig.AutoPickup.Enabled || !_hands.TryGetHand(args.Container.Owner, args.Container.ID, out _))
            return;

        _nextScanAt = TimeSpan.Zero;

        if (_player.LocalSession?.AttachedEntity != args.Container.Owner)
            return;

        if (IsSelfDropped(args.Entity) || !IsOnFloor(args.Entity))
            return;

        _heldItems[args.Entity] = _timing.CurTime + HeldExclusion;
    }

    private void OnHandFilled(EntInsertedIntoContainerMessage args)
    {
        if (_player.LocalSession?.AttachedEntity != args.Container.Owner ||
            !_hands.TryGetHand(args.Container.Owner, args.Container.ID, out _))
            return;

        _heldItems.Remove(args.Entity);
        _lockedItems.Remove(args.Entity);
    }
}
