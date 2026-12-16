using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using Content.Shared.Eye.Blinding.Components;
using Content.Shared.StatusIcon;
using HarmonyLib;
using Robust.Client.GameObjects;
using Robust.Client.Graphics;
using Robust.Client.Player;
using Robust.Shared.Utility;
using RobustoClient.Reflection;

namespace RobustoClient.Patches;

/// <summary>
/// Skips the upstream full-screen effects when <see cref="RobustaConfig.DisableVisualOverlays"/> is set.
/// </summary>
/// <remarks>
/// Filters the overlay list Clyde is about to draw rather than patching each effect type, so one hook
/// covers every space. <see cref="FilterNames"/> is the explicit list.
/// </remarks>
[HarmonyPatch]
internal static class OverlaysPatch
{
    /// <summary>
    /// Overlays to filter. Add a name here to hide a new effect.
    /// </summary>
    /// <remarks>
    /// Simple names, resolved through <see cref="Reflect.FindTypeByName"/>. A fork or an older upstream
    /// may not ship one of these, and a name that does not resolve is simply skipped.
    /// </remarks>
    private static readonly string[] FilterNames =
    [
        "FlashOverlay",
        "BlindOverlay",
        "BlurryVisionOverlay",
        "DrunkOverlay",
        "RainbowOverlay",
        "DrowsinessOverlay",
        "BlackAndWhiteOverlay",
        "NoirOverlay",
        "NightVisionOverlay",
        "ImageOverlay" // Paints a texture over the viewport.
    ];

    private static readonly ConcurrentDictionary<Type, bool> Filtered = new();

    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        // Clyde is internal, so the type is resolved by name.
        var method = Reflect.GetMethod(
            Reflect.FindType("Robust.Client.Graphics.Clyde.Clyde"), 
            "GetOverlaysForSpace", ReflectOptions.Any);

        if (method == null)
        {
            MarseyLogger.Warn("[Overlays] Clyde.GetOverlaysForSpace not found; visual overlays will not be suppressed.");
            yield break;
        }

        yield return method;
    }

    [HarmonyPostfix]
    private static void Postfix(List<Overlay> __result)
    {
        if (!RobustaConfig.DisableVisualOverlays)
            return;

        for (var i = __result.Count - 1; i >= 0; i--)
        {
            var overlay = __result[i];
            if (!ShouldSuppress(overlay))
                continue;

            // BlindOverlay clears _lightManager.Enabled in Draw and relies on BeforeDraw to restore it.
            // Skipping the draw entirely means that restore never runs, so do it here.
            if (overlay.GetType().Name == "BlindOverlay")
                RestoreBlindLightSetup();

            __result.RemoveAt(i);
        }
    }

    /// <summary>Whether this overlay is on the filter list and should be skipped.</summary>
    internal static bool ShouldSuppress(Overlay overlay) => IsFiltered(overlay.GetType());

    /// <summary>Whether this overlay type is on the filter list.</summary>
    internal static bool IsFiltered(Type type) =>
        Filtered.GetOrAdd(type, static candidate =>
        {
            foreach (var name in FilterNames)
            {
                if (Reflect.FindTypeByName(name) == candidate)
                    return true;
            }

            return false;
        });

    private static void RestoreBlindLightSetup()
    {
        if (SelfOverlayFilter.LocalPlayer is not { } player)
            return;

        var entities = IoCManager.Resolve<IEntityManager>();
        if (!entities.TryGetComponent<BlindableComponent>(player, out var blind) || !blind.LightSetup)
            return;

        IoCManager.Resolve<ILightManager>().Enabled = true;
        blind.LightSetup = false;
        blind.GraceFrame = false;
    }
}

/// <summary>State the self-overlay patches share: which entity is the local player.</summary>
internal static class SelfOverlayFilter
{
    /// <summary>Local player entity, or null when no session is attached.</summary>
    internal static EntityUid? LocalPlayer =>
        IoCManager.Resolve<IPlayerManager>().LocalSession?.AttachedEntity;

    /// <summary>
    /// Whether the local player's own overlay should be hidden: the feature is on, the user has not
    /// asked to see their own, and the request is for the local player.
    /// </summary>
    internal static bool ShouldHideOwn(bool featureEnabled, EntityUid uid, EntityUid? localPlayer) =>
        featureEnabled &&
        !RobustaConfig.ShowOwnStatusIcons &&
        localPlayer != null &&
        uid == localPlayer;
}

/// <summary>
/// Skips the health bar the local player would draw on itself while the Health Bars switch is on and
/// Show Own Icons is off. Supports legacy forks with <c>CalcProgress</c>; newer upstream draws inline
/// and is handled by <see cref="SelfHealthBarDrawPatch"/>.
/// </summary>
[HarmonyPatch]
internal static class SelfHealthBarPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => TargetMethods().Any();

    internal static MethodBase? ResolveLegacyTarget() =>
        Reflect.GetMethod(Reflect.FindTypeByName("EntityHealthBarOverlay"), "CalcProgress", ReflectOptions.Any);

    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var method = ResolveLegacyTarget();
        if (method != null)
            yield return method;
    }

    [HarmonyPrefix]
    private static bool Prefix(EntityUid uid, ref (float ratio, bool inCrit)? __result)
    {
        if (!SelfHealthBarDrawPatch.ShouldHideOwnHealthBar(uid))
            return true;

        // A null progress makes the upstream draw loop skip this entity.
        __result = null;
        return false;
    }
}

/// <summary>
/// Fallback for newer upstream builds where <c>EntityHealthBarOverlay.CalcProgress</c> was removed and
/// <c>Draw</c> loops over <c>EntityQueryEnumerator&lt;...&gt;.MoveNext(out var uid, ...)</c> inline.
/// </summary>
[HarmonyPatch]
internal static class SelfHealthBarDrawPatch
{
    [HarmonyPrepare]
    private static bool Prepare() => TargetMethods().Any();

    public static bool ShouldHideOwnHealthBar(EntityUid uid) =>
        SelfOverlayFilter.ShouldHideOwn(RobustaConfig.Esp.Health.Enabled, uid, SelfOverlayFilter.LocalPlayer);

    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        if (SelfHealthBarPatch.ResolveLegacyTarget() != null)
            yield break;

        var method = Reflect.GetMethod(
            Reflect.FindTypeByName("EntityHealthBarOverlay"), "Draw", ReflectOptions.Any);
        if (method == null)
        {
            MarseyLogger.Warn(
                "[Overlays] EntityHealthBarOverlay.Draw/CalcProgress not found; the health bar will draw on the local player.");
            yield break;
        }

        yield return method;
    }

    [HarmonyTranspiler]
    private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
    {
        var codes = new List<CodeInstruction>(instructions);
        var callIndex = codes.FindIndex(IsEntityQueryMoveNextCall);
        if (callIndex == -1 || callIndex + 1 >= codes.Count)
            return codes;

        var moveNext = (MethodInfo)codes[callIndex].operand;
        var queryLoadIndex = callIndex - 1 - moveNext.GetParameters().Length;
        var uidLoadIndex = queryLoadIndex + 1;
        if (queryLoadIndex < 0 || !TryLoadLocalFromAddress(codes[uidLoadIndex], out var loadUid))
            return codes;

        if (!TryFindLoopBodyStart(codes, callIndex, out var bodyIndex))
            return codes;

        var condLabel = codes[queryLoadIndex].labels.Count > 0
            ? codes[queryLoadIndex].labels[0]
            : il.DefineLabel();
        if (!codes[queryLoadIndex].labels.Contains(condLabel))
            codes[queryLoadIndex].labels.Add(condLabel);

        var hideMethod = AccessTools.Method(typeof(SelfHealthBarDrawPatch), nameof(ShouldHideOwnHealthBar));
        var injected = new[]
        {
            loadUid,
            new CodeInstruction(OpCodes.Call, hideMethod),
            new CodeInstruction(OpCodes.Brtrue, condLabel),
        };

        injected[0].labels.AddRange(codes[bodyIndex].labels);
        injected[0].blocks.AddRange(codes[bodyIndex].blocks);
        codes[bodyIndex].labels.Clear();
        codes[bodyIndex].blocks.Clear();
        codes.InsertRange(bodyIndex, injected);
        return codes;
    }

    private static bool IsEntityQueryMoveNextCall(CodeInstruction instruction)
    {
        if ((instruction.opcode != OpCodes.Call && instruction.opcode != OpCodes.Callvirt) ||
            instruction.operand is not MethodInfo method ||
            method.Name != "MoveNext")
            return false;

        var typeName = method.DeclaringType?.Name;
        if (typeName == null ||
            (!typeName.StartsWith("EntityQueryEnumerator", StringComparison.Ordinal) &&
             !typeName.StartsWith("AllEntityQueryEnumerator", StringComparison.Ordinal)))
            return false;

        var parameters = method.GetParameters();
        return parameters.Length >= 1 && parameters[0].ParameterType == typeof(EntityUid).MakeByRefType();
    }

    private static bool TryLoadLocalFromAddress(CodeInstruction loadAddr, out CodeInstruction loadValue)
    {
        if (loadAddr.opcode == OpCodes.Ldloca)
        {
            loadValue = new CodeInstruction(OpCodes.Ldloc, loadAddr.operand);
            return true;
        }

        if (loadAddr.opcode == OpCodes.Ldloca_S)
        {
            loadValue = new CodeInstruction(OpCodes.Ldloc_S, loadAddr.operand);
            return true;
        }

        loadValue = null!;
        return false;
    }

    private static bool TryFindLoopBodyStart(List<CodeInstruction> codes, int callIndex, out int bodyIndex)
    {
        var next = codes[callIndex + 1];
        if ((next.opcode == OpCodes.Brfalse || next.opcode == OpCodes.Brfalse_S) && callIndex + 2 < codes.Count)
        {
            bodyIndex = callIndex + 2;
            return true;
        }

        if ((next.opcode == OpCodes.Brtrue || next.opcode == OpCodes.Brtrue_S) && next.operand is Label bodyLabel)
        {
            bodyIndex = codes.FindIndex(c => c.labels.Contains(bodyLabel));
            return bodyIndex >= 0;
        }

        if (callIndex + 3 < codes.Count &&
            codes[callIndex + 1].IsStloc() &&
            codes[callIndex + 2].IsLdloc() &&
            (codes[callIndex + 3].opcode == OpCodes.Brfalse || codes[callIndex + 3].opcode == OpCodes.Brfalse_S))
        {
            bodyIndex = callIndex + 4;
            return bodyIndex < codes.Count;
        }

        bodyIndex = -1;
        return false;
    }
}

/// <summary>Clears the status icons the local player would draw above its own head.</summary>
/// <remarks>
/// Hooks the aggregation call rather than one of the per-component handlers, which each subscribe to
/// <c>GetStatusIconsEvent</c> separately and run in no guaranteed order.
/// </remarks>
[HarmonyPatch]
internal static class SelfStatusIconPatch
{
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var method = Reflect.GetMethod(
            Reflect.FindTypeByName("StatusIconSystem"),
            "GetStatusIcons",
            [typeof(EntityUid), typeof(MetaDataComponent)],
            ReflectOptions.Any);
        if (method == null)
        {
            MarseyLogger.Warn(
                "[Overlays] StatusIconSystem.GetStatusIcons not found; status icons will draw on the local player.");
            yield break;
        }

        yield return method;
    }

    [HarmonyPostfix]
    private static void Postfix(EntityUid uid, List<StatusIconData> __result)
    {
        if (!ShouldHideOwnIcons(uid, SelfOverlayFilter.LocalPlayer))
            return;

        __result.Clear();
    }

    /// <summary>
    /// Whether this icon request is the local player asking for its own icons, which the toggle hides.
    /// </summary>
    internal static bool ShouldHideOwnIcons(EntityUid uid, EntityUid? localPlayer) =>
        SelfOverlayFilter.ShouldHideOwn(RobustaConfig.Esp.Icons.Enabled, uid, localPlayer);
}

/// <summary>
/// Prepends <see cref="SpriteSystem.TextureRoot"/> to relative RSI paths passed to
/// <see cref="SpriteSystem.GetFrame"/>. Forks such as CMU define job-icon RSIs without a leading
/// <c>/Textures/</c>, which works for <c>Frame0</c> but throws in <c>StatusIconOverlay</c> when
/// <see cref="RobustaJobIconsSystem"/> enables job icons.
/// </summary>
[HarmonyPatch]
internal static class SpriteGetFramePatch
{
    [HarmonyTargetMethods]
    private static IEnumerable<MethodBase> TargetMethods()
    {
        var method = Reflect.GetMethod(
            typeof(SpriteSystem),
            "GetFrame",
            [typeof(SpriteSpecifier), typeof(TimeSpan), typeof(bool)],
            ReflectOptions.Any)
            ?? Reflect.GetMethod(typeof(SpriteSystem), "GetFrame", ReflectOptions.Any);

        if (method == null)
        {
            MarseyLogger.Warn("[Overlays] SpriteSystem.GetFrame not found; relative status-icon RSIs may fail.");
            yield break;
        }

        yield return method;
    }

    [HarmonyPrefix]
    private static void Prefix(ref SpriteSpecifier spriteSpec) =>
        spriteSpec = NormalizeSpriteSpecifier(spriteSpec);

    internal static SpriteSpecifier NormalizeSpriteSpecifier(SpriteSpecifier spriteSpec)
    {
        if (spriteSpec is not SpriteSpecifier.Rsi rsi || rsi.RsiPath.IsRooted)
            return spriteSpec;

        var rooted = rsi.RsiPath.CanonPath.StartsWith("Textures/", StringComparison.OrdinalIgnoreCase)
            ? rsi.RsiPath.ToRootedPath()
            : SpriteSystem.TextureRoot / rsi.RsiPath;
        return new SpriteSpecifier.Rsi(rooted, rsi.RsiState);
    }
}
