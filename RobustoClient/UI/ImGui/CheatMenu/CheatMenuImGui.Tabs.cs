using System.Numerics;
using Hexa.NET.ImGui;
using static Hexa.NET.ImGui.ImGui;
using RobustoClient.ImGui;
using RobustoClient.ImGui.Theme;
using RobustoClient.Systems.AutoPickup;
using RobustoClient.Systems.ESP;

namespace RobustoClient.UI.ImGui;

public sealed partial class CheatMenuImGui
{
    private static float RowHeight() => RobustaImGuiScale.CardButton;
    private const string InstantStoreTooltip = "Instant store upon pickup?";
    private const string IgnoreLockedTooltip = "Ignore the Locked restriction for this category?";

    private sealed record PickupCategoryRow(
        PickupCategory Category,
        string Label,
        string? Tooltip,
        string InstantId,
        string IgnoreLockedId,
        string MaxId)
    {
        public PickupCategoryRow(PickupCategory category, string label, string? tooltip)
            : this(category, label, tooltip, $"##instant_{label}", $"##ignorelocked_{label}", $"##max_{label}")
        { }
    }

    // The labels are unique because RobustaImGuiWidgets.ToggleSwitch keys its animation on them.
    private static readonly PickupCategoryRow[] PickupCategoryRows =
    [
        new(PickupCategory.Guns, "Guns", "Ranked by the damage of their base ammo."),
        new(PickupCategory.Melee, "Melee", "Only weapons at or above Minimum Melee."),
        new(PickupCategory.Ammo, "Ammo", "Only ammunition a gun you already carry can load. The max is per gun."),
        new(PickupCategory.Syndicate, "Syndicate Items", "Syndicate gear outside the gun and melee categories."),
        new(PickupCategory.Handcuffs, "Handcuffs", null),
        new(PickupCategory.Flash, "Flash", null),
        new(PickupCategory.Baton, "Baton", null),
        new(PickupCategory.Disabler, "Disabler", null)
    ];

    private void DrawCombatTab() => DrawCardStack(
    [
        new WidgetCard("##CombatMelee", "MELEE", () =>
        {
            Toggle("Melee Aimbot", ref RobustaConfig.MeleeAimbotEnabled);
            Toggle("Triggerbot", ref RobustaConfig.MeleeTriggerbotEnabled);
        }),

        new WidgetCard("##CombatRanged", "RANGED", () =>
        {
            Toggle("Ranged Aimbot", ref RobustaConfig.RangedAimbotEnabled);
            Toggle("No Recoil", ref RobustaConfig.NoRecoilEnabled);
            Toggle("Throw Aimbot", ref RobustaConfig.ThrowAimbotEnabled);
            Toggle("Slip Throw", ref RobustaConfig.SlipThrowEnabled, "Tries to auto place slip items in front of people");
            Toggle("Aim Prediction", ref RobustaConfig.UsePrediction);
            Toggle("No Combat Lock", ref RobustaConfig.NoCombatLock, "Allows to target outside combat mode");
            Toggle("Line of Sight", ref RobustaConfig.AimLineOfSight);
            Toggle("Fire When Blocked", ref RobustaConfig.AimFireWhenBlocked, "Allows firing even if something is in the way.");
        }),

        new WidgetCard("##CombatOptions", "OPTIONS", () =>
        {
            Slider("Aim FOV", "##AimFov", ref RobustaConfig.AimFovPixels, 10f, 500f, "%.0f px", 5f);
            Slider("Lock Distance", "##LockDist", ref RobustaConfig.MaxLockDistance, 1f, 40f, "%.1f m");
            Slider("Max Lead", "##MaxLead", ref RobustaConfig.MaxAimLeadSeconds, 0f, 1f, "%.2f s", 0.05f);
            Slider("Slip Lead", "##SlipMinLead", ref RobustaConfig.SlipThrowMinLead, 0f, 3f, "%.2f m", 0.1f);

            RobustaImGuiWidgets.MutedText("Ping Compensation");
            DrawPingCompensationSelector();
        })
    ]);

    private void DrawVisualsTab() => DrawCardStack(
    [
        new WidgetCard("##VisualsOverlays", "OVERLAYS", () =>
        {
            Toggle("Fullbright", ref RobustaConfig.FullbrightEnabled);
            Toggle("FOV Disable", ref RobustaConfig.FOVDisable);

            if (RobustaImGuiWidgets.ToggleSwitch(
                    "Disable Visual Overlays",
                    ref RobustaConfig.DisableVisualOverlays,
                    "Hides upstream vision effects: flash, blindness, etc."))
            {
                MarkConfigDirty();
            }

            Spacing();

            // Both are upstream HUD overlays, so they live here rather than under ESP: they draw for
            // every valid entity, not only the ones ESP matches.
            bool health = RobustaConfig.Esp.Health.Enabled;
            if (RobustaImGuiWidgets.ToggleSwitch("Health Bars", ref health))
            {
                RobustaConfig.Esp.Health.Enabled = health;
                MarkConfigDirty();
                CheatMenuActions.SetHealthOverlay(health);
            }

            bool icons = RobustaConfig.Esp.Icons.Enabled;
            if (RobustaImGuiWidgets.ToggleSwitch("Job Icons", ref icons))
            {
                RobustaConfig.Esp.Icons.Enabled = icons;
                MarkConfigDirty();
                CheatMenuActions.SetJobIconsOverlay(icons);
            }

            // Applies to both overlays above, so it sits under them.
            if (RobustaImGuiWidgets.ToggleSwitch(
                    "Show Own Icons",
                    ref RobustaConfig.ShowOwnStatusIcons,
                    "Draws your own health bar and job icons above your head."))
            {
                MarkConfigDirty();
            }

            if (RobustaImGuiWidgets.ToggleSwitch(
                    "Quick Feedback",
                    ref RobustaConfig.QuickFeedbackEnabled,
                    "Shows transient HUD indicators when features are toggled."))
            {
                if (RobustaConfig.QuickFeedbackEnabled)
                    QuickFeedback.Toggle("Quick Feedback", true);
                else
                    QuickFeedback.Clear();

                MarkConfigDirty();
            }
        }),

        new WidgetCard("##VisualsEsp", "ESP", DrawEspCard),

        new WidgetCard("##VisualsRoleColors", "COMMAND", DrawRoleColorsCard),

        new WidgetCard("##VisualsAntagonists", "ANTAGONISTS", DrawAntagonistColorsCard)
    ]);

    /// <summary>One color row per ESP feature. The overlays toggles live in the OVERLAYS card.</summary>
    private void DrawEspCard()
    {
        // Global switch: only hides the overlays, so the per-feature values below survive it.
        bool global = RobustaConfig.EspOverlayEnabled;
        if (RobustaImGuiWidgets.ToggleSwitch("ESP Overlay", ref global))
        {
            RobustaConfig.EspOverlayEnabled = global;
            MarkConfigDirty();
        }

        Spacing();

        EspColorRow("Players", EspFeature.Players, "#FFFFFF");
        EspColorRow("Mobs", EspFeature.Mobs, "#C8C8C8");
        EspColorRow("Held Items", EspFeature.HeldItems, "#FFA500");
        EspColorRow("Syndicate", EspFeature.Syndicate, "#FF0000");
        EspColorRow("Contraband", EspFeature.Contraband, "#FFA500");
    }

    /// <summary>
    /// Antagonist blip colors. They live here rather than in THEMES because they are a gameplay
    /// readout: the radar and the ESP tag both paint from these, so they belong beside the ESP and
    /// command colors. Same row widget as COMMAND, so both cards read alike.
    /// </summary>
    private void DrawAntagonistColorsCard()
    {
        var colors = RobustaImGuiTheme.Current.Colors;

        foreach (var (_, tokens) in ThemeColorTokens.VisualsSections)
        {
            foreach (var token in tokens)
            {
                if (!ThemeColorTokens.TryGetProperty(token, out var prop))
                    continue;

                // Palette properties are structs on the live palette, so read, edit and write back.
                var value = (Vector4)prop.GetValue(colors)!;
                string hex = ThemeHex.Format(value);
                var fallback = value;

                if (!RobustaImGuiWidgets.ColorRow(ThemeColorTokens.LabelFor(token), token, ref hex, fallback))
                    continue;

                if (!ThemeHex.TryParse(hex, out var edited))
                    continue;

                prop.SetValue(colors, edited);

                // Same contract as the theme editor: mutate the live palette, then re-apply so any
                // ImGuiCol slot picks the change up on the next frame.
                RobustaImGuiTheme.ApplyPalette(RobustaImGuiTheme.Current);
            }
        }
    }

    /// <summary>
    /// Color row for one ESP feature, bound to the persisted override. The config members are
    /// properties, so edit locals and copy back on change.
    /// </summary>
    private void EspColorRow(string label, EspFeature feature, string fallbackHex)
    {
        var config = RobustaConfig.Esp.For(feature);
        if (config == null)
            return;

        ThemeHex.TryParse(fallbackHex, out var fallback);

        bool enabled = config.Enabled;
        string color = config.Color;

        if (!RobustaImGuiWidgets.ToggleColorRow(label, ref enabled, ref color, fallback))
            return;

        config.Enabled = enabled;
        config.Color = color;
        MarkConfigDirty();
    }

    /// <summary>
    /// Per-role blip colors for the command heads, so the radar distinguishes a captain from a
    /// research director. An unset entry keeps the role's own default.
    /// </summary>
    private void DrawRoleColorsCard()
    {
        foreach (var (key, label, defaultHex) in RobustaConfig.EspSettings.CommandRoles)
        {
            ThemeHex.TryParse(defaultHex, out var fallback);

            // Dictionary entries cannot be passed by ref, so edit a local and copy back on change.
            string color = RobustaConfig.Esp.RoleColors.TryGetValue(key, out var stored) &&
                           !string.IsNullOrWhiteSpace(stored)
                ? stored
                : defaultHex;

            if (!RobustaImGuiWidgets.ColorRow(label, key, ref color, fallback))
                continue;

            RobustaConfig.Esp.RoleColors[key] = color;
            MarkConfigDirty();
        }
    }

    private void DrawUtilityTab() => DrawCardStack(
    [
        new WidgetCard("##UtilityMove", "MOVEMENT", () =>
        {
            bool antiSlip = RobustaConfig.AntiSlipEnabled;
            if (RobustaImGuiWidgets.ToggleSwitch("No Slip", ref antiSlip))
            {
                CheatMenuActions.SetAntiSlip(antiSlip);
                MarkConfigDirty();
            }

            Toggle("Auto Spin", ref RobustaConfig.SpinBotEnabled);
            Slider("Spin Speed", "##SpinSpeed", ref RobustaConfig.SpinBotDegreesPerSecond, 90f, 3600f, "%.0f deg/s", 10f);
        }),

        new WidgetCard("##UtilityWindows", "WINDOWS", DrawWindowButtons),

        new WidgetCard("##UtilityAutoPickup", "AUTO PICKUP", DrawAutoPickupCard),

        new WidgetCard("##UtilityAutomation", "BLUEPRINTS", DrawBlueprintPicker)
    ]);
    private void DrawAutoPickupCard()
    {
        var settings = RobustaConfig.AutoPickup;

        bool enabled = settings.Enabled;
        if (RobustaImGuiWidgets.ToggleSwitch("Auto Pickup", ref enabled, "Grabs qualifying items the moment they are in reach."))
        {
            settings.Enabled = enabled;
            MarkConfigDirty();
        }

        bool priority = settings.Priority;
        if (RobustaImGuiWidgets.ToggleSwitch("Priority", ref priority,
                "Swaps what is in the hands for a better item. Tries the backpack, then the belt, then the pockets, then drops it."))
        {
            settings.Priority = priority;
            MarkConfigDirty();
        }

        bool locked = settings.Locked;
        if (RobustaImGuiWidgets.ToggleSwitch("Locked", ref locked,
                "Only the last locked player's items qualify, with a 5 second leniency after released."))
        {
            settings.Locked = locked;
            MarkConfigDirty();
        }

        bool heldItem = settings.HeldItem;
        if (RobustaImGuiWidgets.ToggleSwitch("Held Item", ref heldItem,
                "Re-grabs an item you just dropped."))
        {
            settings.HeldItem = heldItem;
            MarkConfigDirty();
        }

        bool heldItemPriority = settings.HeldItemPriority;
        if (RobustaImGuiWidgets.ToggleSwitch("Held Item Priority", ref heldItemPriority,
                "Prefers your dropped item over anything else, ignoring Priority."))
        {
            settings.HeldItemPriority = heldItemPriority;
            MarkConfigDirty();
        }

        Spacing();

        float minimumMelee = settings.MinimumMelee;
        if (RobustaImGuiWidgets.SliderRow("Minimum Melee", "##AutoPickupMinMelee", ref minimumMelee, 0f, 60f, "%.0f dmg", 1f))
        {
            settings.MinimumMelee = minimumMelee;
            MarkConfigDirty();
        }

        float interval = settings.PickupInterval;
        if (RobustaImGuiWidgets.SliderRow("Pickup Interval", "##AutoPickupInterval", ref interval, 0.15f, 2f, "%.2f s", 0.05f))
        {
            settings.PickupInterval = interval;
            MarkConfigDirty();
        }

        float noise = settings.IntervalNoise;
        if (RobustaImGuiWidgets.SliderRow("Interval Random Noise", "##AutoPickupNoise", ref noise, 0f, 1f, "%.2f s", 0.05f))
        {
            settings.IntervalNoise = noise;
            MarkConfigDirty();
        }

        float firstPickup = settings.FirstPickupDelay;
        if (RobustaImGuiWidgets.SliderRow("First Pickup", "##AutoPickupFirst", ref firstPickup, 0f, 5f, "%.2f s", 0.05f))
        {
            settings.FirstPickupDelay = firstPickup;
            MarkConfigDirty();
        }

        Spacing();

        if (!CollapsingHeader("ITEM CATEGORIES##AutoPickupCategories"))
            return;

        bool alwaysEquipBest = settings.AlwaysEquipBest;
        if (RobustaImGuiWidgets.ToggleSwitch("Always Equip Best", ref alwaysEquipBest,
                "At a category's max, swaps the weakest carried item for a better one instead of storing it."))
        {
            settings.AlwaysEquipBest = alwaysEquipBest;
            MarkConfigDirty();
        }

        bool ammoPriority = settings.AmmoPriority;
        if (RobustaImGuiWidgets.ToggleSwitch("Ammo Priority", ref ammoPriority,
                "Only swaps to a better gun when enough ammo for it is in reach or carried. Also collects that ammo."))
        {
            settings.AmmoPriority = ammoPriority;
            MarkConfigDirty();
        }

        if (settings.AmmoPriority)
        {
            // Whole magazines only
            float minMagazines = settings.MinMagazines;
            if (RobustaImGuiWidgets.SliderRow("Min Magazines", "##AutoPickupMinMags", ref minMagazines, 0f, 6f, "%.0f", 1f))
            {
                settings.MinMagazines = (int)minMagazines;
                MarkConfigDirty();
            }
        }

        Spacing();

        // The trailing controls are laid out here, so the toggle's hit box has to reserve their width.
        float lineHeight = GetTextLineHeight();
        float numberWidth = lineHeight * 3f;
        float spacing = RobustaImGuiTheme.Metrics.ItemInnerSpacingX;
        float trailingWidth = lineHeight * 2f + numberWidth + spacing * 3f;

        foreach (var row in PickupCategoryRows)
        {
            var entry = settings.For(row.Category);
            bool categoryEnabled = entry.Enabled;
            bool store = entry.InstantStore;
            bool ignore = entry.IgnoreLocked;
            int cap = entry.Max;

            bool changed = RobustaImGuiWidgets.ToggleSwitch(
                row.Label,
                ref categoryEnabled,
                row.Tooltip,
                trailingWidth: trailingWidth);

            SameLine(0f, spacing);
            changed |= RobustaImGuiWidgets.SmallCheckbox(row.InstantId, ref store, InstantStoreTooltip);

            SameLine(0f, spacing);
            changed |= RobustaImGuiWidgets.SmallCheckbox(row.IgnoreLockedId, ref ignore, IgnoreLockedTooltip);

            SameLine(0f, spacing);
            SetNextItemWidth(numberWidth);

            // A max of zero reads as inf.
            int before = cap;
            DragInt(row.MaxId, ref cap, 0.1f, 0, 99, cap == 0 ? "inf" : "%d");
            cap = Math.Clamp(cap, 0, 99);
            changed |= cap != before;

            if (!changed)
                continue;

            entry.Enabled = categoryEnabled;
            entry.InstantStore = store;
            entry.IgnoreLocked = ignore;
            entry.Max = cap;
            MarkConfigDirty();
        }

        RobustaImGuiWidgets.MutedTextWrapped("0 = unlimited, ammo is per each equipped weapon.");
    }

    /// <summary>
    /// Dropdown of saved blueprints. Selecting one starts placement, nothing is built. The list is read
    /// live each frame, so a blueprint saved this session appears without a refresh control.
    /// </summary>
    private void DrawBlueprintPicker()
    {
        var manager = CheatMenuActions.BlueprintManager;
        if (manager == null)
        {
            RobustaImGuiWidgets.MutedText("Blueprint manager unavailable.");
            return;
        }

        var blueprints = manager.Blueprints;
        if (blueprints.Count == 0)
        {
            RobustaImGuiWidgets.MutedText("No saved blueprints.");
            return;
        }

        const string preview = "Select a saved build...";

        if (!BeginCombo("##BlueprintPicker", preview))
            return;

        foreach (var blueprint in blueprints)
        {
            string entry = $"{blueprint.Name} ({blueprint.Width}x{blueprint.Height}, {blueprint.Items.Count} items)";
            if (!Selectable(entry))
                continue;

            CheatMenuActions.PlaceBlueprint(blueprint);
            CloseCurrentPopup();
            IsOpen = false;
        }

        EndCombo();
    }

    private static void DrawWindowButtons()
    {
        if (RobustaImGuiWidgets.AccentButton(
                "Tactical Radar", new Vector2(-1f, RowHeight()), RobustaImGuiManager.Radar.IsOpen))
        {
            CheatMenuActions.ToggleRadar();
        }

        if (RobustaImGuiWidgets.AccentButton(
                "AutoChem Bot", new Vector2(-1f, RowHeight()), RobustaImGuiManager.AutoChem.IsOpen))
        {
            CheatMenuActions.ToggleAutoChem();
        }

        if (RobustaImGuiWidgets.AccentButton("Station Map", new Vector2(-1f, RowHeight())))
            RobustaMapOpener.Show();
    }

    private void DrawPingCompensationSelector()
    {
        float width = (GetContentRegionAvail().X - RobustaImGuiTheme.Metrics.ItemInnerSpacingX * 4f) / 4f;
        var size = new Vector2(width, RowHeight());

        for (int i = 0; i < PingModes.Length; i++)
        {
            if (i > 0)
                SameLine();

            var (label, mode) = PingModes[i];
            if (!RobustaImGuiWidgets.AccentButton(label, size, RobustaConfig.CurrentPingMode == mode))
                continue;

            RobustaConfig.CurrentPingMode = mode;
            MarkConfigDirty();
        }
    }

    private static readonly (string Label, RobustaConfig.PingMode Mode)[] PingModes =
    [
        ("Local", RobustaConfig.PingMode.Local),
        ("Stable", RobustaConfig.PingMode.Stable),
        ("Laggy", RobustaConfig.PingMode.Laggy),
        ("Auto", RobustaConfig.PingMode.Auto)
    ];

}
