using System.Numerics;

namespace RobustoClient.ImGui.Theme;

/// <summary>
/// Parses <c>#RRGGBB</c> and <c>#RRGGBBAA</c> into an ImGui color vector.
/// ImGui consumes sRGB components directly, so no gamma conversion happens here.
/// </summary>
public static class ThemeHex
{
    /// <summary>Parses a hex color. Returns false rather than throwing on malformed input.</summary>
    public static bool TryParse(string? text, out Vector4 color)
    {
        if (!TryParseBytes(text, allowShort: false, out var r, out var g, out var b, out var a))
        {
            color = Vector4.One;
            return false;
        }

        color = new Vector4(r / 255f, g / 255f, b / 255f, a / 255f);
        return true;
    }

    /// <summary>
    /// Parses <c>#RGB</c>, <c>#RGBA</c>, <c>#RRGGBB</c>, or <c>#RRGGBBAA</c> into an engine <see cref="Color"/>
    /// without calling <c>Color.TryFromHex</c>, whose signature changed from <c>string</c> to
    /// <c>ReadOnlySpan&lt;char&gt;</c> across RobustToolbox versions.
    /// </summary>
    public static bool TryParseColor(string? text, out Color color)
    {
        if (!TryParseBytes(text, allowShort: true, out var r, out var g, out var b, out var a))
        {
            color = default;
            return false;
        }

        color = new Color(r, g, b, a);
        return true;
    }

    private static bool TryParseBytes(
        string? text,
        bool allowShort,
        out byte r,
        out byte g,
        out byte b,
        out byte a)
    {
        r = g = b = 0;
        a = 255;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var clean = text.AsSpan().Trim();
        if (clean.Length > 0 && clean[0] == '#')
            clean = clean[1..];

        var validLength = clean.Length is 6 or 8 || (allowShort && clean.Length is 3 or 4);
        if (!validLength)
            return false;

        foreach (var c in clean)
        {
            if (!Uri.IsHexDigit(c))
                return false;
        }

        if (clean.Length is 3 or 4)
        {
            r = Dup(clean[0]);
            g = Dup(clean[1]);
            b = Dup(clean[2]);
            if (clean.Length == 4)
                a = Dup(clean[3]);
            return true;
        }

        r = Pair(clean[..2]);
        g = Pair(clean[2..4]);
        b = Pair(clean[4..6]);
        if (clean.Length == 8)
            a = Pair(clean[6..8]);
        return true;
    }

    /// <summary>Formats a color as <c>#RRGGBB</c>, or <c>#RRGGBBAA</c> when it is not fully opaque.</summary>
    public static string Format(Vector4 color)
    {
        byte ToByte(float v) => (byte)Math.Clamp(MathF.Round(v * 255f), 0f, 255f);

        var rgb = $"#{ToByte(color.X):X2}{ToByte(color.Y):X2}{ToByte(color.Z):X2}";
        return ToByte(color.W) == 255 ? rgb : rgb + $"{ToByte(color.W):X2}";
    }

    private static byte Dup(char c)
    {
        var nibble = HexValue(c);
        return (byte)((nibble << 4) | nibble);
    }

    private static byte Pair(ReadOnlySpan<char> s) => (byte)((HexValue(s[0]) << 4) | HexValue(s[1]));

    private static int HexValue(char c) => c switch
    {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => 0
    };
}
