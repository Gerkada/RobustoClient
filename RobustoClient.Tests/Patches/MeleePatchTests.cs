using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Content.Client.MouseRotator;
using Content.Client.Weapons.Melee;
using Content.Shared.MouseRotator;
using FluentAssertions;
using HarmonyLib;
using RobustoClient.Patches;
using RobustoClient.Systems;
using Robust.Shared.GameObjects;
using Robust.Shared.Timing;
using Xunit;

namespace RobustoClient.Tests.Patches;

/// <summary>
/// The melee aimbot rewrites the aim point from prefixes on private upstream methods. An upstream rename,
/// or a method small enough for RyuJIT to inline, would put the aimbot back on the raw mouse target with no
/// error, so these pin the targets themselves.
/// </summary>
public class MeleePatchTargetTests
{
    [Theory]
    [InlineData("ClientLightAttack")]
    [InlineData("ClientHeavyAttack")]
    [InlineData("ClientDisarm")]
    public void MeleeAttackTargets_ResolveAndStayPatchable(string name)
    {
        var target = AccessTools.Method(typeof(MeleeWeaponSystem), name);

        target.Should().NotBeNull($"{name} is the melee aimbot patch target");
        AssertAboveInlineThreshold(target!);
    }

    [Fact]
    public void MouseRotatorTarget_ResolvesAndStaysPatchable()
    {
        var target = AccessTools.Method(typeof(MouseRotatorSystem), nameof(MouseRotatorSystem.Update));

        target.Should().NotBeNull("MouseRotatorSystem.Update is the rotation patch target");
        AssertAboveInlineThreshold(target!);
    }

    /// <summary>
    /// Both rotation senders must satisfy two invariants, and each one was a live bug:
    /// <list type="bullet">
    /// <item><c>SharedMouseRotatorSystem.OnRequestRotation</c> drops a request whose <c>User</c> is not the
    /// sender's attached entity, so a rotation event without it does nothing at all.</item>
    /// <item><c>MouseRotatorSystem</c> runs inside prediction, and <c>ClientGameStateManager.PredictTicks</c>
    /// holds a live enumerator over the pending system-message queue while it replays past ticks. Raising a
    /// predictive event there mutates that queue mid-enumeration and throws "Collection was modified".</item>
    /// </list>
    /// </summary>
    [Fact]
    public void RotationSenders_FillInTheUserAndOnlyRaiseOnTheFirstPredictedTick()
    {
        var userField = AccessTools.Field(typeof(RequestMouseRotatorRotationEvent), nameof(RequestMouseRotatorRotationEvent.User));
        userField.Should().NotBeNull();

        var senders = new[]
        {
            AccessTools.Method(typeof(MeleePatch.MouseRotatorUpdate), "Prefix"),
            AccessTools.Method(typeof(RobustaSpinSystem), nameof(RobustaSpinSystem.FrameUpdate)),
        };

        foreach (var sender in senders)
        {
            sender.Should().NotBeNull();
            var instructions = PatchProcessor.GetOriginalInstructions(sender!).ToList();
            var label = $"{sender!.DeclaringType?.Name}.{sender.Name}";

            instructions.Any(instruction => instruction.operand is MethodInfo method && method.Name == nameof(IEntityManager.GetNetEntity))
                .Should().BeTrue($"{label} must resolve the sender's NetEntity");
            instructions.Any(instruction => instruction.StoresField(userField))
                .Should().BeTrue($"{label} must write User or the server ignores the rotation");

            var getterIndex = instructions.FindIndex(instruction =>
                instruction.operand is MethodInfo method &&
                method.Name == $"get_{nameof(IGameTiming.IsFirstTimePredicted)}");

            var raiseIndex = instructions.FindIndex(instruction =>
                instruction.operand is MethodInfo method &&
                method.Name == nameof(IEntityManager.RaisePredictiveEvent));

            raiseIndex.Should().BeGreaterThanOrEqualTo(0, $"{label} must raise the rotation event");
            getterIndex.Should().BeGreaterThanOrEqualTo(0,
                $"{label} must read IsFirstTimePredicted before raising a predictive event");
            getterIndex.Should().BeLessThan(raiseIndex,
                $"{label} must check IsFirstTimePredicted before raising, or it raises during the prediction replay loop");
        }
    }

    private static void AssertAboveInlineThreshold(MethodBase target)
    {
        var il = target.GetMethodBody()?.GetILAsByteArray();
        il.Should().NotBeNull();
        il!.Length.Should().BeGreaterThan(32, $"{target.DeclaringType?.Name}.{target.Name} must stay above RyuJIT's 32B inline threshold");
    }
}
