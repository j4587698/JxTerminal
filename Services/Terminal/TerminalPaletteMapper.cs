using System;
using AwA.Arc.Terminal;
using JxTerminal.Models;

namespace JxTerminal.Services.Terminal;

/// <summary>Converts a <see cref="TerminalColorScheme"/> into the AwA.Arc terminal renderer palette.</summary>
public static class TerminalPaletteMapper
{
    public static TerminalPalette ToPalette(TerminalColorScheme scheme)
    {
        var ansi = scheme.BuildAnsiPalette();
        var colors = new TerminalRgb[ansi.Length];
        for (int i = 0; i < ansi.Length; i++)
        {
            colors[i] = ToRgb(ansi[i]);
        }

        var background = scheme.Background;
        return new TerminalPalette
        {
            Foreground = ToRgb(scheme.Foreground),
            Background = ToRgb(background),
            Cursor = ToRgb(scheme.Foreground),
            // The renderer paints the selection opaque, so pre-blend translucent scheme colors.
            SelectionBackground = ToRgb(Blend(scheme.SelectionBackground, background)),
            Colors = colors,
        };
    }

    public static TerminalRgb ToRgb(TermColor color) => new(color.R, color.G, color.B);

    // The application theme and terminal scheme are independent. Check the composited color,
    // not the opaque theme token, against the actual terminal background.
    public static TerminalRgb ScrollbarThumb(TerminalRgb background, TermColor themeThumb)
    {
        var thumb = TerminalColorMath.Mix(background, ToRgb(themeThumb), themeThumb.A / 255.0);
        return TerminalColorMath.EnsureContrast(thumb, background, 3.0);
    }

    private static TermColor Blend(TermColor top, TermColor bottom)
    {
        if (top.A == 255) return top;
        double a = top.A / 255.0;
        byte Mix(byte t, byte b) => (byte)Math.Round(t * a + b * (1 - a));
        return TermColor.FromRgb(Mix(top.R, bottom.R), Mix(top.G, bottom.G), Mix(top.B, bottom.B));
    }
}
