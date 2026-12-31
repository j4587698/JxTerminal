using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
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
    private readonly State<bool> _matchCase = new(false);
    private readonly State<string> _currentWorkingDirectory = new("");
    private readonly State<bool> _isSidebarVisible = new(false);
    private readonly State<bool> _isAiVisible = new(false);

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
        ViewBackend = new TerminalViewBackend(Backend, ZoomFont);
        ApplyCursorStyle();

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

        if (session is SshSession sshSession)
        {
            Sftp = new SftpBrowser(
                sshSession,
                settings: settings,
                openInTerminal: OpenPathInTerminal,
                getTerminalCwd: GetTerminalCwdAsync);
            Monitor = new SystemMonitor(sshSession);
            Monitor.SftpTabSelected += () => _ = Sftp.SyncWithTerminalAsync();
        }

        Ai = new AiAssistant(
            settings,
            ReadTerminalTextAsync,
            SendInput,
            (title, message) => Services.Dialog.DialogService.Instance.ShowConfirmAsync(title, message),
            DescribeSession());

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

    /// <summary>What the terminal view renders and drives: <see cref="Backend"/> plus Ctrl+wheel zoom.</summary>
    public ITerminalBackend ViewBackend { get; }

    public AnsiModeTracker Modes { get; } = new();

    public bool IsSshSession => Session is SshSession;

    /// <summary>SFTP browser of an SSH tab (null for other transports).</summary>
    public SftpBrowser? Sftp { get; }

    /// <summary>Remote system monitor of an SSH tab (null for other transports).</summary>
    public SystemMonitor? Monitor { get; }

    public AiAssistant Ai { get; }

    public string Title { get => _title.Value; set => _title.Value = value; }
    public bool IsConnected { get => _isConnected.Value; private set => _isConnected.Value = value; }
    public bool IsConnecting { get => _isConnecting.Value; private set => _isConnecting.Value = value; }
    public string StatusMessage { get => _statusMessage.Value; private set => _statusMessage.Value = value; }
    public bool ShowOverlay { get => _showOverlay.Value; set => _showOverlay.Value = value; }
    public bool HasUnseenOutput { get => _hasUnseenOutput.Value; set => _hasUnseenOutput.Value = value; }

    public bool IsActiveTab
    {
        get => _isActiveTab.Value;
        set
        {
            _isActiveTab.Value = value;
            UpdateMonitorPolling();
        }
    }

    public string CurrentWorkingDirectory { get => _currentWorkingDirectory.Value; private set => _currentWorkingDirectory.Value = value; }

    // ---------------- Side panels ----------------

    /// <summary>System monitor / SFTP sidebar (Ctrl+Shift+M); exclusive with the AI panel.</summary>
    public bool IsSidebarVisible
    {
        get => _isSidebarVisible.Value;
        set
        {
            _isSidebarVisible.Value = value;
            if (value) _isAiVisible.Value = false;
            UpdateMonitorPolling();
        }
    }

    /// <summary>AI assistant panel (Ctrl+Shift+I); exclusive with the sidebar.</summary>
    public bool IsAiVisible
    {
        get => _isAiVisible.Value;
        set
        {
            _isAiVisible.Value = value;
            if (value) _isSidebarVisible.Value = false;
            UpdateMonitorPolling();
        }
    }

    public void ToggleSidebar() => IsSidebarVisible = !_isSidebarVisible.Peek();

    public void ToggleAi() => IsAiVisible = !_isAiVisible.Peek();

    /// <summary>The monitor samples the remote host only while its sidebar is on screen.</summary>
    private void UpdateMonitorPolling()
    {
        if (Monitor != null) Monitor.IsPollingActive = _isSidebarVisible.Peek() && _isActiveTab.Peek() && !_disposed;
    }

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
            RunSearch();
        }
    }

    /// <summary>
    /// Case-sensitive find. The Arc backend only searches case-insensitively, so this mode scans the scrollback
    /// itself and marks the current match with the selection instead of the backend's match highlights.
    /// </summary>
    public bool MatchCase
    {
        get => _matchCase.Value;
        set
        {
            if (_matchCase.Peek() == value) return;
            _matchCase.Value = value;
            RunSearch();
        }
    }

    /// <summary>"3/12"-style match position, empty when nothing is searched.</summary>
    public string SearchSummary => _searchSummary.Value;

    public void ToggleSearch() => IsSearchVisible = !_isSearchVisible.Peek();

    /// <summary>
    /// Moves to the match below the current one (newer output), wrapping to the oldest. The search starts at
    /// the newest match, so this is the "down" button / Shift+Enter.
    /// </summary>
    public void NextMatch()
    {
        if (_caseMatches != null)
        {
            RefreshCaseMatches();
            if (_caseMatches.Count > 0) _caseMatchIndex = (_caseMatchIndex + 1) % _caseMatches.Count;
            ShowCaseMatch();
        }
        else
        {
            // The Arc backend names its directions the other way round: its PreviousMatch walks down.
            Backend.PreviousMatch();
        }

        UpdateSearchSummary();
    }

    /// <summary>Moves to the match above the current one (older output), wrapping to the newest: "up" / Enter.</summary>
    public void PreviousMatch()
    {
        if (_caseMatches != null)
        {
            RefreshCaseMatches();
            if (_caseMatches.Count > 0) _caseMatchIndex = (_caseMatchIndex - 1 + _caseMatches.Count) % _caseMatches.Count;
            ShowCaseMatch();
        }
        else
        {
            Backend.NextMatch();
        }

        UpdateSearchSummary();
    }

    // Case-sensitive matches (absolute row, inclusive columns); null while the backend search is in use.
    private List<(long Row, int Start, int End)>? _caseMatches;
    private int _caseMatchIndex = -1;

    private void RunSearch()
    {
        var needle = _searchText.Peek();
        if (_matchCase.Peek() && needle.Length > 0)
        {
            Backend.Search(null);
            _caseMatches = FindCaseSensitiveMatches(needle);
            _caseMatchIndex = _caseMatches.Count - 1;
            ShowCaseMatch();
        }
        else
        {
            if (_caseMatches != null)
            {
                _caseMatches = null;
                _caseMatchIndex = -1;
                Backend.ClearSelection();
            }

            Backend.Search(needle);
        }

        UpdateSearchSummary();
    }

    /// <summary>Output may have arrived since the last scan; rescan but keep the position.</summary>
    [MemberNotNull(nameof(_caseMatches))]
    private void RefreshCaseMatches()
    {
        var needle = _searchText.Peek();
        _caseMatches = FindCaseSensitiveMatches(needle);
        if (_caseMatchIndex >= _caseMatches.Count) _caseMatchIndex = _caseMatches.Count - 1;
        if (_caseMatchIndex < 0 && _caseMatches.Count > 0) _caseMatchIndex = _caseMatches.Count - 1;
    }

    /// <summary>
    /// Scans every scrollback and screen row page by page (frames only expose the viewport), then restores
    /// the viewport. Columns are grid cells, so wide glyphs are handled.
    /// </summary>
    private List<(long Row, int Start, int End)> FindCaseSensitiveMatches(string needle)
    {
        var matches = new List<(long Row, int Start, int End)>();
        if (needle.Length == 0) return matches;

        var scrollbar = Backend.CaptureFrame().Scrollbar;
        bool wasAtBottom = scrollbar.IsAtBottom;
        long savedOffset = scrollbar.Offset;

        long next = 0;
        while (next < scrollbar.TotalRows)
        {
            Backend.Scroll(ViewportScroll.ToRow(next));
            var frame = Backend.CaptureFrame();
            long top = frame.Scrollbar.Offset;
            for (int i = 0; i < frame.Rows.Length; i++)
            {
                long row = top + i;
                if (row < next || row >= frame.Scrollbar.TotalRows) continue;
                var text = TerminalInteraction.RowText(frame.Rows[i], out var columns);
                for (int at = text.IndexOf(needle, StringComparison.Ordinal); at >= 0; at = text.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
                {
                    matches.Add((row, columns[at], TerminalInteraction.EndColumn(frame.Rows[i], columns, at + needle.Length - 1)));
                }
            }

            if (frame.Rows.Length == 0) break;
            next = top + frame.Rows.Length;
        }

        Backend.Scroll(wasAtBottom ? ViewportScroll.Bottom : ViewportScroll.ToRow(savedOffset));
        return matches;
    }

    private void ShowCaseMatch()
    {
        if (_caseMatches is not { Count: > 0 } matches || _caseMatchIndex < 0)
        {
            Backend.ClearSelection();
            return;
        }

        var match = matches[_caseMatchIndex];
        var scrollbar = Backend.CaptureFrame().Scrollbar;
        if (match.Row < scrollbar.Offset || match.Row >= scrollbar.Offset + scrollbar.VisibleRows)
        {
            Backend.Scroll(ViewportScroll.ToRow(Math.Max(0, match.Row - scrollbar.VisibleRows / 2)));
            scrollbar = Backend.CaptureFrame().Scrollbar;
        }

        int viewRow = (int)(match.Row - scrollbar.Offset);
        Backend.Select(SelectionRequest.Range(new ViewportPoint(match.Start, viewRow), new ViewportPoint(match.End, viewRow)));
    }

    private void UpdateSearchSummary()
    {
        if (string.IsNullOrEmpty(_searchText.Peek()))
        {
            _searchSummary.Value = string.Empty;
            return;
        }

        if (_caseMatches != null)
        {
            _searchSummary.Value = _caseMatches.Count == 0 ? "0/0" : $"{_caseMatchIndex + 1}/{_caseMatches.Count}";
            return;
        }

        var search = Backend.CaptureFrame().Search;
        if (search is null)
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
        var input = Encoding.UTF8.GetString(data);
        TrackTypedInput(input);
        SendInput(input);
    }

    public void SendInput(string input)
    {
        if (Session.IsConnected)
        {
            Session.Send(input);
        }
    }

    // ---------------- Command history ----------------

    /// <summary>
    /// Raised (UI thread) with the command line the user typed when Enter is pressed at a shell prompt.
    /// Lines typed inside full-screen programs (alternate screen buffer active) are ignored.
    /// </summary>
    public event Action<string>? CommandEntered;

    private readonly StringBuilder _typedLine = new();

    /// <summary>
    /// Mirrors what the user types on the current command line: printable text is appended,
    /// Backspace removes the last character, Ctrl+C / Ctrl+U / Ctrl+D discard the line, and Enter
    /// reports it. Keys encoded in ConPTY's win32-input-mode (CSI Vk;Sc;Uc;Kd;Cs;Rc _) are decoded;
    /// other escape sequences (cursor keys, Alt+key) and bracketed pastes are not part of the typed line.
    /// </summary>
    private void TrackTypedInput(string input)
    {
        if (Modes.AlternateScreen)
        {
            _typedLine.Clear();
            return;
        }
        if (input.StartsWith("\x1b[200~", StringComparison.Ordinal)) return;

        for (var i = 0; i < input.Length; i++)
        {
            var ch = input[i];
            if (ch != '\x1b')
            {
                TrackTypedChar(ch);
                continue;
            }
            if (i + 1 >= input.Length) break;

            switch (input[i + 1])
            {
                case '[':
                    var end = i + 2;
                    while (end < input.Length && (input[end] < 0x40 || input[end] > 0x7e)) end++;
                    if (end >= input.Length) return;
                    if (input[end] == '_') TrackWin32InputEvent(input.Substring(i + 2, end - i - 2));
                    i = end;
                    break;
                case 'O':
                    i += 2;
                    break;
                default:
                    i += 1;
                    break;
            }
        }
    }

    private void TrackWin32InputEvent(string parameters)
    {
        var parts = parameters.Split(';');
        int Get(int index, int fallback) =>
            index < parts.Length && int.TryParse(parts[index], out var value) ? value : fallback;

        var unicodeChar = Get(2, 0);
        var keyDown = Get(3, 0) == 1;
        var repeat = Math.Max(1, Get(5, 1));
        if (!keyDown || unicodeChar <= 0 || unicodeChar > char.MaxValue) return;

        for (var r = 0; r < repeat; r++) TrackTypedChar((char)unicodeChar);
    }

    private void TrackTypedChar(char ch)
    {
        switch (ch)
        {
            case '\r':
            case '\n':
                var line = _typedLine.ToString().Trim();
                _typedLine.Clear();
                if (line.Length > 0) CommandEntered?.Invoke(line);
                break;
            case '\x7f':
            case '\b':
                if (_typedLine.Length > 0) _typedLine.Length--;
                break;
            case '\x03':
            case '\x04':
            case '\x15':
                _typedLine.Clear();
                break;
            default:
                if (!char.IsControl(ch)) _typedLine.Append(ch);
                break;
        }
    }

    // ---------------- Selection, clipboard and terminal menu ----------------

    /// <summary>Copies the current terminal selection to the clipboard (copy-on-select).</summary>
    public async Task CopySelectionAsync()
    {
        var text = Backend.GetSelectedText();
        if (!string.IsNullOrEmpty(text))
        {
            await ClipboardService.SetTextAsync(text);
        }
    }

    /// <summary>Sends text as a paste (bracketed when the remote program asked for it).</summary>
    public void PasteText(string? text)
    {
        if (string.IsNullOrEmpty(text)) return;
        Backend.ClearSelection();
        SendBytes(TerminalInputEncoder.EncodePaste(text, Backend.BracketedPasteMode));
    }

    public async Task PasteFromClipboardAsync() => PasteText(await ClipboardService.GetTextAsync());

    /// <summary>Files dropped onto the terminal: their quoted paths are typed at the cursor.</summary>
    public void PasteDroppedPaths(IEnumerable<string?> paths)
    {
        var text = TerminalInteraction.FormatDroppedPaths(paths);
        if (text.Length == 0) return;
        Backend.ClearSelection();
        SendBytes(Encoding.UTF8.GetBytes(text));
    }

    public void SelectAll() => Backend.Select(SelectionRequest.All());

    /// <summary>Asks the remote shell to clear its screen (Ctrl+L).</summary>
    public void ClearScreen() => SendInput("\x0c");

    /// <summary>Clears the local screen and scrollback; the remote side is not involved.</summary>
    public void ClearScrollback()
    {
        Backend.ClearSelection();
        Backend.Feed("\x1b[H\x1b[2J\x1b[3J");
        Backend.Scroll(ViewportScroll.Bottom);
        if (_searchText.Peek().Length > 0) RunSearch();
    }

    /// <summary>Ctrl+wheel: changes the (shared, persisted) terminal font size by whole points.</summary>
    public void ZoomFont(int steps)
    {
        var size = TerminalInteraction.ZoomFontSize(Settings.FontSize, steps);
        if (Math.Abs(size - Settings.FontSize) > 0.001) Settings.FontSize = size;
    }

    /// <summary>
    /// Cell size in pixels, reported to the remote side with the window size (and used for inline images).
    /// The view only sets it on a bare <see cref="ManagedVtBackend"/>, not through <see cref="ViewBackend"/>.
    /// </summary>
    public void SetCellPixelSize(int width, int height)
    {
        Backend.CellPixelWidth = Math.Max(1, width);
        Backend.CellPixelHeight = Math.Max(1, height);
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
        Sftp?.SetCurrentPathFromTerminal(newDir);
    }

    /// <summary>The shell's directory as reported by OSC 7, otherwise probed over SSH.</summary>
    private async Task<string?> GetTerminalCwdAsync()
    {
        var known = _currentWorkingDirectory.Peek();
        return !string.IsNullOrWhiteSpace(known) ? known : await ProbeCurrentWorkingDirectoryAsync();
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
    /// many trailing lines including scrollback, 0 reads the visible screen.
    /// </summary>
    public Task<string> ReadTerminalTextAsync(int lines) => UiThread.InvokeAsync(() => ReadTerminalText(lines));

    public string ReadTerminalText(int lines)
    {
        var frame = Backend.CaptureFrame();
        string text;

        // Scrollback is only reachable through a selection; never disturb one the user made.
        if (lines > 0 && string.IsNullOrEmpty(Backend.GetSelectedText()))
        {
            var scrollbar = frame.Scrollbar;
            var firstRow = Math.Max(0, scrollbar.TotalRows - Backend.Rows - lines);
            var start = new ViewportPoint(0, (int)(firstRow - scrollbar.Offset));
            var end = new ViewportPoint(Backend.Columns - 1, (int)(scrollbar.TotalRows - 1 - scrollbar.Offset));
            Backend.Select(SelectionRequest.Range(start, end));
            text = Backend.GetSelectedText();
            Backend.ClearSelection();
        }
        else
        {
            var sb = new StringBuilder();
            foreach (var row in frame.Rows) sb.Append(row.GetPlainText()).Append('\n');
            text = sb.ToString();
        }

        // Drop trailing blank lines (below the prompt) so the model sees only meaningful output.
        var all = text.Replace("\r\n", "\n").Split('\n').Select(l => l.TrimEnd()).ToList();
        while (all.Count > 0 && all[^1].Length == 0) all.RemoveAt(all.Count - 1);
        if (lines > 0 && all.Count > lines) all = all.GetRange(all.Count - lines, lines);
        return string.Join("\n", all);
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
            if (Sftp != null) _ = Sftp.RefreshAsync();
        });
    }

    private void OnDisconnected()
    {
        UiThread.Run(() =>
        {
            if (_disposed) return;
            // While a connect attempt is still running its own outcome decides the state; a stray
            // disconnect from an aborted attempt must not flip the tab to "disconnected".
            if (!_isConnected.Peek() && _isConnecting.Peek()) return;

            var l = LocalizationService.Instance;
            bool wasConnected = _isConnected.Peek();
            IsConnected = false;
            IsConnecting = false;
            ShowOverlay = true;
            StatusMessage = l["SessionDisconnected"];
            if (!wasConnected) return;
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

    /// <summary>
    /// Applies the configured cursor shape through DECSCUSR (blinking block / underline / bar).
    /// Programs can still change the shape themselves; a terminal reset restores the block cursor.
    /// </summary>
    private void ApplyCursorStyle()
    {
        var shape = Settings.CursorStyle switch
        {
            "Bar" => 5,
            "Underline" => 3,
            _ => 1,
        };
        Backend.Feed($"\x1b[{shape} q");
    }

    private void OnSettingsChanged(string propertyName)
    {
        if (propertyName == nameof(TerminalSettings.CursorStyle))
        {
            UiThread.Run(() =>
            {
                if (!_disposed) ApplyCursorStyle();
            });
            return;
        }

        if (propertyName != nameof(TerminalSettings.ColorScheme)) return;
        UiThread.Run(() =>
        {
            if (_disposed) return;
            Backend.Palette = TerminalPaletteMapper.ToPalette(Settings.ColorScheme);
            // Re-run the current search: it also raises FrameChanged so the view repaints with the new palette.
            Backend.Search(_caseMatches != null ? null : _searchText.Peek());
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

        Ai.Stop();
        Sftp?.Dispose();
        Monitor?.Dispose();

        try
        {
            Session.Dispose();
        }
        catch { /* ignore */ }

        Backend.Dispose();
    }
}
