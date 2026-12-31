using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AwA.Arc.Terminal;

namespace JxTerminal.Services.Terminal;

/// <summary>A plain-text URL found on one terminal row; columns are inclusive grid cells.</summary>
public readonly record struct TerminalUrlMatch(string Url, int StartColumn, int EndColumn);

/// <summary>
/// Mouse and clipboard helpers around the Arc terminal grid that the view itself doesn't provide:
/// plain-URL detection, dropped-path pasting and font zooming.
/// </summary>
public static class TerminalInteraction
{
    /// <summary>The Arc terminal view renders font sizes in this range only.</summary>
    public const double MinFontSize = 8;
    public const double MaxFontSize = 48;

    private static readonly Regex UrlRegex = new(@"(?:https?|ftp|ssh)://[^\s\x00]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly HashSet<string> OpenableSchemes = new(StringComparer.OrdinalIgnoreCase)
    {
        "http", "https", "ftp", "ssh", "mailto",
    };

    /// <summary>
    /// Plain text of a row plus, for every char, the grid column it came from (wide glyphs occupy two
    /// columns but one or two chars; their spacer cells produce no text).
    /// </summary>
    public static string RowText(RowSnapshot row, out int[] columns)
    {
        var text = new StringBuilder(row.Cells.Length);
        var cols = new List<int>(row.Cells.Length);
        for (int c = 0; c < row.Cells.Length; c++)
        {
            if (TCell.Width(row.Cells[c]) == CellWidth.SpacerTail) continue;
            var glyph = row.TextAt(c) ?? " ";
            foreach (var ch in glyph)
            {
                text.Append(ch);
                cols.Add(c);
            }
        }

        columns = cols.ToArray();
        return text.ToString();
    }

    /// <summary>Last grid column covered by the char at <paramref name="index"/> (wide glyphs span two).</summary>
    public static int EndColumn(RowSnapshot row, int[] columns, int index)
    {
        int col = columns[index];
        return TCell.Width(row.Cells[col]) == CellWidth.Wide ? Math.Min(col + 1, row.Cells.Length - 1) : col;
    }

    /// <summary>Finds the plain-text URL under <paramref name="column"/> of a row.</summary>
    public static TerminalUrlMatch? FindUrlAt(RowSnapshot row, int column)
    {
        var text = RowText(row, out var columns);
        foreach (Match m in UrlRegex.Matches(text))
        {
            int length = TrimUrlLength(text, m.Index, m.Length);
            if (length <= 0) continue;
            int start = columns[m.Index];
            int end = EndColumn(row, columns, m.Index + length - 1);
            if (column >= start && column <= end)
            {
                return new TerminalUrlMatch(text.Substring(m.Index, length), start, end);
            }
        }

        return null;
    }

    /// <summary>Drops sentence punctuation and unbalanced closing brackets that follow a URL in prose.</summary>
    private static int TrimUrlLength(string text, int start, int length)
    {
        while (length > 0)
        {
            char last = text[start + length - 1];
            if (".,;:!?'\"".IndexOf(last) >= 0)
            {
                length--;
                continue;
            }

            char open = last switch { ')' => '(', ']' => '[', '}' => '{', '>' => '<', _ => '\0' };
            if (open != '\0' && Count(text, start, length, open) < Count(text, start, length, last))
            {
                length--;
                continue;
            }

            break;
        }

        return length;
    }

    private static int Count(string text, int start, int length, char ch)
    {
        int n = 0;
        for (int i = start; i < start + length; i++)
        {
            if (text[i] == ch) n++;
        }

        return n;
    }

    public static bool IsOpenableUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri) && OpenableSchemes.Contains(uri.Scheme);

    /// <summary>Opens a web/ssh/mail link with the system handler; anything else (file://, custom schemes) is ignored.</summary>
    public static void OpenUrl(string? url)
    {
        if (!IsOpenableUrl(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url!) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to open link {url}: {ex.Message}");
        }
    }

    /// <summary>Paths dropped onto the terminal, quoted and space separated like classic terminals paste them.</summary>
    public static string FormatDroppedPaths(IEnumerable<string?> paths) =>
        string.Join(" ", paths.Where(p => !string.IsNullOrEmpty(p)).Select(p => $"\"{p}\""));

    /// <summary>Font size after a zoom step, kept inside the range the terminal view can render.</summary>
    public static double ZoomFontSize(double current, int steps) =>
        Math.Clamp(Math.Round(current) + steps, MinFontSize, MaxFontSize);
}
