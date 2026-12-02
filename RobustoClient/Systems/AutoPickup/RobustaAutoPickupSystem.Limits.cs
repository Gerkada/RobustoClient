using System;
using System.Collections.Generic;
using Content.Shared.Weapons.Ranged.Components;
using Content.Shared.Weapons.Ranged.Events;
using Robust.Shared.GameObjects;

namespace RobustoClient.Systems.AutoPickup;
internal enum PickupVerdict
{
    Allow,
    Skip,
    Swap
}

/// <summary>What the local player already carries in one category.</summary>
internal readonly record struct CarriedTally(int Count, EntityUid Weakest, float WeakestScore);

/// <summary>
/// The per category caps.
/// </summary>
public sealed partial class RobustaAutoPickupSystem
{
    private readonly Dictionary<PickupCategory, CarriedTally> _carried = new();
    private readonly HashSet<EntityUid> _ammoNearby = new();
    private TimeSpan _nextSwapAt;
    private const float SwapInterval = 1f;

    /// <summary>
    /// Whether a candidate may be taken, given what is already carried.
    /// </summary>
    /// <param name="carried">How many of the category the player already has.</param>
    /// <param name="max">The configured cap. Zero or less is unlimited.</param>
    /// <param name="alwaysEquipBest">Whether a full category may displace its weakest member.</param>
    /// <param name="candidateBeatsWorst">Whether the candidate outranks that weakest member.</param>
    internal static PickupVerdict Decide(int carried, int max, bool alwaysEquipBest, bool candidateBeatsWorst)
    {
        if (max <= 0 || carried < max)
            return PickupVerdict.Allow;

        if (carried > max)
            return PickupVerdict.Skip;

        if (!alwaysEquipBest || !candidateBeatsWorst)
            return PickupVerdict.Skip;

        return PickupVerdict.Swap;
    }

    /// <summary>
    /// How many magazines the ammo cap allows. The cap is per gun.
    /// </summary>
    internal static int AmmoAllowance(int maxPerGun, int gunCount) => maxPerGun <= 0 ? 0 : maxPerGun * Math.Max(1, gunCount);

    /// <summary>
    /// Ammo units available for a gun, a full magazine already in it counts as one.
    /// </summary>
    internal static int AmmoUnits(bool gunFullyLoaded, int spare) => (gunFullyLoaded ? 1 : 0) + spare;

    /// <summary>Whether <paramref name="units"/> clears the Ammo Priority threshold. Zero asks for nothing.</summary>
    internal static bool HasEnoughAmmo(int units, int minimum) => minimum <= 0 || units >= minimum;

    /// <summary>Whether a candidate outranks the weakest carried item, tolerating float noise.</summary>
    internal static bool Beats(float candidate, float worst) => candidate - worst > PickupCandidate.ScoreTolerance;


    internal const float MinInterval = 0.15f;
    internal const float MaxInterval = 2f;

    /// <summary>
    /// <paramref name="interval"/> with symmetric noise applied. <paramref name="roll"/> is in
    /// <c>[0,1)</c>, so the result lands in <c>[interval - noise, interval + noise]</c>, clamped to
    /// <c>[MinInterval, MaxInterval]</c> so noise can never push the wait outside the slider's range.
    /// Pure, so the spread is testable without a client.
    /// </summary>
    internal static float JitteredInterval(float interval, float noise, float roll) =>
        Math.Clamp(interval + (roll * 2f - 1f) * noise, MinInterval, MaxInterval);

    /// <summary>
    /// Whether a pickup at <paramref name="now"/> starts a new burst, and so waits out First Pickup
    /// Delay. True when nothing has been picked up for longer than <paramref name="gap"/>, which
    /// includes the very first pickup of a session.
    /// </summary>
    internal static bool IsFirstPickupOfBurst(TimeSpan lastPickupAt, TimeSpan now, float gap) =>
        lastPickupAt == TimeSpan.MinValue || now - lastPickupAt > TimeSpan.FromSeconds(gap);

    // Reused so the per-scan loops do not allocate.
    private static readonly PickupCategory[] AllCategories = Enum.GetValues<PickupCategory>();

    // Lets the tally be skipped entirely by default.
    private static bool AnyMaxSet()
    {
        var settings = RobustaConfig.AutoPickup;

        foreach (var category in AllCategories)
        {
            if (settings.For(category).Max > 0)
                return true;
        }

        return false;
    }

    private int MaxFor(PickupCategory category)
    {
        var settings = RobustaConfig.AutoPickup.For(category);

        return category == PickupCategory.Ammo
            ? AmmoAllowance(settings.Max, GunCount())
            : settings.Max;
    }

    private int GunCount() =>
        _carried.TryGetValue(PickupCategory.Guns, out var tally) ? tally.Count : 0;

    // A magazine loaded into a gun is not a spare, so anything inside a gun's magazine or chamber slot
    // is left out of the count.
    private void TallyCarried(EntityUid local)
    {
        _carried.Clear();

        if (!AnyMaxSet())
            return;

        foreach (var entry in _inventoryViewer.GetFullInventory(local))
        {
            if (IsLoadedIntoGun(entry.Uid))
                continue;

            if (Categorize(entry.Uid) is not var (category, score))
                continue;

            if (_carried.TryGetValue(category, out var tally))
            {
                if (score < tally.WeakestScore)
                    tally = tally with { Weakest = entry.Uid, WeakestScore = score };

                _carried[category] = tally with { Count = tally.Count + 1 };
            }
            else
            {
                _carried[category] = new CarriedTally(1, entry.Uid, score);
            }
        }
    }

    private PickupVerdict VerdictFor(in PickupCandidate candidate, out EntityUid? displaced)
    {
        displaced = null;

        var settings = RobustaConfig.AutoPickup;
        int carried = _carried.TryGetValue(candidate.Category, out var tally) ? tally.Count : 0;

        bool beatsWorst = false;
        if (carried > 0 && Beats(candidate.Score, tally.WeakestScore))
            beatsWorst = true;

        var verdict = Decide(carried, MaxFor(candidate.Category), settings.AlwaysEquipBest, beatsWorst);
        if (verdict != PickupVerdict.Swap)
            return verdict;

        // A swap is a fetch plus a drop, so it is rate limited.
        if (_timing.CurTime < _nextSwapAt)
            return PickupVerdict.Skip;

        // Ammo Priority
        if (candidate.Category == PickupCategory.Guns &&
            settings.AmmoPriority &&
            !HasEnoughAmmo(CountAmmoFor(candidate.Item), settings.MinMagazines))
        {
            return PickupVerdict.Skip;
        }

        displaced = tally.Weakest;
        return verdict;
    }

    // An ammo box counts only when the gun's whitelist accepts the box itself, not its
    // contents. Upgrade if boxes become the common way to carry ammo.
    private int CountAmmoFor(EntityUid gun)
    {
        var ev = new GetAmmoCountEvent();
        RaiseLocalEvent(gun, ref ev, false);

        int spare = 0;

        if (_player.LocalSession?.AttachedEntity is { } local)
        {
            var origin = Transform(local).Coordinates;
            _ammoNearby.Clear();
            _lookup.GetEntitiesInRange(origin, PickupRange, _ammoNearby, LookupFlags.Uncontained);

            foreach (var item in _ammoNearby)
            {
                if (item != gun && IsUsableAmmoFor(gun, item))
                    spare++;
            }

            foreach (var entry in _inventoryViewer.GetFullInventory(local))
            {
                if (entry.Uid == gun || IsLoadedIntoGun(entry.Uid))
                    continue;

                if (IsUsableAmmoFor(gun, entry.Uid))
                    spare++;
            }
        }

        return AmmoUnits(ev.Capacity > 0 && ev.Count == ev.Capacity, spare);
    }

    private bool IsUsableAmmoFor(EntityUid gun, EntityUid item)
    {
        if (!AcceptsAmmo(gun, item))
            return false;

        if (TryComp<CartridgeAmmoComponent>(item, out var cartridge) && cartridge.Spent)
            return false;

        var ev = new GetAmmoCountEvent();
        RaiseLocalEvent(item, ref ev, false);
        if (ev.Count > 0)
            return true;

        // A single loose shell or cartridge reports no count of its own.
        return HasComp<AmmoComponent>(item) || HasComp<CartridgeAmmoComponent>(item);
    }

    // Such an item is loaded, not spare, and counting it would let one magazine satisfy the threshold
    // twice.
    private bool IsLoadedIntoGun(EntityUid item)
    {
        if (!_container.TryGetContainingContainer((item, null, null), out var container))
            return false;

        return container.ID == MagazineSlot || container.ID == ChamberSlot;
    }
}
