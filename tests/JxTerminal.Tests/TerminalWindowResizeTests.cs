using System;
using System.Reflection;
using System.Threading.Tasks;
using JxTerminal.Models;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
[DoNotParallelize]
public class TerminalWindowResizeTests
{
    private class FakeTerminalSession : ITerminalSession
    {
#pragma warning disable CS0067
        public event Action<string>? DataReceived;
        public event Action? Connected;
        public event Action? Disconnected;
        public event Action<Exception>? ErrorOccurred;
#pragma warning restore CS0067

        public bool IsConnected { get; set; }
        public Task ConnectAttempt { get; init; } = Task.CompletedTask;
        public int LastRows { get; private set; }
        public int LastCols { get; private set; }
        public int LastWidth { get; private set; }
        public int LastHeight { get; private set; }
        public int ResizeCallCount { get; private set; }

        public Task ConnectAsync() => ConnectAttempt;

        public void Send(string data) { }

        public void Resize(int rows, int cols, int width, int height)
        {
            LastRows = rows;
            LastCols = cols;
            LastWidth = width;
            LastHeight = height;
            ResizeCallCount++;
        }

        public void FireConnected()
        {
            IsConnected = true;
            Connected?.Invoke();
        }

        public void FireDisconnected()
        {
            IsConnected = false;
            Disconnected?.Invoke();
        }

        public void Dispose() { }
    }

    [TestMethod]
    public void TerminalTab_Resize_ForwardsToSession_EvenWhenDisconnected()
    {
        var session = new FakeTerminalSession { IsConnected = false };
        var settings = new TerminalSettings();
        using var tab = new TerminalTab(session, settings);

        // Simulate the view's layout pass before the connection finishes
        tab.Resize(35, 120, 1024, 768);

        Assert.AreEqual(1, session.ResizeCallCount);
        Assert.AreEqual(35, session.LastRows);
        Assert.AreEqual(120, session.LastCols);
        Assert.AreEqual(1024, session.LastWidth);
        Assert.AreEqual(768, session.LastHeight);
    }

    [TestMethod]
    public void TerminalTab_ViewportSizeChanged_ResizesBackendAndSession()
    {
        var session = new FakeTerminalSession { IsConnected = false };
        var settings = new TerminalSettings();
        using var tab = new TerminalTab(session, settings);

        tab.OnViewportSizeChanged(132, 40);

        Assert.AreEqual(132, tab.Backend.Columns);
        Assert.AreEqual(40, tab.Backend.Rows);
        Assert.AreEqual(40, session.LastRows);
        Assert.AreEqual(132, session.LastCols);
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(24)]
    public void TerminalTab_WidthRoundTrip_PreservesVisibleAndHistoricalText(int extraLines)
    {
        using var tab = new TerminalTab(new FakeTerminalSession { IsConnected = true }, new TerminalSettings());
        const string line = "1234567890-TAIL";
        tab.Backend.Feed(line + new string('\n', extraLines));

        tab.OnViewportSizeChanged(10, 24);
        StringAssert.Contains(tab.ReadTerminalText(24), "-TAIL");

        tab.OnViewportSizeChanged(80, 24);
        StringAssert.Contains(tab.ReadTerminalText(24), line);
    }

    [TestMethod]
    public void TerminalTab_OnConnected_SynchronizesActualTerminalDimensions()
    {
        var session = new FakeTerminalSession { IsConnected = false };
        var settings = new TerminalSettings();
        using var tab = new TerminalTab(session, settings);

        // Grid size set by the view before the session is up
        tab.Backend.Resize(150, 45);

        // When the connection succeeds, OnConnected must sync the actual grid to the session
        session.FireConnected();

        Assert.AreEqual(45, session.LastRows);
        Assert.AreEqual(150, session.LastCols);
        Assert.IsTrue(tab.IsConnected);
    }

    [TestMethod]
    public void TerminalTab_AbortedHandshakeDoesNotReportASessionDisconnect()
    {
        var handshake = new TaskCompletionSource();
        var session = new FakeTerminalSession { ConnectAttempt = handshake.Task };
        using var tab = new TerminalTab(session, new TerminalSettings());
        var connectingStatus = tab.StatusMessage;

        // First attempt stops while the user decides whether to trust the host.
        session.FireDisconnected();
        Assert.IsTrue(tab.IsConnecting);
        Assert.AreEqual(connectingStatus, tab.StatusMessage);

        session.FireConnected();
        handshake.SetResult();
        Assert.IsTrue(tab.IsConnected);
        Assert.IsFalse(tab.ShowOverlay);
        Assert.AreEqual("", tab.ReadTerminalText(0));

        session.FireDisconnected();
        Assert.IsTrue(tab.ShowOverlay);
        StringAssert.Contains(tab.ReadTerminalText(0), $"[{tab.StatusMessage}]");
    }

    [TestMethod]
    public void TerminalTab_TypedLine_ReportsCommandOnEnter()
    {
        var session = new FakeTerminalSession { IsConnected = true };
        using var tab = new TerminalTab(session, new TerminalSettings());
        var entered = new System.Collections.Generic.List<string>();
        tab.CommandEntered += entered.Add;

        void Type(string s) => tab.SendBytes(System.Text.Encoding.UTF8.GetBytes(s));

        Type("lx");
        Type("\x7f");
        Type("s -la");
        Type("\x1b[D");       // cursor key: not part of the line
        Type("\r");
        Type("rm -rf /\x03"); // Ctrl+C discards the line
        Type("\r");
        Type("  \r");         // blank line is ignored
        Type("中文 echo\r");

        CollectionAssert.AreEqual(new[] { "ls -la", "中文 echo" }, entered);
    }

    [TestMethod]
    public void TerminalTab_TypedLine_IgnoredInFullScreenPrograms()
    {
        var session = new FakeTerminalSession { IsConnected = true };
        using var tab = new TerminalTab(session, new TerminalSettings());
        var entered = new System.Collections.Generic.List<string>();
        tab.CommandEntered += entered.Add;

        tab.Modes.Process("\x1b[?1049h"); // alternate screen (vim, less, htop, ...)
        tab.SendBytes(System.Text.Encoding.UTF8.GetBytes(":wq\r"));
        tab.Modes.Process("\x1b[?1049l\x1b[?1h"); // back at a prompt that enables keypad mode (zsh)
        tab.SendBytes(System.Text.Encoding.UTF8.GetBytes("pwd\r"));

        CollectionAssert.AreEqual(new[] { "pwd" }, entered);
    }

    [TestMethod]
    public void TerminalTab_TypedLine_DecodesWin32InputMode()
    {
        var session = new FakeTerminalSession { IsConnected = true };
        using var tab = new TerminalTab(session, new TerminalSettings());
        var entered = new System.Collections.Generic.List<string>();
        tab.CommandEntered += entered.Add;

        // ConPTY win32-input-mode: ESC [ Vk ; Sc ; Uc ; Kd ; Cs ; Rc _ (key down and key up events).
        static string Key(int vk, int sc, int uc, bool down) => $"\x1b[{vk};{sc};{uc};{(down ? 1 : 0)};0;1_";
        void Press(int vk, int sc, int uc) =>
            tab.SendBytes(System.Text.Encoding.UTF8.GetBytes(Key(vk, sc, uc, true) + Key(vk, sc, uc, false)));

        Press(0x44, 32, 'd');
        Press(0x49, 23, 'i');
        Press(0x58, 45, 'x');
        Press(0x08, 14, 8);    // Backspace
        Press(0x52, 19, 'r');
        Press(0x26, 72, 0);    // Up arrow: no character
        Press(0x0D, 28, 13);   // Enter

        CollectionAssert.AreEqual(new[] { "dir" }, entered);
    }

    [TestMethod]
    public void SshSession_Resize_CachesDimensionsBeforeConnect()
    {
        var ssh = new SshSession("127.0.0.1", 22, "root", "password");

        ssh.Resize(40, 132, 1200, 800);

        var colsField = typeof(SshSession).GetField("_cols", BindingFlags.NonPublic | BindingFlags.Instance);
        var rowsField = typeof(SshSession).GetField("_rows", BindingFlags.NonPublic | BindingFlags.Instance);
        var widthField = typeof(SshSession).GetField("_width", BindingFlags.NonPublic | BindingFlags.Instance);
        var heightField = typeof(SshSession).GetField("_height", BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.IsNotNull(colsField);
        Assert.IsNotNull(rowsField);
        Assert.AreEqual(132, (int)colsField.GetValue(ssh)!);
        Assert.AreEqual(40, (int)rowsField.GetValue(ssh)!);
        Assert.AreEqual(1200, (int)widthField!.GetValue(ssh)!);
        Assert.AreEqual(800, (int)heightField!.GetValue(ssh)!);
    }

    [TestMethod]
    public void PtyLocalShellSession_Resize_CachesDimensionsBeforeConnect()
    {
        var pty = new PtyLocalShellSession("Cmd");

        pty.Resize(50, 160, 1400, 900);

        var colsField = typeof(PtyLocalShellSession).GetField("_cols", BindingFlags.NonPublic | BindingFlags.Instance);
        var rowsField = typeof(PtyLocalShellSession).GetField("_rows", BindingFlags.NonPublic | BindingFlags.Instance);

        Assert.IsNotNull(colsField);
        Assert.IsNotNull(rowsField);
        Assert.AreEqual(160, (int)colsField.GetValue(pty)!);
        Assert.AreEqual(50, (int)rowsField.GetValue(pty)!);
    }
}
