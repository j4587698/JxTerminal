using System.Collections.Generic;
using System.Linq;
using JxTerminal.Models;
using JxTerminal.Services.Dialog;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using UiColor = AwAUI.Color;

namespace JxTerminal.Tests;

[TestClass]
public class SettingsStoreTests
{
    private sealed class NoDialogs : IDialogService
    {
        public void CloseDialog() { }
        public void ShowMessage(string title, string message) { }
        public System.Threading.Tasks.Task<bool> ShowConfirmAsync(string title, string message, string? confirmText = null, bool danger = false) => System.Threading.Tasks.Task.FromResult(false);
        public System.Threading.Tasks.Task<string?> ShowInputAsync(string title, string message, bool isPassword = false, string? defaultValue = null) => System.Threading.Tasks.Task.FromResult<string?>(null);
        public System.Threading.Tasks.Task<string?> ShowPasswordAsync(string title, string message) => System.Threading.Tasks.Task.FromResult<string?>(null);
    }

    private static (SettingsStore Store, TerminalSettings Settings, List<TerminalSettings> Applied) Create()
    {
        var settings = new TerminalSettings();
        var applied = new List<TerminalSettings>();
        var store = new SettingsStore(() => settings, applied.Add, new SyncStore(new NoDialogs()));
        return (store, settings, applied);
    }

    [TestMethod]
    public void DuplicateScheme_CreatesUniqueEditableCopy_AndActivatesIt()
    {
        var (store, settings, _) = Create();
        store.SelectScheme("Dracula");
        Assert.IsFalse(store.IsSchemeEditable);

        store.DuplicateScheme();
        store.SelectScheme("Dracula");
        store.DuplicateScheme();

        Assert.AreEqual("Dracula (Custom) 1", settings.ColorScheme.Name);
        Assert.IsTrue(store.IsSchemeEditable);
        CollectionAssert.AreEqual(
            new[] { "Dracula (Custom)", "Dracula (Custom) 1" },
            settings.CustomColorSchemes.Select(s => s.Name).ToArray());
        Assert.IsTrue(store.AvailableSchemes.Any(s => s.Name == "Dracula (Custom) 1"));
    }

    [TestMethod]
    public void SetSchemeColor_EditsCustomSchemeOnly()
    {
        var (store, settings, _) = Create();
        var red = SettingsStore.NormalColorSlots.Single(s => s.Label == "Red");
        var builtInRed = settings.ColorScheme.Red;

        store.SetSchemeColor(red, UiColor.Parse("#123456"));
        Assert.AreEqual(builtInRed, settings.ColorScheme.Red, "Built-in schemes are read-only");

        store.DuplicateScheme();
        var changes = new List<string>();
        settings.Changed += changes.Add;
        store.SetSchemeColor(red, UiColor.Parse("#123456"));

        Assert.AreEqual(TermColor.FromRgb(0x12, 0x34, 0x56), settings.ColorScheme.Red);
        Assert.AreEqual(TermColor.FromRgb(0x12, 0x34, 0x56), settings.CustomColorSchemes.Single().Red);
        CollectionAssert.Contains(changes, nameof(TerminalSettings.ColorScheme));
    }

    [TestMethod]
    public void DeleteScheme_RemovesCustomScheme_AndFallsBackToBuiltIn()
    {
        var (store, settings, _) = Create();
        store.DuplicateScheme();
        var customName = settings.ColorScheme.Name;

        store.DeleteScheme();

        Assert.IsTrue(settings.ColorScheme.IsBuiltIn);
        Assert.AreEqual(0, settings.CustomColorSchemes.Count);
        Assert.IsFalse(store.AvailableSchemes.Any(s => s.Name == customName));

        // Built-in schemes cannot be deleted.
        var active = settings.ColorSchemeName;
        store.DeleteScheme();
        Assert.AreEqual(active, settings.ColorSchemeName);
    }

    [TestMethod]
    public void VisualPreferences_AreAppliedWhenChanged()
    {
        var (store, settings, applied) = Create();

        store.ThemeMode = "Light";
        store.AccentColor = "#16A34A";
        store.AccentColor = "#16a34a"; // same color, different case: no re-apply

        Assert.AreEqual("Light", settings.ThemeMode);
        Assert.AreEqual("#16A34A", settings.AccentColor);
        Assert.AreEqual(2, applied.Count);
    }

    [TestMethod]
    public void ApplyAiPreset_SetsEndpointAndModel()
    {
        var (store, settings, _) = Create();

        store.ApplyAiPreset("deepseek");

        Assert.AreEqual("https://api.deepseek.com/v1", settings.AiEndpoint);
        Assert.AreEqual("deepseek-chat", settings.AiModel);
    }

    [TestMethod]
    public void ColorConversion_RoundTripsThroughArcColor()
    {
        var color = TermColor.FromArgb(77, 255, 128, 1);
        Assert.AreEqual(color, SettingsStore.ToTermColor(SettingsStore.ToUiColor(color)));
    }
}
