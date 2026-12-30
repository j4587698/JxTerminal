using System.Collections.Generic;
using System.Linq;
using JxTerminal.Models;
using JxTerminal.Services.Terminal;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
public class FontHelperTests
{
    [TestMethod]
    public void IsMonospace_ReturnsTrue_ForKnownMonospaceFonts()
    {
        Assert.IsTrue(FontHelper.IsMonospace("Consolas"));
        Assert.IsTrue(FontHelper.IsMonospace("Cascadia Code"));
        Assert.IsTrue(FontHelper.IsMonospace("Cascadia Mono"));
        Assert.IsTrue(FontHelper.IsMonospace("JetBrains Mono"));
        Assert.IsTrue(FontHelper.IsMonospace("Courier New"));
        Assert.IsTrue(FontHelper.IsMonospace("Fira Code"));
        Assert.IsTrue(FontHelper.IsMonospace("Lucida Console"));
        Assert.IsTrue(FontHelper.IsMonospace("Sarasa Mono SC"));
        Assert.IsTrue(FontHelper.IsMonospace("Maple Mono"));
    }

    [TestMethod]
    public void IsMonospace_ReturnsTrue_ForFallbackStringsContainingMonospace()
    {
        Assert.IsTrue(FontHelper.IsMonospace("DejaVu Sans Mono, Liberation Mono, Consolas, monospace"));
        Assert.IsTrue(FontHelper.IsMonospace("CustomFont, monospace"));
    }

    [TestMethod]
    public void IsMonospace_ReturnsFalse_ForProportionalFonts()
    {
        Assert.IsFalse(FontHelper.IsMonospace("Arial"));
        Assert.IsFalse(FontHelper.IsMonospace("Times New Roman"));
        Assert.IsFalse(FontHelper.IsMonospace("Segoe UI"));
        Assert.IsFalse(FontHelper.IsMonospace("Calibri"));
        Assert.IsFalse(FontHelper.IsMonospace("Comic Sans MS"));
        Assert.IsFalse(FontHelper.IsMonospace("Georgia"));
        Assert.IsFalse(FontHelper.IsMonospace("Verdana"));
        Assert.IsFalse(FontHelper.IsMonospace("宋体"));
        Assert.IsFalse(FontHelper.IsMonospace("仿宋"));
        Assert.IsFalse(FontHelper.IsMonospace("楷体"));
        Assert.IsFalse(FontHelper.IsMonospace("黑体"));
        Assert.IsFalse(FontHelper.IsMonospace("微软雅黑"));
        Assert.IsFalse(FontHelper.IsMonospace("新宋体"));
        Assert.IsFalse(FontHelper.IsMonospace("幼圆"));
        Assert.IsFalse(FontHelper.IsMonospace("隶书"));
        Assert.IsFalse(FontHelper.IsMonospace("NSimSun"));
        Assert.IsFalse(FontHelper.IsMonospace("YouYuan"));
        Assert.IsFalse(FontHelper.IsMonospace("LiSu"));
    }

    [TestMethod]
    public void IsMonospace_ReturnsFalse_ForEmptyOrNull()
    {
        Assert.IsFalse(FontHelper.IsMonospace(""));
        Assert.IsFalse(FontHelper.IsMonospace("   "));
        Assert.IsFalse(FontHelper.IsMonospace((string)null!));
    }

    [TestMethod]
    public void GetMonospaceFonts_ReturnsCleanList_ExcludingCjkDocumentFonts()
    {
        var fonts = FontHelper.GetMonospaceFonts();
        Assert.IsNotNull(fonts);
        Assert.IsTrue(fonts.Count > 0, "Monospace font list must not be empty");
        Assert.IsTrue(fonts.Contains("Consolas") || fonts.Contains("Cascadia Mono") || fonts.Contains("Courier New"));

        // Must not contain any CJK document, decorative, calligraphy fonts
        Assert.IsFalse(fonts.Contains("宋体"));
        Assert.IsFalse(fonts.Contains("仿宋"));
        Assert.IsFalse(fonts.Contains("楷体"));
        Assert.IsFalse(fonts.Contains("黑体"));
        Assert.IsFalse(fonts.Contains("微软雅黑"));
        Assert.IsFalse(fonts.Contains("新宋体"));
        Assert.IsFalse(fonts.Contains("幼圆"));
        Assert.IsFalse(fonts.Contains("隶书"));
        Assert.IsFalse(fonts.Contains("Arial"));
    }

    [TestMethod]
    public void TerminalSettings_FontFamily_FallbackToDefaultWhenEmpty()
    {
        var settings = new TerminalSettings();
        settings.FontFamily = "";
        Assert.AreEqual(TerminalSettings.DefaultFontFamily, settings.FontFamily);

        settings.FontFamily = "   ";
        Assert.AreEqual(TerminalSettings.DefaultFontFamily, settings.FontFamily);
    }

    [TestMethod]
    public void GetAllFonts_ReturnsSystemFonts_ContainingMonospaceAndProportional()
    {
        var allFonts = FontHelper.GetAllFonts();
        Assert.IsNotNull(allFonts);
        Assert.IsTrue(allFonts.Count > 0);

        var monoFonts = FontHelper.GetMonospaceFonts();
        Assert.IsTrue(allFonts.Count >= monoFonts.Count, "All fonts list must be at least as large as monospace fonts list");
    }

    [TestMethod]
    public void FontPicker_DefaultsToShowMonospace_AndTogglesToAllFonts()
    {
        var mono = new List<string> { "Cascadia Mono", "Consolas" };
        var all = new List<string> { "Arial", "Cascadia Mono", "Consolas", "SimSun", "YouYuan" };

        var picker = new FontPickerDraft(mono, all, "Consolas");

        Assert.IsFalse(picker.ShowAllFonts, "ShowAllFonts must be false by default for monospace current font");
        Assert.AreEqual(2, picker.FilteredFonts.Count);
        Assert.IsTrue(picker.FilteredFonts.Contains("Consolas"));
        Assert.IsFalse(picker.FilteredFonts.Contains("SimSun"));

        // Toggle to show all fonts
        picker.ShowAllFonts = true;
        Assert.AreEqual(5, picker.FilteredFonts.Count);
        Assert.IsTrue(picker.FilteredFonts.Contains("SimSun"));
        Assert.IsTrue(picker.FilteredFonts.Contains("YouYuan"));

        // Search in all fonts
        picker.SearchText = "Yuan";
        Assert.AreEqual(1, picker.FilteredFonts.Count);
        Assert.AreEqual("YouYuan", picker.FilteredFonts[0]);
    }

    [TestMethod]
    public void FontPicker_NonMonospaceCurrentFont_AutomaticallyEnablesShowAllFonts()
    {
        var mono = new List<string> { "Cascadia Mono", "Consolas" };
        var all = new List<string> { "Arial", "Cascadia Mono", "Consolas", "SimSun", "YouYuan" };

        var picker = new FontPickerDraft(mono, all, "YouYuan");

        Assert.IsTrue(picker.ShowAllFonts, "ShowAllFonts must auto-enable when current font is non-monospace");
        Assert.AreEqual(5, picker.FilteredFonts.Count);
        Assert.AreEqual("YouYuan", picker.SelectedFont);
    }

    [TestMethod]
    public void FontPicker_FallbackList_PreselectsFirstInstalledFamily()
    {
        var mono = new List<string> { "Cascadia Mono", "Consolas" };
        var all = new List<string> { "Arial", "Cascadia Mono", "Consolas" };

        var picker = new FontPickerDraft(mono, all, "DejaVu Sans Mono, 'Consolas', monospace");

        Assert.AreEqual("Consolas", picker.SelectedFont);
        Assert.IsTrue(picker.IsSelected("Consolas"));
        Assert.IsFalse(picker.ShowAllFonts);
        Assert.IsFalse(picker.HasChanged);

        picker.SelectedFont = "Cascadia Mono";
        Assert.IsTrue(picker.HasChanged);
    }
}