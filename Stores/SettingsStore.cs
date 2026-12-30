using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Terminal;
using UiColor = AwAUI.Color;

namespace JxTerminal.Stores;

/// <summary>A choice in a settings select: the persisted value and the localization key of its label.</summary>
public sealed record SettingsChoice(string Value, string LabelKey);

/// <summary>An accent color preset: localization key of its name and the hex value.</summary>
public sealed record AccentChoice(string LabelKey, string Hex);

/// <summary>One editable color of a terminal color scheme.</summary>
public sealed record SchemeColorSlot(
    string Label,
    Func<TerminalColorScheme, TermColor> Get,
    Action<TerminalColorScheme, TermColor> Set);

/// <summary>
/// Settings page state. Most options bind straight to the reactive <see cref="TerminalSettings"/>
/// (auto-saved by <see cref="AppStore"/>); this store adds the tab selection, option lists,
/// visual preference application, color scheme management, the font picker and cloud sync.
/// </summary>
public sealed class SettingsStore
{
    public const string GeneralTab = "General";
    public const string TerminalTab = "Terminal";
    public const string AiTab = "Ai";
    public const string ColorSchemeTab = "ColorScheme";
    public const string SyncTab = "Sync";
    public const string AboutTab = "About";

    public static readonly IReadOnlyList<SettingsChoice> Languages =
    [
        new("en-US", "English"),
        new("zh-CN", "Chinese"),
    ];

    public static readonly IReadOnlyList<SettingsChoice> Themes =
    [
        new("Dark", "Dark"),
        new("Light", "Light"),
    ];

    public static readonly IReadOnlyList<AccentChoice> AccentColors =
    [
        new("Blue", "#2563EB"),
        new("Green", "#16A34A"),
        new("Orange", "#F97316"),
        new("Red", "#E11D48"),
        new("Purple", "#7C3AED"),
        new("Cyan", "#0891B2"),
    ];

    public static readonly IReadOnlyList<string> Encodings = ["UTF-8", "GBK", "GB18030", "Big5", "Shift-JIS", "EUC-KR", "Latin-1"];

    public static readonly IReadOnlyList<string> LocalShells = ["Auto", "PowerShell", "Cmd", "Wsl", "Bash"];

    public static readonly IReadOnlyList<SettingsChoice> CursorStyles =
    [
        new("Block", "CursorBlock"),
        new("Bar", "CursorBar"),
        new("Underline", "CursorUnderline"),
    ];

    public static readonly IReadOnlyList<SettingsChoice> FolderTransferModes =
    [
        new(nameof(Models.FolderTransferMode.TarGz), "FolderTransferTar"),
        new(nameof(Models.FolderTransferMode.Zip), "FolderTransferZip"),
        new(nameof(Models.FolderTransferMode.Standard), "FolderTransferStandard"),
    ];

    /// <summary>AI provider presets: (id, display name, endpoint, model).</summary>
    public static readonly IReadOnlyList<(string Id, string Name, string Endpoint, string Model)> AiPresets =
    [
        ("deepseek", "DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat"),
        ("openai", "OpenAI", "https://api.openai.com/v1", "gpt-4o-mini"),
        ("qwen", "通义千问 (Qwen)", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus"),
        ("ollama", "Ollama (Local)", "http://localhost:11434/v1", "qwen2.5-coder"),
    ];

    public static readonly IReadOnlyList<SchemeColorSlot> BaseColorSlots =
    [
        new("Foreground", s => s.Foreground, (s, c) => s.Foreground = c),
        new("Background", s => s.Background, (s, c) => s.Background = c),
        new("SelectionColor", s => s.SelectionBackground, (s, c) => s.SelectionBackground = c),
    ];

    public static readonly IReadOnlyList<SchemeColorSlot> NormalColorSlots =
    [
        new("Black", s => s.Black, (s, c) => s.Black = c),
        new("Red", s => s.Red, (s, c) => s.Red = c),
        new("Green", s => s.Green, (s, c) => s.Green = c),
        new("Yellow", s => s.Yellow, (s, c) => s.Yellow = c),
        new("Blue", s => s.Blue, (s, c) => s.Blue = c),
        new("Magenta", s => s.Magenta, (s, c) => s.Magenta = c),
        new("Cyan", s => s.Cyan, (s, c) => s.Cyan = c),
        new("White", s => s.White, (s, c) => s.White = c),
    ];

    public static readonly IReadOnlyList<SchemeColorSlot> BrightColorSlots =
    [
        new("Br.Black", s => s.BrightBlack, (s, c) => s.BrightBlack = c),
        new("Br.Red", s => s.BrightRed, (s, c) => s.BrightRed = c),
        new("Br.Green", s => s.BrightGreen, (s, c) => s.BrightGreen = c),
        new("Br.Yellow", s => s.BrightYellow, (s, c) => s.BrightYellow = c),
        new("Br.Blue", s => s.BrightBlue, (s, c) => s.BrightBlue = c),
        new("Br.Magenta", s => s.BrightMagenta, (s, c) => s.BrightMagenta = c),
        new("Br.Cyan", s => s.BrightCyan, (s, c) => s.BrightCyan = c),
        new("Br.White", s => s.BrightWhite, (s, c) => s.BrightWhite = c),
    ];

    private readonly Func<TerminalSettings> _settings;
    private readonly Action<TerminalSettings> _applyVisualPreferences;
    private readonly IReadOnlyList<TerminalColorScheme> _presets = TerminalColorSchemes.GetAllPresets();
    private readonly State<string> _tab = new(GeneralTab);
    private readonly State<FontPickerDraft?> _fontPicker = new(null);
    private readonly State<bool> _isLoadingFonts = new(false);

    public SettingsStore(Func<TerminalSettings> settings, Action<TerminalSettings> applyVisualPreferences, SyncStore sync)
    {
        _settings = settings;
        _applyVisualPreferences = applyVisualPreferences;
        Sync = sync;
    }

    public TerminalSettings Settings => _settings();

    public SyncStore Sync { get; }

    public string Tab { get => _tab.Value; set => _tab.Value = value; }

    // ---------------- General ----------------

    public string Language
    {
        get => string.IsNullOrWhiteSpace(Settings.Language) ? LocalizationService.Instance.CultureCode : Settings.Language;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == Settings.Language) return;
            Settings.Language = value;
            _applyVisualPreferences(Settings);
        }
    }

    public string ThemeMode
    {
        get => string.Equals(Settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase) ? "Light" : "Dark";
        set
        {
            if (string.IsNullOrWhiteSpace(value) || value == Settings.ThemeMode) return;
            Settings.ThemeMode = value;
            _applyVisualPreferences(Settings);
        }
    }

    public string AccentColor
    {
        get => string.IsNullOrWhiteSpace(Settings.AccentColor) ? AccentColors[0].Hex : Settings.AccentColor;
        set
        {
            if (string.IsNullOrWhiteSpace(value) || string.Equals(value, Settings.AccentColor, StringComparison.OrdinalIgnoreCase)) return;
            Settings.AccentColor = value;
            _applyVisualPreferences(Settings);
        }
    }

    // ---------------- Terminal ----------------

    /// <summary>Encodings offered in the select, including a custom value already stored in the settings.</summary>
    public IReadOnlyList<string> AvailableEncodings
    {
        get
        {
            var current = RemoteEncoding;
            return Encodings.Contains(current) ? Encodings : [.. Encodings, current];
        }
    }

    public string RemoteEncoding
    {
        get => string.IsNullOrWhiteSpace(Settings.RemoteEncoding) ? "UTF-8" : Settings.RemoteEncoding;
        set { if (!string.IsNullOrWhiteSpace(value)) Settings.RemoteEncoding = value; }
    }

    public string LocalShellKind
    {
        get => LocalShells.Contains(Settings.LocalShellKind) ? Settings.LocalShellKind : LocalShells[0];
        set { if (!string.IsNullOrWhiteSpace(value)) Settings.LocalShellKind = value; }
    }

    public string CursorStyle
    {
        get => CursorStyles.Any(c => c.Value == Settings.CursorStyle) ? Settings.CursorStyle : CursorStyles[0].Value;
        set { if (!string.IsNullOrWhiteSpace(value)) Settings.CursorStyle = value; }
    }

    public string FolderTransferMode
    {
        get => Settings.FolderTransferMode.ToString();
        set
        {
            if (Enum.TryParse<FolderTransferMode>(value, out var mode)) Settings.FolderTransferMode = mode;
        }
    }

    /// <summary>Configured font, including any CSS-style fallback families.</summary>
    public string FontDisplayName => string.Join(", ", Settings.FontFamily.Split(',')
        .Select(f => f.Trim().Trim('"', '\''))
        .Where(f => f.Length > 0));

    public bool IsLoadingFonts => _isLoadingFonts.Value;

    /// <summary>Open font picker; null when the dialog is closed.</summary>
    public FontPickerDraft? FontPicker => _fontPicker.Value;

    /// <summary>Enumerates system fonts off the UI thread, then opens the picker.</summary>
    public async Task OpenFontPickerAsync()
    {
        if (_isLoadingFonts.Peek() || _fontPicker.Peek() != null) return;
        _isLoadingFonts.Value = true;
        try
        {
            var (monospace, all) = await Task.Run(() => (FontHelper.GetMonospaceFonts(), FontHelper.GetAllFonts()));
            _fontPicker.Value = new FontPickerDraft(monospace, all, Settings.FontFamily);
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Loading system fonts failed: {ex.Message}");
        }
        finally
        {
            _isLoadingFonts.Value = false;
        }
    }

    public void ConfirmFontPicker()
    {
        if (_fontPicker.Peek() is not { } picker) return;
        // Confirming the preselected family keeps the configured fallback list intact.
        if (picker.HasChanged)
        {
            var font = picker.SelectedFont;
            Settings.FontFamily = string.IsNullOrWhiteSpace(font) ? TerminalSettings.DefaultFontFamily : font;
        }
        _fontPicker.Value = null;
    }

    public void CancelFontPicker() => _fontPicker.Value = null;

    /// <summary>Warms the font catalog in the background so the picker opens instantly.</summary>
    public void PrefetchFonts() => _ = Task.Run(() =>
    {
        try { FontHelper.GetAllFonts(); }
        catch (Exception ex) { AppLog.Warn($"Font enumeration failed: {ex.Message}"); }
    });

    // ---------------- AI ----------------

    public void ApplyAiPreset(string id)
    {
        foreach (var preset in AiPresets)
        {
            if (!string.Equals(preset.Id, id, StringComparison.OrdinalIgnoreCase)) continue;
            Settings.AiEndpoint = preset.Endpoint;
            Settings.AiModel = preset.Model;
            return;
        }
    }

    // ---------------- Color schemes ----------------

    /// <summary>Built-in presets followed by the user's custom schemes.</summary>
    public IReadOnlyList<TerminalColorScheme> AvailableSchemes
    {
        get
        {
            var settings = Settings;
            var list = new List<TerminalColorScheme>(_presets);
            foreach (var custom in settings.CustomColorSchemes)
            {
                custom.IsBuiltIn = false;
                if (!list.Any(s => s.Name == custom.Name)) list.Add(custom);
            }

            var active = settings.ColorScheme;
            if (!active.IsBuiltIn && !list.Any(s => s.Name == active.Name)) list.Add(active);
            return list;
        }
    }

    public TerminalColorScheme ActiveScheme => Settings.ColorScheme;

    /// <summary>Built-in schemes are read-only; duplicate one to edit its colors.</summary>
    public bool IsSchemeEditable => !Settings.ColorScheme.IsBuiltIn;

    public void SelectScheme(string name)
    {
        if (name == Settings.ColorSchemeName) return;
        var scheme = AvailableSchemes.FirstOrDefault(s => s.Name == name);
        if (scheme != null) Settings.ApplyScheme(scheme);
    }

    /// <summary>Copies the active scheme into a new, editable custom scheme and activates it.</summary>
    public void DuplicateScheme()
    {
        var settings = Settings;
        var source = settings.ColorScheme;
        var clone = (TerminalColorScheme)source.Clone();
        clone.IsBuiltIn = false;

        var existing = AvailableSchemes.Select(s => s.Name).ToHashSet(StringComparer.Ordinal);
        var baseName = source.Name + " (Custom)";
        var name = baseName;
        for (var suffix = 1; existing.Contains(name); suffix++)
        {
            name = $"{baseName} {suffix}";
        }
        clone.Name = name;

        settings.CustomColorSchemes = [.. settings.CustomColorSchemes, clone];
        settings.ApplyScheme(clone);
    }

    /// <summary>Removes the active custom scheme and falls back to the first built-in preset.</summary>
    public void DeleteScheme()
    {
        var settings = Settings;
        var current = settings.ColorScheme;
        if (current.IsBuiltIn) return;

        settings.CustomColorSchemes = settings.CustomColorSchemes.Where(s => s.Name != current.Name).ToList();
        settings.ApplyScheme(_presets[0]);
    }

    public void SetSchemeColor(SchemeColorSlot slot, UiColor color)
    {
        var scheme = Settings.ColorScheme;
        if (scheme.IsBuiltIn) return;
        slot.Set(scheme, ToTermColor(color));
    }

    public static UiColor ToUiColor(TermColor color) => UiColor.FromRgba(color.R, color.G, color.B, color.A);

    public static TermColor ToTermColor(UiColor color) => TermColor.FromArgb(
        ToByte(color.A), ToByte(color.R), ToByte(color.G), ToByte(color.B));

    private static byte ToByte(float component) => (byte)Math.Clamp((int)MathF.Round(component * 255f), 0, 255);

    // ---------------- About ----------------

    public static string AppVersion
    {
        get
        {
            var v = typeof(SettingsStore).Assembly.GetName().Version;
            return v != null ? $"{v.Major}.{v.Minor}" : "0.1";
        }
    }

    public static string AppDataDirectory => PathConfig.AppDataRoot;

    public static void OpenDataFolder()
    {
        try
        {
            var dir = PathConfig.AppDataRoot;
            if (System.IO.Directory.Exists(dir))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = dir,
                    UseShellExecute = true,
                });
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to open data folder: {ex.Message}");
        }
    }
}
