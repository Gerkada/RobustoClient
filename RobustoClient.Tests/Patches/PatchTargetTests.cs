using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using FluentAssertions;
using HarmonyLib;
using RobustoClient.Patches;
using RobustoClient.Reflection;
using RobustoClient.Systems;
using RobustoClient.Systems.AutoChem;
using RobustoClient.Systems.Construction;
using RobustoClient.Systems.Hacking;
using Robust.Shared.GameObjects;
using Xunit;

namespace RobustoClient.Tests.Patches;

/// <summary>
/// Both self-display patches hang off upstream members by name, so an upstream rename would put the
/// health bar and status icons back on the local player without any error. These assert the targets
/// still resolve and keep the shapes the prefixes and postfixes assume.
/// </summary>
public class LocalPlayerOverlayFilterTests
{
    static LocalPlayerOverlayFilterTests()
    {
        // Load upstream assemblies before by-name lookups run, regardless of xUnit test scheduling order.
        Assembly.Load("Content.Client");
        Assembly.Load("Robust.Client");
    }

    [Fact]
    public void HarmonySkipsTheUnavailableHealthBarHook()
    {
        var harmony = new Harmony("tests.robusto.self-health-bar");
        var overlay = Reflect.FindTypeByName("EntityHealthBarOverlay");
        var (active, inactive) = Reflect.GetMethod(overlay, "CalcProgress", ReflectOptions.Any) != null
            ? (typeof(SelfHealthBarPatch), typeof(SelfHealthBarDrawPatch))
            : (typeof(SelfHealthBarDrawPatch), typeof(SelfHealthBarPatch));
        try
        {
            harmony.CreateClassProcessor(inactive).Patch();
            harmony.GetPatchedMethods().Should().BeEmpty();

            // Check eligibility without installing a native detour in the test runner.
            AccessTools.Method(active, "Prepare").Invoke(null, null).Should().Be(true);
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
        }
    }

    [Fact]
    public void HealthBarPatchTarget_Resolves()
    {
        var legacyTargets = TargetMethods(typeof(SelfHealthBarPatch));
        var drawTargets = TargetMethods(typeof(SelfHealthBarDrawPatch));

        (legacyTargets.Length + drawTargets.Length).Should().Be(
            1, "exactly one health-bar self-filter hook must activate for the running upstream shape");

        if (legacyTargets.Length == 1)
        {
            var target = legacyTargets[0];
            target.Name.Should().Be("CalcProgress");
            // The prefix fakes a null result, which is what makes the draw loop skip the entity.
            ((MethodInfo)target).ReturnType.Should().Be(typeof((float, bool)?));
            target.GetParameters().Should().Contain(p => p.Name == "uid");
            AssertAboveInlineThreshold(target);
            return;
        }

        var draw = drawTargets[0];
        draw.Name.Should().Be("Draw");
        AssertAboveInlineThreshold(draw);

        var transpiler = AccessTools.Method(typeof(SelfHealthBarDrawPatch), "Transpiler");
        transpiler.Should().NotBeNull();

        var il = new DynamicMethod("HealthBarTranspilerProbe", typeof(void), Type.EmptyTypes).GetILGenerator();
        var original = PatchProcessor.GetOriginalInstructions(draw, il).ToList();
        var patched = ((IEnumerable<CodeInstruction>)transpiler!.Invoke(null, [original, il])!).ToList();

        var hideIndex = patched.FindIndex(instruction =>
            instruction.operand is MethodInfo method &&
            method.Name == nameof(SelfHealthBarDrawPatch.ShouldHideOwnHealthBar) &&
            method.DeclaringType == typeof(SelfHealthBarDrawPatch));

        hideIndex.Should().BeGreaterThan(0, "the transpiler must inject the local-player skip inside Draw");
        patched[hideIndex + 1].opcode.Should().Be(OpCodes.Brtrue);
    }

    [Fact]
    public void StatusIconPatchTarget_Resolves()
    {
        var target = SingleTarget(typeof(SelfStatusIconPatch));

        target.Name.Should().Be("GetStatusIcons");
        // The postfix clears the returned list in place, so the return type must be a mutable list.
        ((MethodInfo)target).ReturnType.Should().Be(typeof(List<Content.Shared.StatusIcon.StatusIconData>));
        target.GetParameters().Should().Contain(p => p.Name == "uid");
        AssertAboveInlineThreshold(target);
    }

    [Fact]
    public void OverlaysPatchTarget_ResolvesAndExceedsInlineThreshold()
    {
        var targetMethods = ((IEnumerable)AccessTools.Method(typeof(OverlaysPatch), "TargetMethods")!.Invoke(null, null)!)
            .Cast<MethodBase>()
            .ToArray();

        // One hook on Clyde's overlay list covers every overlay in every space.
        targetMethods.Should().ContainSingle("Clyde.GetOverlaysForSpace is the only overlay filter hook");
        targetMethods[0].Name.Should().Be("GetOverlaysForSpace");
        AssertAboveInlineThreshold(targetMethods[0]);
    }

    [Fact]
    public void SpriteGetFramePatchTarget_Resolves()
    {
        var target = SingleTarget(typeof(SpriteGetFramePatch));

        target.Name.Should().Be("GetFrame");
        target.GetParameters().Should().Contain(p => p.Name == "spriteSpec");
        AssertAboveInlineThreshold(target);
    }

    [Fact]
    public void ThrowHookTarget_ResolvesAndExceedsInlineThreshold()
    {
        // Load the upstream assembly first so the by-name lookup cannot cache a miss.
        _ = typeof(Robust.Client.GameObjects.InputSystem);

        var target = RobustaThrowPatch.ResolveHook();

        target.Should().NotBeNull("the throw aimbot hangs off this method, and a rename would disable it silently");
        target!.Name.Should().Be("HandleInputCommand");
        AssertAboveInlineThreshold(target);
    }

    private static void AssertAboveInlineThreshold(MethodBase target)
    {
        var il = target.GetMethodBody()?.GetILAsByteArray();
        il.Should().NotBeNull();
        il!.Length.Should().BeGreaterThan(32, $"{target.DeclaringType?.Name}.{target.Name} must stay above RyuJIT's 32B inline threshold");
    }

    private static MethodBase SingleTarget(Type patchType) =>
        TargetMethods(patchType).Should().ContainSingle().Subject;

    private static MethodBase[] TargetMethods(Type patchType) =>
        ((IEnumerable)AccessTools.Method(patchType, "TargetMethods")!.Invoke(null, null)!)
            .Cast<MethodBase>()
            .ToArray();
}

/// <summary>
/// The solvers are used from headless tests and from the client, so a field that pulls in a
/// client-only assembly would make them uninstantiable without a running client.
/// </summary>
public class SolverAssemblyBoundaryTests
{
    [Theory]
    [InlineData(typeof(RobustaRecipeSolver))]
    [InlineData(typeof(RobustaWiresSolver))]
    [InlineData(typeof(RobustaConstructionSolver))]
    public void SolverFields_DoNotReferenceClientOnlyAssemblies(Type solverType)
    {
        var fields = solverType.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        foreach (var field in fields)
        {
            var asmName = field.FieldType.Assembly.GetName().Name ?? string.Empty;
            asmName.Should().NotStartWith("Robust.Client", $"field {solverType.Name}.{field.Name} prevents headless instantiation");
            asmName.Should().NotStartWith("Content.Client", $"field {solverType.Name}.{field.Name} prevents headless instantiation");
        }
    }
}

/// <summary>
/// We compile against the space-station-14 submodule but load into whatever upstream the user runs, so a
/// <c>typeof</c> or a direct member read on an upstream type is a latent crash on a fork. These pin the
/// two routes that survive a namespace move and a field-to-property change.
/// </summary>
public class ForkDivergentMemberTests
{
    /// <summary>
    /// <c>MobStateComponent.CurrentState</c> is a field upstream and a property on Goob, so a direct read
    /// compiles to <c>ldfld</c> and throws <c>MissingFieldException</c> on Goob. That killed the aimbot and
    /// target lock outright.
    /// </summary>
    [Fact]
    public void AimSystem_ReadsLifeStateThroughTheSystem()
    {
        var filter = typeof(RobustaAimSystem)
            .GetMethod("FilterEntity", BindingFlags.Instance | BindingFlags.NonPublic);

        filter.Should().NotBeNull();

        var instructions = PatchProcessor.GetOriginalInstructions(filter!).ToList();

        instructions.Any(instruction =>
                instruction.operand is FieldInfo field &&
                field.Name == "CurrentState" &&
                field.DeclaringType == typeof(Content.Shared.Mobs.Components.MobStateComponent))
            .Should().BeFalse("reading MobStateComponent.CurrentState directly throws MissingFieldException on Goob");

        instructions.Any(instruction =>
                instruction.operand is MethodInfo method &&
                method.DeclaringType == typeof(Content.Shared.Mobs.Systems.MobStateSystem))
            .Should().BeTrue("FilterEntity must read life state through MobStateSystem");
    }

    /// <summary>
    /// <c>OrganComponent</c> moved from <c>Content.Shared.Body</c> to <c>Content.Shared.Body.Organ</c> on
    /// Goob, so a <c>typeof</c> or a <c>HasComp&lt;T&gt;</c> bakes in the namespace and throws
    /// <c>TypeLoadException</c> every frame. It must resolve by simple name instead.
    /// </summary>
    [Fact]
    public void InventoryViewer_ResolvesOrganComponentBySimpleName()
    {
        var field = typeof(RobustaInventoryViewerSystem)
            .GetField("OrganComponentType", BindingFlags.Static | BindingFlags.NonPublic);

        field.Should().NotBeNull("the organ filter must go through a resolved Type, not a typeof");
        field!.FieldType.Should().Be(typeof(Type));

        PatchProcessor.GetOriginalInstructions(typeof(RobustaInventoryViewerSystem).TypeInitializer!)
            .Any(instruction =>
                instruction.operand is MethodInfo method &&
                method.DeclaringType == typeof(Reflect) &&
                method.Name == nameof(Reflect.FindTypeByName))
            .Should().BeTrue("OrganComponent must be resolved by simple name so a namespace move cannot break it");

        var shouldCollectItem = typeof(RobustaInventoryViewerSystem)
            .GetMethod("ShouldCollectItem", BindingFlags.Instance | BindingFlags.NonPublic);

        shouldCollectItem.Should().NotBeNull();

        PatchProcessor.GetOriginalInstructions(shouldCollectItem!)
            .Any(instruction =>
                instruction.operand is FieldInfo info &&
                info == field)
            .Should().BeTrue("ShouldCollectItem must filter organs through OrganComponentType");

        // The type can appear either as a Type operand or as a generic argument, so both are checked.
        foreach (var methodName in new[] { "ShouldCollectItem", "AddItem" })
        {
            var method = typeof(RobustaInventoryViewerSystem)
                .GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);

            method.Should().NotBeNull();

            var instructions = PatchProcessor.GetOriginalInstructions(method!).ToList();

            instructions.Any(instruction => instruction.operand is Type type && type.Name == "OrganComponent")
                .Should().BeFalse("a typeof(OrganComponent) throws TypeLoadException on a fork that moved the namespace");

            instructions.Any(instruction =>
                    instruction.operand is MethodInfo call &&
                    call.IsGenericMethod &&
                    call.GetGenericArguments().Any(arg => arg.Name == "OrganComponent"))
                .Should().BeFalse("a HasComp<OrganComponent> bakes in the namespace and throws TypeLoadException on Goob");
        }
    }
}

