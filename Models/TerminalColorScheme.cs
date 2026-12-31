using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace JxTerminal.Models;

/// <summary>
/// Represents a terminal color scheme with ANSI 16 colors, foreground, background, cursor, and selection colors.
/// </summary>
public class TerminalColorScheme : ReactiveModel, ICloneable
{
    private string _name = "Custom";
    public string Name
    {
        get { Track(); return _name; }
        set => Set(ref _name, value);
    }

    /// <summary>
    /// Whether this is a built-in preset (read-only) or user-defined.
    /// </summary>
    private bool _isBuiltIn;
    [JsonIgnore] public bool IsBuiltIn { get { Track(); return _isBuiltIn; } set => Set(ref _isBuiltIn, value); }

    // Foreground & Background
    private TermColor _foreground = TermColor.FromRgb(229, 229, 229);
    [JsonIgnore] public TermColor Foreground { get { Track(); return _foreground; } set => Set(ref _foreground, value); }

    private TermColor _background = TermColor.FromRgb(30, 30, 30);
    [JsonIgnore] public TermColor Background { get { Track(); return _background; } set => Set(ref _background, value); }

    // Selection highlight color (with alpha)
    private TermColor _selectionBackground = TermColor.FromArgb(77, 255, 255, 255);
    [JsonIgnore] public TermColor SelectionBackground { get { Track(); return _selectionBackground; } set => Set(ref _selectionBackground, value); }

    // ANSI 16 colors (0-7 normal, 8-15 bright)
    private TermColor _black = TermColor.FromRgb(0, 0, 0);
    [JsonIgnore] public TermColor Black { get { Track(); return _black; } set => Set(ref _black, value); }
    private TermColor _red = TermColor.FromRgb(205, 0, 0);
    [JsonIgnore] public TermColor Red { get { Track(); return _red; } set => Set(ref _red, value); }
    private TermColor _green = TermColor.FromRgb(0, 205, 0);
    [JsonIgnore] public TermColor Green { get { Track(); return _green; } set => Set(ref _green, value); }
    private TermColor _yellow = TermColor.FromRgb(205, 205, 0);
    [JsonIgnore] public TermColor Yellow { get { Track(); return _yellow; } set => Set(ref _yellow, value); }
    private TermColor _blue = TermColor.FromRgb(0, 0, 238);
    [JsonIgnore] public TermColor Blue { get { Track(); return _blue; } set => Set(ref _blue, value); }
    private TermColor _magenta = TermColor.FromRgb(205, 0, 205);
    [JsonIgnore] public TermColor Magenta { get { Track(); return _magenta; } set => Set(ref _magenta, value); }
    private TermColor _cyan = TermColor.FromRgb(0, 205, 205);
    [JsonIgnore] public TermColor Cyan { get { Track(); return _cyan; } set => Set(ref _cyan, value); }
    private TermColor _white = TermColor.FromRgb(229, 229, 229);
    [JsonIgnore] public TermColor White { get { Track(); return _white; } set => Set(ref _white, value); }
    
    private TermColor _brightBlack = TermColor.FromRgb(127, 127, 127);
    [JsonIgnore] public TermColor BrightBlack { get { Track(); return _brightBlack; } set => Set(ref _brightBlack, value); }
    private TermColor _brightRed = TermColor.FromRgb(255, 0, 0);
    [JsonIgnore] public TermColor BrightRed { get { Track(); return _brightRed; } set => Set(ref _brightRed, value); }
    private TermColor _brightGreen = TermColor.FromRgb(0, 255, 0);
    [JsonIgnore] public TermColor BrightGreen { get { Track(); return _brightGreen; } set => Set(ref _brightGreen, value); }
    private TermColor _brightYellow = TermColor.FromRgb(255, 255, 0);
    [JsonIgnore] public TermColor BrightYellow { get { Track(); return _brightYellow; } set => Set(ref _brightYellow, value); }
    private TermColor _brightBlue = TermColor.FromRgb(92, 92, 255);
    [JsonIgnore] public TermColor BrightBlue { get { Track(); return _brightBlue; } set => Set(ref _brightBlue, value); }
    private TermColor _brightMagenta = TermColor.FromRgb(255, 0, 255);
    [JsonIgnore] public TermColor BrightMagenta { get { Track(); return _brightMagenta; } set => Set(ref _brightMagenta, value); }
    private TermColor _brightCyan = TermColor.FromRgb(0, 255, 255);
    [JsonIgnore] public TermColor BrightCyan { get { Track(); return _brightCyan; } set => Set(ref _brightCyan, value); }
    private TermColor _brightWhite = TermColor.FromRgb(255, 255, 255);
    [JsonIgnore] public TermColor BrightWhite { get { Track(); return _brightWhite; } set => Set(ref _brightWhite, value); }

    // JSON serialization via hex strings
    public string ForegroundHex { get => Foreground.ToString(); set { if (TermColor.TryParse(value, out var c)) Foreground = c; } }
    public string BackgroundHex { get => Background.ToString(); set { if (TermColor.TryParse(value, out var c)) Background = c; } }
    public string SelectionBackgroundHex { get => SelectionBackground.ToString(); set { if (TermColor.TryParse(value, out var c)) SelectionBackground = c; } }
    
    public string BlackHex { get => Black.ToString(); set { if (TermColor.TryParse(value, out var c)) Black = c; } }
    public string RedHex { get => Red.ToString(); set { if (TermColor.TryParse(value, out var c)) Red = c; } }
    public string GreenHex { get => Green.ToString(); set { if (TermColor.TryParse(value, out var c)) Green = c; } }
    public string YellowHex { get => Yellow.ToString(); set { if (TermColor.TryParse(value, out var c)) Yellow = c; } }
    public string BlueHex { get => Blue.ToString(); set { if (TermColor.TryParse(value, out var c)) Blue = c; } }
    public string MagentaHex { get => Magenta.ToString(); set { if (TermColor.TryParse(value, out var c)) Magenta = c; } }
    public string CyanHex { get => Cyan.ToString(); set { if (TermColor.TryParse(value, out var c)) Cyan = c; } }
    public string WhiteHex { get => White.ToString(); set { if (TermColor.TryParse(value, out var c)) White = c; } }
    
    public string BrightBlackHex { get => BrightBlack.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightBlack = c; } }
    public string BrightRedHex { get => BrightRed.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightRed = c; } }
    public string BrightGreenHex { get => BrightGreen.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightGreen = c; } }
    public string BrightYellowHex { get => BrightYellow.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightYellow = c; } }
    public string BrightBlueHex { get => BrightBlue.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightBlue = c; } }
    public string BrightMagentaHex { get => BrightMagenta.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightMagenta = c; } }
    public string BrightCyanHex { get => BrightCyan.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightCyan = c; } }
    public string BrightWhiteHex { get => BrightWhite.ToString(); set { if (TermColor.TryParse(value, out var c)) BrightWhite = c; } }

    /// <summary>
    /// Builds the ANSI 256-color palette based on the current 16 color settings.
    /// Colors 0-15 come from the scheme, 16-231 are the 6x6x6 color cube, 232-255 are grayscale.
    /// </summary>
    public TermColor[] BuildAnsiPalette()
    {
        var palette = new TermColor[256];

        // Standard 16 colors from scheme
        palette[0] = Black;
        palette[1] = Red;
        palette[2] = Green;
        palette[3] = Yellow;
        palette[4] = Blue;
        palette[5] = Magenta;
        palette[6] = Cyan;
        palette[7] = White;
        palette[8] = BrightBlack;
        palette[9] = BrightRed;
        palette[10] = BrightGreen;
        palette[11] = BrightYellow;
        palette[12] = BrightBlue;
        palette[13] = BrightMagenta;
        palette[14] = BrightCyan;
        palette[15] = BrightWhite;

        // 216 color cube (16-231): 6x6x6 cube
        for (int r = 0; r < 6; r++)
        {
            for (int g = 0; g < 6; g++)
            {
                for (int b = 0; b < 6; b++)
                {
                    int index = 16 + (36 * r) + (6 * g) + b;
                    byte rv = (byte)(r == 0 ? 0 : 55 + r * 40);
                    byte gv = (byte)(g == 0 ? 0 : 55 + g * 40);
                    byte bv = (byte)(b == 0 ? 0 : 55 + b * 40);
                    palette[index] = TermColor.FromRgb(rv, gv, bv);
                }
            }
        }

        // Grayscale (232-255): 24 shades
        for (int i = 0; i < 24; i++)
        {
            byte v = (byte)(8 + i * 10);
            palette[232 + i] = TermColor.FromRgb(v, v, v);
        }

        return palette;
    }

    /// <summary>
    /// Gets the ANSI 16 color at the specified index (0-15).
    /// </summary>
    public TermColor GetAnsiColor(int index) => index switch
    {
        0 => Black, 1 => Red, 2 => Green, 3 => Yellow,
        4 => Blue, 5 => Magenta, 6 => Cyan, 7 => White,
        8 => BrightBlack, 9 => BrightRed, 10 => BrightGreen, 11 => BrightYellow,
        12 => BrightBlue, 13 => BrightMagenta, 14 => BrightCyan, 15 => BrightWhite,
        _ => throw new ArgumentOutOfRangeException(nameof(index), "Index must be 0-15")
    };

    /// <summary>
    /// Sets the ANSI 16 color at the specified index (0-15).
    /// </summary>
    public void SetAnsiColor(int index, TermColor color)
    {
        switch (index)
        {
            case 0: Black = color; break;
            case 1: Red = color; break;
            case 2: Green = color; break;
            case 3: Yellow = color; break;
            case 4: Blue = color; break;
            case 5: Magenta = color; break;
            case 6: Cyan = color; break;
            case 7: White = color; break;
            case 8: BrightBlack = color; break;
            case 9: BrightRed = color; break;
            case 10: BrightGreen = color; break;
            case 11: BrightYellow = color; break;
            case 12: BrightBlue = color; break;
            case 13: BrightMagenta = color; break;
            case 14: BrightCyan = color; break;
            case 15: BrightWhite = color; break;
        }
    }

    /// <summary>
    /// Names for the ANSI 16 colors.
    /// </summary>
    public static readonly string[] AnsiColorNames =
    {
        "Black", "Red", "Green", "Yellow", "Blue", "Magenta", "Cyan", "White",
        "Bright Black", "Bright Red", "Bright Green", "Bright Yellow", 
        "Bright Blue", "Bright Magenta", "Bright Cyan", "Bright White"
    };

    public object Clone()
    {
        return new TerminalColorScheme
        {
            Name = Name,
            IsBuiltIn = false, // clones are always user-defined
            Foreground = Foreground,
            Background = Background,
            SelectionBackground = SelectionBackground,
            Black = Black, Red = Red, Green = Green, Yellow = Yellow,
            Blue = Blue, Magenta = Magenta, Cyan = Cyan, White = White,
            BrightBlack = BrightBlack, BrightRed = BrightRed, BrightGreen = BrightGreen, BrightYellow = BrightYellow,
            BrightBlue = BrightBlue, BrightMagenta = BrightMagenta, BrightCyan = BrightCyan, BrightWhite = BrightWhite,
        };
    }

    /// <summary>
    /// Copy all color values from another scheme into this one.
    /// </summary>
    public void CopyFrom(TerminalColorScheme other)
    {
        Foreground = other.Foreground;
        Background = other.Background;
        SelectionBackground = other.SelectionBackground;
        Black = other.Black; Red = other.Red; Green = other.Green; Yellow = other.Yellow;
        Blue = other.Blue; Magenta = other.Magenta; Cyan = other.Cyan; White = other.White;
        BrightBlack = other.BrightBlack; BrightRed = other.BrightRed; BrightGreen = other.BrightGreen; BrightYellow = other.BrightYellow;
        BrightBlue = other.BrightBlue; BrightMagenta = other.BrightMagenta; BrightCyan = other.BrightCyan; BrightWhite = other.BrightWhite;
    }

    public override string ToString() => Name;
}

/// <summary>
/// Provides built-in terminal color scheme presets.
/// </summary>
public static class TerminalColorSchemes
{
    public static TerminalColorScheme Default => new()
    {
        Name = "Default",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(229, 229, 229),
        Background = TermColor.FromRgb(30, 30, 30),
        SelectionBackground = TermColor.FromArgb(77, 255, 255, 255),
        Black = TermColor.FromRgb(0, 0, 0), Red = TermColor.FromRgb(205, 0, 0),
        Green = TermColor.FromRgb(0, 205, 0), Yellow = TermColor.FromRgb(205, 205, 0),
        Blue = TermColor.FromRgb(0, 0, 238), Magenta = TermColor.FromRgb(205, 0, 205),
        Cyan = TermColor.FromRgb(0, 205, 205), White = TermColor.FromRgb(229, 229, 229),
        BrightBlack = TermColor.FromRgb(127, 127, 127), BrightRed = TermColor.FromRgb(255, 0, 0),
        BrightGreen = TermColor.FromRgb(0, 255, 0), BrightYellow = TermColor.FromRgb(255, 255, 0),
        BrightBlue = TermColor.FromRgb(92, 92, 255), BrightMagenta = TermColor.FromRgb(255, 0, 255),
        BrightCyan = TermColor.FromRgb(0, 255, 255), BrightWhite = TermColor.FromRgb(255, 255, 255),
    };

    public static TerminalColorScheme Dracula => new()
    {
        Name = "Dracula",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(248, 248, 242),
        Background = TermColor.FromRgb(40, 42, 54),
        SelectionBackground = TermColor.FromArgb(77, 68, 71, 90),
        Black = TermColor.FromRgb(33, 34, 44), Red = TermColor.FromRgb(255, 85, 85),
        Green = TermColor.FromRgb(80, 250, 123), Yellow = TermColor.FromRgb(241, 250, 140),
        Blue = TermColor.FromRgb(98, 114, 164), Magenta = TermColor.FromRgb(255, 121, 198),
        Cyan = TermColor.FromRgb(139, 233, 253), White = TermColor.FromRgb(248, 248, 242),
        BrightBlack = TermColor.FromRgb(98, 114, 164), BrightRed = TermColor.FromRgb(255, 110, 103),
        BrightGreen = TermColor.FromRgb(90, 247, 142), BrightYellow = TermColor.FromRgb(244, 249, 157),
        BrightBlue = TermColor.FromRgb(115, 128, 175), BrightMagenta = TermColor.FromRgb(255, 146, 208),
        BrightCyan = TermColor.FromRgb(154, 237, 254), BrightWhite = TermColor.FromRgb(255, 255, 255),
    };

    public static TerminalColorScheme SolarizedDark => new()
    {
        Name = "Solarized Dark",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(131, 148, 150),
        Background = TermColor.FromRgb(0, 43, 54),
        SelectionBackground = TermColor.FromArgb(77, 7, 54, 66),
        Black = TermColor.FromRgb(7, 54, 66), Red = TermColor.FromRgb(220, 50, 47),
        Green = TermColor.FromRgb(133, 153, 0), Yellow = TermColor.FromRgb(181, 137, 0),
        Blue = TermColor.FromRgb(38, 139, 210), Magenta = TermColor.FromRgb(211, 54, 130),
        Cyan = TermColor.FromRgb(42, 161, 152), White = TermColor.FromRgb(238, 232, 213),
        BrightBlack = TermColor.FromRgb(0, 43, 54), BrightRed = TermColor.FromRgb(203, 75, 22),
        BrightGreen = TermColor.FromRgb(88, 110, 117), BrightYellow = TermColor.FromRgb(101, 123, 131),
        BrightBlue = TermColor.FromRgb(131, 148, 150), BrightMagenta = TermColor.FromRgb(108, 113, 196),
        BrightCyan = TermColor.FromRgb(147, 161, 161), BrightWhite = TermColor.FromRgb(253, 246, 227),
    };

    public static TerminalColorScheme SolarizedLight => new()
    {
        Name = "Solarized Light",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(101, 123, 131),
        Background = TermColor.FromRgb(253, 246, 227),
        SelectionBackground = TermColor.FromArgb(77, 238, 232, 213),
        Black = TermColor.FromRgb(7, 54, 66), Red = TermColor.FromRgb(220, 50, 47),
        Green = TermColor.FromRgb(133, 153, 0), Yellow = TermColor.FromRgb(181, 137, 0),
        Blue = TermColor.FromRgb(38, 139, 210), Magenta = TermColor.FromRgb(211, 54, 130),
        Cyan = TermColor.FromRgb(42, 161, 152), White = TermColor.FromRgb(238, 232, 213),
        BrightBlack = TermColor.FromRgb(0, 43, 54), BrightRed = TermColor.FromRgb(203, 75, 22),
        BrightGreen = TermColor.FromRgb(88, 110, 117), BrightYellow = TermColor.FromRgb(101, 123, 131),
        BrightBlue = TermColor.FromRgb(131, 148, 150), BrightMagenta = TermColor.FromRgb(108, 113, 196),
        BrightCyan = TermColor.FromRgb(147, 161, 161), BrightWhite = TermColor.FromRgb(253, 246, 227),
    };

    public static TerminalColorScheme Monokai => new()
    {
        Name = "Monokai",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(248, 248, 242),
        Background = TermColor.FromRgb(39, 40, 34),
        SelectionBackground = TermColor.FromArgb(77, 73, 72, 62),
        Black = TermColor.FromRgb(39, 40, 34), Red = TermColor.FromRgb(249, 38, 114),
        Green = TermColor.FromRgb(166, 226, 46), Yellow = TermColor.FromRgb(244, 191, 117),
        Blue = TermColor.FromRgb(102, 217, 239), Magenta = TermColor.FromRgb(174, 129, 255),
        Cyan = TermColor.FromRgb(161, 239, 228), White = TermColor.FromRgb(248, 248, 242),
        BrightBlack = TermColor.FromRgb(117, 113, 94), BrightRed = TermColor.FromRgb(249, 38, 114),
        BrightGreen = TermColor.FromRgb(166, 226, 46), BrightYellow = TermColor.FromRgb(244, 191, 117),
        BrightBlue = TermColor.FromRgb(102, 217, 239), BrightMagenta = TermColor.FromRgb(174, 129, 255),
        BrightCyan = TermColor.FromRgb(161, 239, 228), BrightWhite = TermColor.FromRgb(249, 248, 245),
    };

    public static TerminalColorScheme OneDark => new()
    {
        Name = "One Dark",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(171, 178, 191),
        Background = TermColor.FromRgb(40, 44, 52),
        SelectionBackground = TermColor.FromArgb(77, 62, 68, 81),
        Black = TermColor.FromRgb(40, 44, 52), Red = TermColor.FromRgb(224, 108, 117),
        Green = TermColor.FromRgb(152, 195, 121), Yellow = TermColor.FromRgb(229, 192, 123),
        Blue = TermColor.FromRgb(97, 175, 239), Magenta = TermColor.FromRgb(198, 120, 221),
        Cyan = TermColor.FromRgb(86, 182, 194), White = TermColor.FromRgb(171, 178, 191),
        BrightBlack = TermColor.FromRgb(92, 99, 112), BrightRed = TermColor.FromRgb(190, 80, 70),
        BrightGreen = TermColor.FromRgb(152, 195, 121), BrightYellow = TermColor.FromRgb(209, 154, 102),
        BrightBlue = TermColor.FromRgb(97, 175, 239), BrightMagenta = TermColor.FromRgb(198, 120, 221),
        BrightCyan = TermColor.FromRgb(86, 182, 194), BrightWhite = TermColor.FromRgb(255, 255, 255),
    };

    public static TerminalColorScheme Nord => new()
    {
        Name = "Nord",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(216, 222, 233),
        Background = TermColor.FromRgb(46, 52, 64),
        SelectionBackground = TermColor.FromArgb(77, 67, 76, 94),
        Black = TermColor.FromRgb(59, 66, 82), Red = TermColor.FromRgb(191, 97, 106),
        Green = TermColor.FromRgb(163, 190, 140), Yellow = TermColor.FromRgb(235, 203, 139),
        Blue = TermColor.FromRgb(129, 161, 193), Magenta = TermColor.FromRgb(180, 142, 173),
        Cyan = TermColor.FromRgb(136, 192, 208), White = TermColor.FromRgb(229, 233, 240),
        BrightBlack = TermColor.FromRgb(76, 86, 106), BrightRed = TermColor.FromRgb(191, 97, 106),
        BrightGreen = TermColor.FromRgb(163, 190, 140), BrightYellow = TermColor.FromRgb(235, 203, 139),
        BrightBlue = TermColor.FromRgb(129, 161, 193), BrightMagenta = TermColor.FromRgb(180, 142, 173),
        BrightCyan = TermColor.FromRgb(143, 188, 187), BrightWhite = TermColor.FromRgb(236, 239, 244),
    };

    public static TerminalColorScheme GruvboxDark => new()
    {
        Name = "Gruvbox Dark",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(235, 219, 178),
        Background = TermColor.FromRgb(40, 40, 40),
        SelectionBackground = TermColor.FromArgb(77, 80, 73, 69),
        Black = TermColor.FromRgb(40, 40, 40), Red = TermColor.FromRgb(204, 36, 29),
        Green = TermColor.FromRgb(152, 151, 26), Yellow = TermColor.FromRgb(215, 153, 33),
        Blue = TermColor.FromRgb(69, 133, 136), Magenta = TermColor.FromRgb(177, 98, 134),
        Cyan = TermColor.FromRgb(104, 157, 106), White = TermColor.FromRgb(168, 153, 132),
        BrightBlack = TermColor.FromRgb(146, 131, 116), BrightRed = TermColor.FromRgb(251, 73, 52),
        BrightGreen = TermColor.FromRgb(184, 187, 38), BrightYellow = TermColor.FromRgb(250, 189, 47),
        BrightBlue = TermColor.FromRgb(131, 165, 152), BrightMagenta = TermColor.FromRgb(211, 134, 155),
        BrightCyan = TermColor.FromRgb(142, 192, 124), BrightWhite = TermColor.FromRgb(235, 219, 178),
    };

    public static TerminalColorScheme TokyoNight => new()
    {
        Name = "Tokyo Night",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(169, 177, 214),
        Background = TermColor.FromRgb(26, 27, 38),
        SelectionBackground = TermColor.FromArgb(77, 51, 59, 91),
        Black = TermColor.FromRgb(21, 22, 30), Red = TermColor.FromRgb(247, 118, 142),
        Green = TermColor.FromRgb(158, 206, 106), Yellow = TermColor.FromRgb(224, 175, 104),
        Blue = TermColor.FromRgb(122, 162, 247), Magenta = TermColor.FromRgb(187, 154, 247),
        Cyan = TermColor.FromRgb(125, 207, 255), White = TermColor.FromRgb(169, 177, 214),
        BrightBlack = TermColor.FromRgb(65, 72, 104), BrightRed = TermColor.FromRgb(247, 118, 142),
        BrightGreen = TermColor.FromRgb(158, 206, 106), BrightYellow = TermColor.FromRgb(224, 175, 104),
        BrightBlue = TermColor.FromRgb(122, 162, 247), BrightMagenta = TermColor.FromRgb(187, 154, 247),
        BrightCyan = TermColor.FromRgb(125, 207, 255), BrightWhite = TermColor.FromRgb(200, 211, 245),
    };

    public static TerminalColorScheme CatppuccinMocha => new()
    {
        Name = "Catppuccin Mocha",
        IsBuiltIn = true,
        Foreground = TermColor.FromRgb(205, 214, 244),
        Background = TermColor.FromRgb(30, 30, 46),
        SelectionBackground = TermColor.FromArgb(77, 88, 91, 112),
        Black = TermColor.FromRgb(69, 71, 90), Red = TermColor.FromRgb(243, 139, 168),
        Green = TermColor.FromRgb(166, 227, 161), Yellow = TermColor.FromRgb(249, 226, 175),
        Blue = TermColor.FromRgb(137, 180, 250), Magenta = TermColor.FromRgb(245, 194, 231),
        Cyan = TermColor.FromRgb(148, 226, 213), White = TermColor.FromRgb(186, 194, 222),
        BrightBlack = TermColor.FromRgb(88, 91, 112), BrightRed = TermColor.FromRgb(243, 139, 168),
        BrightGreen = TermColor.FromRgb(166, 227, 161), BrightYellow = TermColor.FromRgb(249, 226, 175),
        BrightBlue = TermColor.FromRgb(137, 180, 250), BrightMagenta = TermColor.FromRgb(245, 194, 231),
        BrightCyan = TermColor.FromRgb(148, 226, 213), BrightWhite = TermColor.FromRgb(205, 214, 244),
    };

    /// <summary>
    /// Gets all built-in presets.
    /// </summary>
    public static List<TerminalColorScheme> GetAllPresets() => new()
    {
        Default, Dracula, SolarizedDark, SolarizedLight, Monokai, 
        OneDark, Nord, GruvboxDark, TokyoNight, CatppuccinMocha
    };
}
