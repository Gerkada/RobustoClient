using System;
using System.Collections.Generic;
using System.Numerics;
using Hexa.NET.ImGui;
using static Hexa.NET.ImGui.ImGui;
using RobustoClient.ImGui;

namespace RobustoClient.UI.ImGui;

/// <summary>
/// A transparent, click-through strip on the left edge that shows short-lived status messages.
/// </summary>
public static class QuickFeedback
{
    private const float FadeIn = 0.25f;
    private const float FadeOut = 0.5f;
    private const float DefaultLifetime = 3f;
    private const int MaxLines = 10;
    private const float LeftGapScale = 0.01f;
    private const ImGuiWindowFlags WindowFlags =
        ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoMove |
        ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse |
        ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoInputs |
        ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav |
        ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoBackground |
        ImGuiWindowFlags.NoDocking;

    private sealed class Entry
    {
        public string Text = "";
        public Vector4 Color;
        public float Lifetime;
        public float Elapsed;
    }

    private static readonly List<Entry> Entries = new();

    // The frame loop skips rendering entirely when false.
    public static bool HasContent => RobustaConfig.QuickFeedbackEnabled && Entries.Count > 0;

    public static void CreateText(string text, Vector4 color, float time = DefaultLifetime)
    {
        if (!RobustaConfig.QuickFeedbackEnabled || string.IsNullOrEmpty(text))
            return;

        Entries.Add(new Entry
        {
            Text = text,
            Color = color,
            Lifetime = MathF.Max(0.1f, time)
        });

        EnforceCap();
    }

    public static void Toggle(string label, bool enabled) =>
        CreateText($"{label} {(enabled ? "enabled" : "disabled")}", enabled ? Success : Danger);

    private static Vector4 Success => RobustaImGuiTheme.Colors.Success;

    private static Vector4 Danger => RobustaImGuiTheme.Colors.Danger;

    private static void EnforceCap()
    {
        while (Entries.Count > MaxLines)
            Entries.RemoveAt(0);
    }
    internal static float FadeAlpha(float elapsed, float lifetime, float fadeIn, float fadeOut)
    {
        if (lifetime <= 0f)
            return 0f;

        // A lifetime too short to hold both ramps scales them down rather than clipping the curve.
        float total = fadeIn + fadeOut;
        if (total > lifetime)
        {
            float scale = lifetime / total;
            fadeIn *= scale;
            fadeOut *= scale;
        }

        if (fadeIn > 0f && elapsed < fadeIn)
            return Math.Clamp(elapsed / fadeIn, 0f, 1f);

        float fadeStart = lifetime - fadeOut;
        if (fadeOut > 0f && elapsed > fadeStart)
            return Math.Clamp((lifetime - elapsed) / fadeOut, 0f, 1f);

        return 1f;
    }

    // Called once per visible frame.
    private static void Tick(float deltaTime)
    {
        for (int i = Entries.Count - 1; i >= 0; i--)
        {
            var entry = Entries[i];
            entry.Elapsed += deltaTime;
            if (entry.Elapsed >= entry.Lifetime)
                Entries.RemoveAt(i);
        }
    }

    // Only called while HasContent is true.
    public static void Draw()
    {
        var io = GetIO();
        float deltaTime = MathF.Max(io.DeltaTime, 1e-4f);
        Tick(deltaTime);

        if (Entries.Count == 0)
            return;

        float lineHeight = GetTextLineHeightWithSpacing();
        float width = io.DisplaySize.X * 0.25f;
        float height = lineHeight * MaxLines;

        // Flush to the left edge, vertically centred so the strip grows both ways from the middle.
        SetNextWindowPos(
            new Vector2(io.DisplaySize.X * LeftGapScale, (io.DisplaySize.Y - height) * 0.5f),
            ImGuiCond.Always
        );

        SetNextWindowSize(new Vector2(width, height), ImGuiCond.Always);

        PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);

        if (!Begin("##QuickFeedback", WindowFlags))
        {
            End();
            PopStyleVar();
            return;
        }

        var drawList = GetWindowDrawList();
        var origin = GetCursorScreenPos();
        float offset = MathF.Max(1f, GetTextLineHeight() * 0.06f);

        for (int i = 0; i < Entries.Count; i++)
        {
            var entry = Entries[i];
            float alpha = FadeAlpha(entry.Elapsed, entry.Lifetime, FadeIn, FadeOut);
            if (alpha <= 0.001f)
                continue;

            var position = new Vector2(origin.X, origin.Y + i * lineHeight);
            RobustaImGuiWidgets.AddOutlinedText(drawList, position, entry.Text, entry.Color, alpha, offset);
        }

        End();
        PopStyleVar();
    }

    // Used when the feature is turned off and by the tests.
    internal static void Clear() => Entries.Clear();

    internal static int Count => Entries.Count;

    internal static string TextAt(int index) => Entries[index].Text;
}
