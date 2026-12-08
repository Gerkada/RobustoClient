using System;
using System.Collections.Generic;
using Content.Shared.Containers.ItemSlots;
using Content.Shared.Cuffs.Components;
using Content.Shared.Flash.Components;
using Content.Shared.Hands.Components;
using Content.Shared.Storage;
using Content.Shared.Tag;
using Content.Shared.Weapons.Melee;
using Content.Shared.Weapons.Ranged.Components;
using Robust.Shared.GameObjects;
using Robust.Shared.Prototypes;
using RobustoClient.Reflection;
using RobustoClient.Systems.PlayerState;

namespace RobustoClient.Systems.AutoPickup;

public enum PickupTier
{
    Utility = 1,
    Melee = 2,
    Gun = 3
}
public enum PickupCategory
{
    Guns,
    Melee,
    Ammo,
    Syndicate,
    Handcuffs,
    Flash,
    Baton,
    Disabler
}

/// <summary>One item the system may grab, with the numbers that rank it.</summary>
public readonly record struct PickupCandidate(
    EntityUid Item,
    PickupTier Tier,
    float Score,
    float Distance,
    PickupCategory Category = PickupCategory.Guns)
{
    // Damage totals come back through reflection as floats.
    internal const float ScoreTolerance = 0.01f;

    public static bool IsBetter(PickupCandidate candidate, PickupCandidate incumbent)
    {
        if (candidate.Tier != incumbent.Tier)
            return candidate.Tier > incumbent.Tier;

        if (MathF.Abs(candidate.Score - incumbent.Score) > ScoreTolerance)
            return candidate.Score > incumbent.Score;

        return candidate.Distance < incumbent.Distance;
    }
}

/// <summary>
/// Turns an entity into a <see cref="PickupCandidate"/>: which category it belongs to, and the number
/// that ranks it inside that category.
/// </summary>
public sealed partial class RobustaAutoPickupSystem
{
    private static readonly ProtoId<TagPrototype> StunbatonTag = "Stunbaton";
    private static readonly string[] AmmoSourceSlots = ["belt", "back", "pocket1", "pocket2", "suitstorage"];
    private PickupCandidate? Classify(EntityUid item, float distance, float minimumMelee)
    {
        if (Categorize(item) is not var (category, score))
            return null;

        if (!IsEnabled(category))
            return null;

        // Filters
        if (category == PickupCategory.Melee && score < minimumMelee)
            return null;

        return new PickupCandidate(item, TierOf(category), score, distance, category);
    }

    private (PickupCategory Category, float Score)? Categorize(EntityUid item)
    {
        // A gun is ranked by what one shot of its projectile does, so a WT550 outranks a pistol.
        if (HasComp<GunComponent>(item))
        {
            var stamina = _playerState.GetProjectileStamina(item);

            // A disabler is a gun that does no lethal damage, and has its own switch.
            return stamina > 0f
                ? (PickupCategory.Disabler, stamina)
                : (PickupCategory.Guns, _playerState.GetProjectileDamage(item));
        }

        if (TryComp<MeleeWeaponComponent>(item, out var melee))
            return (PickupCategory.Melee, ReflectConvert.DamageTotal(melee.Damage));

        if (HasComp<HandcuffComponent>(item))
            return (PickupCategory.Handcuffs, 0f);

        if (HasComp<FlashComponent>(item))
            return (PickupCategory.Flash, 0f);

        if (_tag.HasTag(item, StunbatonTag))
            return (PickupCategory.Baton, 0f);

        if (IsAmmoForCarriedGun(item))
            return (PickupCategory.Ammo, 0f);

        if (_syndicate.IsSyndicateGear(item))
            return (PickupCategory.Syndicate, 0f);

        return null;
    }

    // Ammo Priority implies ammo, so the magazines that satisfied its threshold get collected.
    private static bool IsEnabled(PickupCategory category)
    {
        var settings = RobustaConfig.AutoPickup;

        return settings.For(category).Enabled ||
               (category == PickupCategory.Ammo && settings.AmmoPriority);
    }

    private static PickupTier TierOf(PickupCategory category) => category switch
    {
        PickupCategory.Guns => PickupTier.Gun,
        PickupCategory.Melee => PickupTier.Melee,
        _ => PickupTier.Utility
    };

    // Loose ammo is only worth grabbing when there is something to load it into.
    private bool IsAmmoForCarriedGun(EntityUid item)
    {
        if (_player.LocalSession?.AttachedEntity is not { } local)
            return false;

        if (TryComp<HandsComponent>(local, out var hands))
        {
            foreach (var hand in hands.Hands.Keys)
            {
                if (_itemUtil.GetHeldInHand(local, hands, hand) is { } held && AcceptsAmmo(held, item))
                    return true;
            }
        }

        foreach (var slot in AmmoSourceSlots)
        {
            if (!_inventory.TryGetSlotEntity(local, slot, out var slotEntity) || slotEntity is not { } holder)
                continue;

            if (AcceptsAmmo(holder, item))
                return true;

            if (!TryComp<StorageComponent>(holder, out var storage))
                continue;

            foreach (var stored in storage.Container.ContainedEntities)
            {
                if (AcceptsAmmo(stored, item))
                    return true;
            }
        }

        return false;
    }

    private bool AcceptsAmmo(EntityUid gun, EntityUid ammo)
    {
        if (!HasComp<GunComponent>(gun))
            return false;

        if (TryComp<BallisticAmmoProviderComponent>(gun, out var ballistic) &&
            ballistic.Whitelist != null &&
            !_whitelist.IsWhitelistFail(ballistic.Whitelist, ammo))
        {
            return true;
        }

        if (!TryComp<ItemSlotsComponent>(gun, out var slots) ||
            !slots.Slots.TryGetValue(MagazineSlot, out var magazine) ||
            magazine.Whitelist == null)
        {
            return false;
        }

        return !_whitelist.IsWhitelistFail(magazine.Whitelist, ammo);
    }
}
