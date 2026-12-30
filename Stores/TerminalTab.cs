using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwA.Arc.Terminal;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Terminal;

namespace JxTerminal.Stores;

/// <summary>
/// One terminal tab: a transport session (SSH, Telnet, serial, local PTY) bound to an AwA.Arc
/// <see cref="ManagedVtBackend"/> that keeps the screen and scrollback while the tab is in the background.
/// </summary>
public sealed class TerminalTab : IDisposable
{
    private static int s_nextId;

    private readonly State<string> _title = new("");
    private readonly State<bool> _isConnected = new(false);
    private readonly State<bool> _isConnecting = new(false);
    private readonly State<string> _statusMessage = new("");
    private readonly State<bool> _showOverlay = new(false);
    private readonly State<bool> _hasUnseenOutput = new(false);
    private readonly State<bool> _isActiveTab = new(false);
    private readonly State<bool> _isSearchVisible = new(false);
    private readonly State<string> _searchText = new("");
    private readonly State<string> _searchSummary = new("");
    private readonly State<string> _currentWorkingDirectory = new("");

    // Session data arrives on background threads (SSH.NET receive loop, PTY reader, serial port
    // thread). The VT backend is UI-thread only, so chunks are queued here and applied on the UI
    // thread; coalescing also avoids one dispatcher round-trip per chunk at high throughput.
    private readonly object _pendingDataLock = new();
    private readonly StringBuilder _pendingData = new();
    private int _flushScheduled;
    private bool _disposed;

    private int _lastWidth = 800;
    private int _lastHeight = 600;

    public TerminalTab(ITerminalSession session, TerminalSettings settings, SavedConnection? connectionInfo = null)
    {
        Session = session;
        Settings = settings;
        ConnectionInfo = connectionInfo;

        Backend = new ManagedVtBackend(80, 24, Math.Max(0, settings.ScrollbackLines));
        Backend.Palette = TerminalPaletteMapper.ToPalette(settings.ColorScheme);

        Title = session switch
        {
            SshSession ssh => !string.IsNullOrWhiteSpace(connectionInfo?.Name)
                ? connectionInfo.Name
                : string.IsNullOrWhiteSpace(ssh.Username) ? $"{ssh.Host}:{ssh.Port}" : $"{ssh.Username}@{ssh.Host}",
            PtyLocalShellSession => !string.IsNullOrWhiteSpace(connectionInfo?.Name)
                ? connectionInfo.Name
                : LocalizationService.Instance["QuickLocal"],
            _ => !string.IsNullOrWhiteSpace(connectionInfo?.Name)
                ? connectionInfo.Name
                : LocalizationService.Instance["Terminal"],
        };

        Session.DataReceived += OnDataReceived;
        Session.Connected += OnConnected;
        Session.Disconnected += OnDisconnected;
        Session.ErrorOccurred += OnError;
        Modes.CurrentDirectoryChanged += OnTerminalDirectoryChanged;
        Settings.Changed += OnSettingsChanged;

        if (Session.IsConnected)
        {
            OnConnected();
        }
        else
        {
            _ = ConnectAsync();
        }
    }

    /// <summary>Stable identity used as the markup <c>@key</c>.</summary>
    public int Id { get; } = Interlocked.Increment(ref s_nextId);

    public ITerminalSession Session { get; }
    public TerminalSettings Settings { get; }
    public SavedConnection? ConnectionInfo { get; }
    public ManagedVtBackend Backend { get; }
    public AnsiModeTracker Modes { get; } = new();

    public bool IsSshSession => Session is SshSession;

    public string Title { get => _title.Value; set => _title.Value = value; }
    public bool IsConnected { get => _isConnected.Value; private set => _isConnected.Value = value; }
    public bool IsConnecting { get => _isConnecting.Value; private set => _isConnecting.Value = value; }
    public string StatusMessage { get => _statusMessage.Value; private set => _statusMessage.Value = value; }
    public bool ShowOverlay { get => _showOverlay.Value; set => _showOverlay.Value = value; }
    public bool HasUnseenOutput { get => _hasUnseenOutput.Value; set => _hasUnseenOutput.Value = value; }
    public bool IsActiveTab { get => _isActiveTab.Value; set => _isActiveTab.Value = value; }
    public string CurrentWorkingDirectory { get => _currentWorkingDirectory.Value; private set => _currentWorkingDirectory.Value = value; }

    /// <summary>Tab status for the dot indicator: connecting, connected or disconnected.</summary>
    public string StatusDot => IsConnecting ? "away" : IsConnected ? "online" : "offline";

    // ---------------- Find in terminal ----------------

    public bool IsSearchVisible
    {
        get => _isSearchVisible.Value;
        set
        {
            _isSearchVisible.Value = value;
            if (!value) SearchText = string.Empty;
        }
    }

    public string SearchText
    {
        get => _searchText.Value;
        set
        {
            _searchText.Value = value ?? string.Empty;
            Backend.Search(value);
            UpdateSearchSummary();
        }
    }

    /// <summary>"3/12"-style match position, empty when nothing is searched.</summary>
    public string SearchSummary => _searchSummary.Value;

    public void ToggleSearch() => IsSearchVisible = !_isSearchVisible.Peek();

    public void NextMatch()
    {
        Backend.NextMatch();
        UpdateSearchSummary();
    }

    public void PreviousMatch()
    {
        Backend.PreviousMatch();
        UpdateSearchSummary();
    }

    private void UpdateSearchSummary()
    {
        var search = Backend.CaptureFrame().Search;
        if (search is null || string.IsNullOrEmpty(_searchText.Peek()))
        {
            _searchSummary.Value = string.Empty;
            return;
        }

        _searchSummary.Value = search.TotalMatches == 0
            ? "0/0"
            : $"{(search.SelectedIndex ?? 0) + 1}/{search.TotalMatches}";
    }

    // ---------------- Data pipeline ----------------

    private void OnDataReceived(string data)
    {
        if (string.IsNullOrEmpty(data)) return;

        lock (_pendingDataLock)
        {
            _pendingData.Append(data);
        }

        if (Interlocked.CompareExchange(ref _flushScheduled, 1, 0) == 0)
        {
            UiThread.Post(FlushPendingData);
        }
    }

    private void FlushPendingData()
    {
        Interlocked.Exchange(ref _flushScheduled, 0);
        if (_disposed) return;

        string data;
        lock (_pendingDataLock)
        {
            if (_pendingData.Length == 0) return;
            data = _pendingData.ToString();
            _pendingData.Clear();
        }

        Modes.Process(data);
        if (!_isActiveTab.Peek()) HasUnseenOutput = true;

        Backend.Feed(data);
    }

    /// <summary>Input from the terminal view (keys, paste, protocol replies) as UTF-8 bytes.</summary>
    public void SendBytes(byte[] data)
    {
        if (data.Length == 0) return;
        SendInput(Encoding.UTF8.GetString(data));
    }

    public void SendInput(string input)
    {
        if (Session.IsConnected)
        {
            Session.Send(input);
        }
    }

    /// <summary>Called by the terminal view when its character grid changes.</summary>
    public void OnViewportSizeChanged(int cols, int rows)
    {
        if (cols <= 0 || rows <= 0 || _disposed) return;
        Backend.Resize(cols, rows);
        Resize(rows, cols, cols * Backend.CellPixelWidth, rows * Backend.CellPixelHeight);
    }

    public void Resize(int rows, int cols, int width, int height)
    {
        if (rows <= 0 || cols <= 0) return;
        if (width > 0) _lastWidth = width;
        if (height > 0) _lastHeight = height;

        Session.Resize(rows, cols, width, height);
    }

    /// <summary>Sends a cd command to navigate the active terminal to the specified remote path.</summary>
    public void OpenPathInTerminal(string remotePath)
    {
        if (string.IsNullOrWhiteSpace(remotePath) || !IsConnected) return;
        SendInput($"cd \"{remotePath}\"\n");
    }

    private void OnTerminalDirectoryChanged(string newDir)
    {
        if (string.IsNullOrWhiteSpace(newDir)) return;
        CurrentWorkingDirectory = newDir;
    }

    /// <summary>
    /// Fallback active probe for systems that do not emit OSC 7 directory sequences.
    /// Inspects the cwd of the user's interactive shell processes without touching the terminal screen.
    /// </summary>
    public async Task<string?> ProbeCurrentWorkingDirectoryAsync()
    {
        if (Session is SshSession ssh && ssh.IsConnected)
        {
            try
            {
                var cmd = "for p in $(pgrep -u $(id -u) -x 'bash|zsh|fish|sh' 2>/dev/null); do " +
                          "target=$(readlink /proc/$p/cwd 2>/dev/null); " +
                          "if [ -n \"$target\" ] && [ -d \"$target\" ]; then echo \"$target\"; break; fi; done";
                var result = await ssh.ExecuteCommandAsync(cmd);
                var path = result.Trim();
                if (!string.IsNullOrEmpty(path) && path.StartsWith('/'))
                {
                    UiThread.Run(() => CurrentWorkingDirectory = path);
                    return path;
                }
            }
            catch { /* ignore probe failure */ }
        }
        return null;
    }

    /// <summary>
    /// Describes this session for the AI system prompt (transport + target + shell).
    /// </summary>
    public string DescribeSession()
    {
        var os = OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";
        return Session switch
        {
            SshSession ssh => $"SSH session to {ssh.Username}@{ssh.Host}:{ssh.Port} (remote host, likely Linux/Unix). Commands run on the REMOTE machine.",
            TelnetSession tn => $"Telnet session to {tn.Host}:{tn.Port} (remote host). Commands run on the REMOTE machine.",
            SerialSession se => $"Serial console on {se.PortName} @ {se.BaudRate} baud (attached device). Commands run on the DEVICE.",
            PtyLocalShellSession => $"Local shell on the user's own {os} machine. Commands run LOCALLY.",
            _ => $"Terminal session on {os}."
        };
    }

    /// <summary>
    /// Reads terminal text (for the AI read_terminal tool): <paramref name="lines"/> &gt; 0 reads that
    /// many trailing lines of the visible screen, 0 reads the whole visible screen.
    /// </summary>
    public Task<string> ReadTerminalTextAsync(int lines) => UiThread.InvokeAsync(() => ReadTerminalText(lines));

    public string ReadTerminalText(int lines)
    {
        var frame = Backend.CaptureFrame();
        int end = frame.Rows.Length;
        int start = lines > 0 ? Math.Max(0, end - lines) : 0;

        var sb = new StringBuilder();
        for (int i = start; i < end; i++)
        {
            sb.AppendLine(frame.Rows[i].GetPlainText().TrimEnd());
        }

        // Drop trailing blank lines so the model sees only meaningful output.
        return sb.ToString().TrimEnd();
    }

    // ---------------- Connection lifecycle ----------------

    private async Task ConnectAsync()
    {
        if (_isConnecting.Peek()) return;

        var l = LocalizationService.Instance;
        IsConnecting = true;
        ShowOverlay = true;
        StatusMessage = l["StatusConnecting"];

        try
        {
            await Session.ConnectAsync();
            if (_disposed) return;
            if (!Session.IsConnected)
            {
                UiThread.Run(() =>
                {
                    IsConnected = false;
                    IsConnecting = false;
                    ShowOverlay = true;
                    var current = _statusMessage.Peek();
                    if (string.IsNullOrEmpty(current) || current == l["StatusConnecting"])
                    {
                        StatusMessage = l["ConnectionFailed"];
                    }
                });
            }
        }
        catch (Exception ex)
        {
            if (_disposed) return;
            UiThread.Run(() =>
            {
                StatusMessage = $"{l["ConnectionFailed"]}{DescribeError(ex)}";
                IsConnected = false;
                ShowOverlay = true;
                IsConnecting = false;
            });
        }
    }

    public Task Reconnect() => ConnectAsync();

    public void Disconnect()
    {
        try
        {
            if (Session.IsConnected)
                Session.Dispose();
        }
        catch { /* ignore */ }
    }

    private void OnConnected()
    {
        // Immediately synchronize the actual grid size to the freshly connected session.
        Session.Resize(Backend.Rows, Backend.Columns, _lastWidth, _lastHeight);

        UiThread.Run(() =>
        {
            if (_disposed) return;
            IsConnected = true;
            IsConnecting = false;
            ShowOverlay = false;
            StatusMessage = LocalizationService.Instance["StatusConnected"];
        });
    }

    private void OnDisconnected()
    {
        UiThread.Run(() =>
        {
            if (_disposed) return;
            var l = LocalizationService.Instance;
            IsConnected = false;
            IsConnecting = false;
            ShowOverlay = true;
            StatusMessage = l["SessionDisconnected"];
            FlushPendingData();
            Backend.Feed($"\r\n[{l["SessionDisconnected"]}]\r\n");
        });
    }

    private void OnError(Exception ex)
    {
        UiThread.Run(() =>
        {
            if (_disposed) return;
            IsConnected = false;
            IsConnecting = false;
            ShowOverlay = true;
            StatusMessage = $"{LocalizationService.Instance["ConnectionFailed"]}{DescribeError(ex)}";
        });
    }

    private static string DescribeError(Exception ex)
        => ex is System.Security.SecurityException && ex.Message == "HostKeyRejected"
            ? LocalizationService.Instance["HostKeyRejected"]
            : ex.Message;

    private void OnSettingsChanged(string propertyName)
    {
        if (propertyName != nameof(TerminalSettings.ColorScheme)) return;
        UiThread.Run(() =>
        {
            if (_disposed) return;
            Backend.Palette = TerminalPaletteMapper.ToPalette(Settings.ColorScheme);
            // Re-run the current search: it also raises FrameChanged so the view repaints with the new palette.
            Backend.Search(_searchText.Peek());
        });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Settings.Changed -= OnSettingsChanged;

        Session.Connected -= OnConnected;
        Session.Disconnected -= OnDisconnected;
        Session.ErrorOccurred -= OnError;
        Session.DataReceived -= OnDataReceived;
        Modes.CurrentDirectoryChanged -= OnTerminalDirectoryChanged;

        try
        {
            Session.Dispose();
        }
        catch { /* ignore */ }

        Backend.Dispose();
    }
}
