using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using AwA.Arc;
using AwA.Arc.Terminal;
using JxTerminal.Models;
using JxTerminal.Services.Terminal;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
[DoNotParallelize]
public class TerminalInteractionTests
{
    private sealed class RecordingSession : ITerminalSession
    {
#pragma warning disable CS0067
        public event Action<string>? DataReceived;
        public event Action? Connected;
        public event Action? Disconnected;
        public event Action<Exception>? ErrorOccurred;
#pragma warning restore CS0067

        public bool IsConnected { get; set; } = true;
        public StringBuilder Sent { get; } = new();

        public Task ConnectAsync() => Task.CompletedTask;
        public void Send(string data) => Sent.Append(data);
        public void Resize(int rows, int cols, int width, int height) { }
        public void Dispose() { }
    }

    private static RowSnapshot Row(string text)
    {
        var backend = new ManagedVtBackend(80, 3);
        backend.Feed(text);
        return backend.CaptureFrame().Rows[0];
    }

    [TestMethod]
    public void FindUrlAt_TrimsProsePunctuationAndUnbalancedParens()
    {
        var row = Row("see (https://example.com/a_(b)/x). ok");

        var match = TerminalInteraction.FindUrlAt(row, 10);

        Assert.IsNotNull(match);
        Assert.AreEqual("https://example.com/a_(b)/x", match.Value.Url);
        Assert.AreEqual(5, match.Value.StartColumn);
        Assert.AreEqual(31, match.Value.EndColumn);
        Assert.IsNull(TerminalInteraction.FindUrlAt(row, 32), "the closing paren after the URL is not part of it");
        Assert.IsNull(TerminalInteraction.FindUrlAt(row, 1));
    }

    [TestMethod]
    public void FindUrlAt_UsesGridColumnsAfterWideGlyphs()
    {
        // Each CJK glyph occupies two cells, so the URL starts at column 5 although it is the 4th char.
        var row = Row("中文 http://a.b/c");

        var match = TerminalInteraction.FindUrlAt(row, 5);

        Assert.IsNotNull(match);
        Assert.AreEqual("http://a.b/c", match.Value.Url);
        Assert.AreEqual(5, match.Value.StartColumn);
        Assert.AreEqual(16, match.Value.EndColumn);
    }

    [TestMethod]
    public void OpenableUrls_ExcludeFileAndCustomSchemes()
    {
        Assert.IsTrue(TerminalInteraction.IsOpenableUrl("https://example.com"));
        Assert.IsTrue(TerminalInteraction.IsOpenableUrl("ssh://root@host"));
        Assert.IsFalse(TerminalInteraction.IsOpenableUrl("file:///C:/Windows/System32/calc.exe"));
        Assert.IsFalse(TerminalInteraction.IsOpenableUrl("ms-settings:"));
        Assert.IsFalse(TerminalInteraction.IsOpenableUrl("not a url"));
    }

    [TestMethod]
    public void FormatDroppedPaths_QuotesEachPath()
    {
        var text = TerminalInteraction.FormatDroppedPaths(new[] { @"C:\My Files\a.txt", null, "", "/tmp/b" });

        Assert.AreEqual("\"C:\\My Files\\a.txt\" \"/tmp/b\"", text);
    }

    [TestMethod]
    public void ZoomFontSize_StepsWholePointsWithinRenderableRange()
    {
        Assert.AreEqual(15, TerminalInteraction.ZoomFontSize(14, 1));
        Assert.AreEqual(8, TerminalInteraction.ZoomFontSize(8, -1));
        Assert.AreEqual(48, TerminalInteraction.ZoomFontSize(60, -1));
    }

    [TestMethod]
    [DataRow(ArcAppearance.Dark)]
    [DataRow(ArcAppearance.Light)]
    public void ScrollbarThumb_ContrastsWithTerminalEvenWhenThemesDiffer(ArcAppearance appearance)
    {
        var tokens = new ArcThemeState { Appearance = appearance }.ResolveTokens();
        var themeThumb = SettingsStore.ToTermColor(tokens.ScrollbarThumb);
        foreach (var scheme in TerminalColorSchemes.GetAllPresets())
        {
            var background = TerminalPaletteMapper.ToRgb(scheme.Background);
            var thumb = TerminalPaletteMapper.ScrollbarThumb(background, themeThumb);
            Assert.IsTrue(TerminalColorMath.ContrastRatio(thumb, background) >= 3.0, scheme.Name);
        }
    }

    [TestMethod]
    public void ViewBackend_CtrlWheelZoomsInsteadOfScrolling()
    {
        var inner = new ManagedVtBackend(20, 3);
        for (int i = 0; i < 10; i++) inner.Feed($"line {i}\r\n");
        var zooms = new List<int>();
        var view = new TerminalViewBackend(inner, zooms.Add);

        // What TerminalView does for a wheel step: ask for wheel bytes, then scroll locally if there are none.
        var bytes = view.EncodeWheel(-1, 0, 0, TerminalKeyModifiers.Control);
        view.Scroll(ViewportScroll.Lines(-1));

        Assert.AreEqual(0, bytes.Length);
        CollectionAssert.AreEqual(new[] { 1 }, zooms);
        Assert.IsTrue(inner.CaptureFrame().Scrollbar.IsAtBottom, "the zoom step must not scroll");

        view.EncodeWheel(-1, 0, 0);
        view.Scroll(ViewportScroll.Lines(-1));

        Assert.IsFalse(inner.CaptureFrame().Scrollbar.IsAtBottom, "a plain wheel step still scrolls");
        CollectionAssert.AreEqual(new[] { 1 }, zooms);
    }

    [TestMethod]
    public void TerminalTab_ZoomFont_UpdatesSharedSettings()
    {
        var settings = new TerminalSettings { FontSize = 14 };
        using var tab = new TerminalTab(new RecordingSession(), settings);

        tab.ZoomFont(1);
        tab.ZoomFont(1);
        tab.ZoomFont(-1);

        Assert.AreEqual(15, settings.FontSize);
    }

    [TestMethod]
    public void TerminalTab_MatchCase_FindsOnlyExactCaseAcrossScrollback()
    {
        using var tab = new TerminalTab(new RecordingSession(), new TerminalSettings());
        tab.Backend.Resize(40, 5);
        tab.Backend.Feed("Foo one\r\n");
        for (int i = 0; i < 20; i++) tab.Backend.Feed($"filler {i}\r\n");
        tab.Backend.Feed("foo two FOO\r\nfoo three");

        tab.SearchText = "foo";
        Assert.AreEqual("4/4", tab.SearchSummary);

        tab.MatchCase = true;
        Assert.AreEqual("2/2", tab.SearchSummary);
        Assert.AreEqual("foo", tab.Backend.GetSelectedText());
        Assert.IsTrue(tab.Backend.CaptureFrame().Scrollbar.IsAtBottom, "the scan restores the viewport");

        tab.SearchText = "Foo";
        Assert.AreEqual("1/1", tab.SearchSummary);
        Assert.IsFalse(tab.Backend.CaptureFrame().Scrollbar.IsAtBottom, "the only match is in the scrollback");

        tab.MatchCase = false;
        Assert.AreEqual("4/4", tab.SearchSummary);
        Assert.AreEqual("", tab.Backend.GetSelectedText());
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void TerminalTab_PreviousGoesUpAndNextGoesDown(bool matchCase)
    {
        using var tab = new TerminalTab(new RecordingSession(), new TerminalSettings());
        tab.Backend.Resize(40, 5);
        tab.Backend.Feed("ab\r\nab\r\nab");
        tab.MatchCase = matchCase;
        tab.SearchText = "ab";

        // The search starts at the newest (bottom) match; "previous" walks up, "next" walks down and wraps.
        Assert.AreEqual("3/3", tab.SearchSummary);
        tab.PreviousMatch();
        Assert.AreEqual("2/3", tab.SearchSummary);
        tab.PreviousMatch();
        Assert.AreEqual("1/3", tab.SearchSummary);
        tab.NextMatch();
        Assert.AreEqual("2/3", tab.SearchSummary);
        tab.NextMatch();
        tab.NextMatch();
        Assert.AreEqual("1/3", tab.SearchSummary);
    }

    [TestMethod]
    public void TerminalTab_PasteText_UsesBracketedPasteWhenRequested()
    {
        var session = new RecordingSession();
        using var tab = new TerminalTab(session, new TerminalSettings());

        tab.PasteText("ls");
        tab.Backend.Feed("\x1b[?2004h");
        tab.PasteText("pwd");

        Assert.AreEqual("ls\x1b[200~pwd\x1b[201~", session.Sent.ToString());
    }

    [TestMethod]
    public void TerminalTab_PasteDroppedPaths_TypesQuotedPaths()
    {
        var session = new RecordingSession();
        using var tab = new TerminalTab(session, new TerminalSettings());

        tab.PasteDroppedPaths(new[] { @"D:\a b\c.txt", @"D:\d.txt" });

        Assert.AreEqual("\"D:\\a b\\c.txt\" \"D:\\d.txt\"", session.Sent.ToString());
    }

    [TestMethod]
    public void TerminalTab_ClearScrollback_DropsHistoryLocally()
    {
        var session = new RecordingSession();
        using var tab = new TerminalTab(session, new TerminalSettings());
        tab.Backend.Resize(40, 5);
        for (int i = 0; i < 30; i++) tab.Backend.Feed($"line {i}\r\n");
        tab.SelectAll();

        tab.ClearScrollback();

        var scrollbar = tab.Backend.CaptureFrame().Scrollbar;
        Assert.AreEqual(5, scrollbar.TotalRows);
        Assert.AreEqual("", tab.Backend.GetSelectedText(), "stale selection is dropped");
        Assert.AreEqual("", session.Sent.ToString(), "nothing is sent to the remote side");
    }
}
