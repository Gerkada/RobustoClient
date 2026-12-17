using System.Linq;
using System.Reflection;
using Content.Shared.Hands.Components;
using HarmonyLib;
using Robust.Shared.Containers;
using RobustoClient.Systems.AutoPickup;
using Xunit;

namespace RobustoClient.Tests.Systems.AutoPickup;

public class HandSubscriptionTests
{
    [Fact]
    public void Initialize_ObservesContainerBroadcastsWithoutClaimingHandsEvents()
    {
        var initialize = typeof(RobustaAutoPickupSystem).GetMethod(nameof(RobustaAutoPickupSystem.Initialize))!;
        var subscriptions = PatchProcessor.GetOriginalInstructions(initialize)
            .Select(i => i.operand).OfType<MethodInfo>()
            .Where(m => m.Name == "SubscribeLocalEvent")
            .Select(m => m.GetGenericArguments()).ToArray();

        Assert.DoesNotContain(subscriptions, types => types.Length == 2 && types[0] == typeof(HandsComponent));
        Assert.Contains(subscriptions, types => types.SequenceEqual(new[] { typeof(EntRemovedFromContainerMessage) }));
        Assert.Contains(subscriptions, types => types.SequenceEqual(new[] { typeof(EntInsertedIntoContainerMessage) }));
    }
}