using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.UI;

namespace JxTerminal.Stores;

/// <summary>
/// State of the font picker dialog: monospaced fonts by default, optionally every installed font,
/// filtered by a search text.
/// </summary>
public sealed class FontPickerDraft
{
    private readonly IReadOnlyList<string> _monospaceFonts;
    private readonly IReadOnlyList<string> _allFonts;
    private readonly State<string> _searchText = new("");
    private readonly State<bool> _showAllFonts;
    private readonly State<string?> _selectedFont;

    /// <param name="currentFont">Configured font; may be a CSS-style fallback list such as "DejaVu Sans Mono, Consolas, monospace".</param>
    public FontPickerDraft(IReadOnlyList<string> monospaceFonts, IReadOnlyList<string> allFonts, string currentFont)
    {
        _monospaceFonts = monospaceFonts;
        _allFonts = allFonts;

        // Preselect the family that actually renders: the first installed entry of the fallback list.
        var candidates = (currentFont ?? "").Split(',')
            .Select(f => f.Trim().Trim('"', '\''))
            .Where(f => f.Length > 0)
            .ToList();
        var resolved = candidates.FirstOrDefault(c => Contains(allFonts, c) || Contains(monospaceFonts, c))
                       ?? candidates.FirstOrDefault();
        InitialFont = resolved;

        // A proportional current font is only visible in the full list, so open with that list.
        _showAllFonts = new State<bool>(resolved != null && !Contains(monospaceFonts, resolved) && Contains(allFonts, resolved));
        _selectedFont = new State<string?>(resolved);
    }

    /// <summary>The family preselected when the picker opened.</summary>
    public string? InitialFont { get; }

    /// <summary>Whether the user picked a different family than the one preselected.</summary>
    public bool HasChanged => !string.Equals(SelectedFont, InitialFont, StringComparison.OrdinalIgnoreCase);

    private static bool Contains(IReadOnlyList<string> fonts, string font) =>
        fonts.Any(f => f.Equals(font, StringComparison.OrdinalIgnoreCase));

    public string SearchText { get => _searchText.Value; set => _searchText.Value = value ?? ""; }

    public bool ShowAllFonts { get => _showAllFonts.Value; set => _showAllFonts.Value = value; }

    public string? SelectedFont { get => _selectedFont.Value; set => _selectedFont.Value = value; }

    public IReadOnlyList<string> FilteredFonts
    {
        get
        {
            var source = ShowAllFonts ? _allFonts : _monospaceFonts;
            var search = SearchText.Trim();
            return search.Length == 0
                ? source
                : source.Where(f => f.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public bool IsSelected(string font) => string.Equals(SelectedFont, font, StringComparison.OrdinalIgnoreCase);
}
