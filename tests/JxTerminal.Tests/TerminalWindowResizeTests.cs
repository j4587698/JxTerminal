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
        public int LastRows { get; private set; }
        public int LastCols { get; private set; }
        public int LastWidth { get; private set; }
        public int LastHeight { get; private set; }
        public int ResizeCallCount { get; private set; }

        public Task ConnectAsync()
        {
            // Do not fire Connected synchronously to simulate real async network handshake
            return Task.CompletedTask;
        }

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
