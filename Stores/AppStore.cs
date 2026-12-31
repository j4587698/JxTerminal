using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using DialogService = JxTerminal.Services.Dialog.DialogService;

namespace JxTerminal.Stores;

/// <summary>Top-level navigation targets of the main shell.</summary>
public static class Pages
{
    public const string HostList = "HostList";
    public const string Terminal = "Terminal";
    public const string Transfer = "Transfer";
    public const string Snippets = "Snippets";
    public const string Keys = "Keys";
    public const string Settings = "Settings";
}

/// <summary>
/// Application root store: settings, navigation, the host list and the open terminal tabs.
/// Created on the UI thread during startup; UI-thread only unless noted.
/// </summary>
public sealed class AppStore
{
    private static AppStore? _instance;
    public static AppStore Instance => _instance ?? throw new InvalidOperationException("AppStore has not been initialized.");

    private readonly State<TerminalSettings> _settings;
    private readonly State<string> _currentPage = new(Pages.HostList);
    private CancellationTokenSource _saveCts = new();

    private AppStore(TerminalSettings settings)
    {
        _settings = new State<TerminalSettings>(settings);
        Hosts = new HostStore(this);
        Terminals = new TerminalStore();
        Terminals.DuplicateRequested += conn => _ = ConnectAsync(conn);
        Snippets = new SnippetStore(DialogService.Instance, () => Settings.HistoryRetentionLimit, SendToActiveTerminal);
        Keys = new KeyManagerStore(Services.KeyStore.KeyStoreService.Instance, DialogService.Instance, Toasts);
        SettingsPage = new SettingsStore(() => Settings, ApplyVisualPreferences, new SyncStore(DialogService.Instance));
        Transfers = new TransferStore();
    }

    /// <summary>
    /// Loads settings synchronously, applies language / theme and creates the singleton. Must run on
    /// the UI thread before the main view is built.
    /// </summary>
    public static AppStore Initialize()
    {
        var settings = DataStore.LoadSettings();
        settings.ResolveColorScheme();

        var store = new AppStore(settings);
        _instance = store;
        ApplyVisualPreferences(settings);
        store.HookSettingsAutoSave(settings);
        return store;
    }

    public TerminalSettings Settings => _settings.Value;
    public HostStore Hosts { get; }
    public TerminalStore Terminals { get; }
    public SnippetStore Snippets { get; }
    public KeyManagerStore Keys { get; }
    public SettingsStore SettingsPage { get; }
    public TransferStore Transfers { get; }
    public ToastStore Toasts { get; } = new();

    public string CurrentPage
    {
        get => _currentPage.Value;
        set => _currentPage.Value = value;
    }

    public void Navigate(string page)
    {
        CurrentPage = page;
        // Command history grows while terminals run, so the command center reloads whenever it opens.
        if (page == Pages.Snippets) _ = Snippets.LoadAsync();
        if (page == Pages.Settings)
        {
            _ = SettingsPage.Sync.InitializeAsync();
            SettingsPage.PrefetchFonts();
        }
    }

    /// <summary>Opens the settings page on a specific section (e.g. the AI assistant settings).</summary>
    public void OpenSettings(string tab)
    {
        SettingsPage.Tab = tab;
        Navigate(Pages.Settings);
    }

    /// <summary>Ctrl+K: jump to the host list and focus its search field.</summary>
    public void FocusHostSearch()
    {
        CurrentPage = Pages.HostList;
        Hosts.RequestSearchFocus();
    }

    /// <summary>Window title mirrors the active terminal tab, e.g. "root@web1 - JxTerminal".</summary>
    public string WindowTitle
    {
        get
        {
            var appName = LocalizationService.Instance["AppName"];
            var tab = Terminals.SelectedTab;
            return tab == null ? appName : $"{tab.Title} - {appName}";
        }
    }

    // ---------------- Settings ----------------

    /// <summary>Applies saved language, accent color and theme to the running application.</summary>
    public static void ApplyVisualPreferences(TerminalSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.Language))
        {
            LocalizationService.Instance.SetLanguage(settings.Language);
        }

        var isDark = !string.Equals(settings.ThemeMode, "Light", StringComparison.OrdinalIgnoreCase);
        try
        {
            ArcTheme.Apply(t =>
            {
                t.Dark(isDark);
                // Arc's default radii (18 / 26 / 34 px) read as bubbly in a dense desktop tool; ~6 / 9 / 12 px.
                t.CornerScale(0.35);
                if (!string.IsNullOrWhiteSpace(settings.AccentColor))
                {
                    try { t.Accent(settings.AccentColor); }
                    catch (Exception ex) { AppLog.Warn($"Invalid accent color '{settings.AccentColor}': {ex.Message}"); }
                }
            });
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Applying theme failed: {ex.Message}");
        }
    }

    /// <summary>Persists settings changes with a short debounce.</summary>
    private void HookSettingsAutoSave(TerminalSettings settings)
    {
        settings.Changed += propertyName =>
        {
            // Cancel + dispose the previous generation so CTS instances don't pile up.
            var old = Interlocked.Exchange(ref _saveCts, new CancellationTokenSource());
            try { old.Cancel(); } catch (ObjectDisposedException) { }
            old.Dispose();

            var token = _saveCts.Token;
            _ = Task.Run(async () =>
            {
                try
                {
                    await Task.Delay(500, token);
                    await DataStore.SaveSettingsAsync(settings);
                }
                catch (OperationCanceledException) { }
                catch (Exception ex) { AppLog.Error($"Saving settings failed: {ex.Message}"); }
            });
        };
    }

    /// <summary>Writes pending settings immediately (window closing / application exit).</summary>
    public void FlushSettings()
    {
        try
        {
            _saveCts.Cancel();
            DataStore.SaveSettings(Settings);
        }
        catch (Exception ex)
        {
            AppLog.Error($"Failed to flush settings: {ex.Message}");
        }
    }

    /// <summary>
    /// Refreshes in-memory state after a cloud restore: the host list is reloaded and, when
    /// <paramref name="restored"/> is true, the settings are replaced and re-applied.
    /// </summary>
    public void ApplySyncedData(bool restored)
    {
        _ = Hosts.LoadAsync();

        if (restored)
        {
            var settings = DataStore.LoadSettings();
            settings.ResolveColorScheme();
            _settings.Value = settings;
            ApplyVisualPreferences(settings);
            HookSettingsAutoSave(settings);
        }
    }

    // ---------------- Connections ----------------

    public async Task ConnectAsync(SavedConnection connection, string? initialCommand = null)
    {
        var connInfo = connection.Clone();
        var settings = Settings;
        var l = LocalizationService.Instance;

        ITerminalSession session;
        try
        {
            if (connInfo.Type == ConnectionType.Local)
            {
                session = new PtyLocalShellSession(
                    string.IsNullOrWhiteSpace(connInfo.ShellPath) ? settings.LocalShellKind : connInfo.ShellPath);
            }
            else if (connInfo.Type == ConnectionType.Telnet)
            {
                session = new TelnetSession(connInfo.Host, connInfo.Port, settings.RemoteEncoding);
            }
            else if (connInfo.Type == ConnectionType.Serial)
            {
                session = new SerialSession(
                    connInfo.SerialPortName,
                    connInfo.BaudRate,
                    connInfo.DataBits,
                    connInfo.Parity,
                    connInfo.StopBits,
                    connInfo.Handshake,
                    settings.RemoteEncoding);
            }
            else
            {
                string password = connInfo.Password;
                if (connInfo.AuthenticationType == SshAuthenticationType.Ask)
                {
                    var target = string.IsNullOrWhiteSpace(connInfo.Username)
                        ? connInfo.Host
                        : $"{connInfo.Username}@{connInfo.Host}";

                    var entered = await DialogService.Instance.ShowPasswordAsync(
                        l["PasswordPromptTitle"],
                        string.Format(l["PasswordPromptMessage"], target));

                    // Cancelled: abort the connection instead of trying an empty password.
                    if (entered == null) return;
                    password = entered;
                }

                string privateKeyContent = "";
                if (connInfo.KeyStoreId.HasValue)
                {
                    var key = Services.KeyStore.KeyStoreService.Instance.GetKey(connInfo.KeyStoreId.Value);
                    if (key == null)
                    {
                        // The stored key was deleted from the key store: fail with a clear message
                        // instead of silently falling back to an empty password.
                        DialogService.Instance.ShowMessage(l["ConnectionFailedTitle"], l["KeyNotFound"]);
                        return;
                    }
                    privateKeyContent = key.PrivateKeyPem;
                }

                session = new SshSession(
                    connInfo.Host,
                    connInfo.Port,
                    connInfo.Username,
                    password,
                    connInfo.AuthenticationType,
                    connInfo.KeyFilePath,
                    connInfo.Passphrase,
                    settings.RemoteEncoding,
                    privateKeyContent)
                {
                    HostKeyVerifier = VerifyHostKey,
                };
            }

            var tab = new TerminalTab(session, settings, connInfo);
            tab.CommandEntered += Services.Terminal.TerminalSuggestionService.Instance.RecordHistory;

            if (!string.IsNullOrWhiteSpace(initialCommand))
            {
                void SendInitial()
                {
                    session.Connected -= SendInitial;
                    _ = Task.Delay(300).ContinueWith(_ => UiThread.Post(() => tab.SendInput(initialCommand + "\n")));
                }

                if (session.IsConnected) SendInitial();
                else session.Connected += SendInitial;
            }

            Terminals.Add(tab);
            CurrentPage = Pages.Terminal;
        }
        catch (Exception ex)
        {
            DialogService.Instance.ShowMessage(l["ConnectionFailedTitle"], $"{l["ConnectionFailed"]}{ex.Message}");
        }
    }

    /// <summary>Asks the user to trust a new or changed SSH host key.</summary>
    private static Task<bool> VerifyHostKey(string hostDisplay, string fingerprint, string? knownFingerprint)
    {
        var l = LocalizationService.Instance;
        var title = knownFingerprint == null ? l["HostKeyNewTitle"] : l["HostKeyChangedTitle"];
        var message = knownFingerprint == null
            ? string.Format(l["HostKeyNewMessage"], hostDisplay, fingerprint)
            : string.Format(l["HostKeyChangedMessage"], hostDisplay, knownFingerprint, fingerprint);

        return DialogService.Instance.ShowConfirmAsync(title, message, l["Trust"], danger: knownFingerprint != null);
    }

    /// <summary>
    /// Sends a command line to the active terminal tab (appending Enter) and brings the terminal page
    /// to front. No-op when no tab exists.
    /// </summary>
    public void SendToActiveTerminal(string command)
    {
        if (string.IsNullOrEmpty(command) || Terminals.SelectedTab is not { } tab) return;
        tab.SendInput(command.EndsWith('\r') || command.EndsWith('\n') ? command : command + "\r");
        CurrentPage = Pages.Terminal;
    }

    /// <summary>Disposes every open session (application exit).</summary>
    public void DisposeSessions()
    {
        foreach (var tab in Terminals.Tabs.ToArray())
        {
            try { tab.Dispose(); } catch { /* shutting down */ }
        }
    }

    // ---------------- Keyboard shortcuts ----------------

    private WindowState _stateBeforeFullScreen = WindowState.Normal;

    /// <summary>
    /// Window-level shortcuts, evaluated before the focused element sees the key. Returns true when
    /// the key was consumed.
    /// </summary>
    public bool HandleShortcut(PhysicalKey key, KeyModifiers modifiers)
    {
        if (modifiers == KeyModifiers.None && key == PhysicalKey.F11)
        {
            ToggleFullScreen();
            return true;
        }

        if (modifiers == KeyModifiers.Control)
        {
            switch (key)
            {
                case PhysicalKey.KeyK:
                    FocusHostSearch();
                    return true;
                case PhysicalKey.Tab:
                case PhysicalKey.PageDown:
                    Terminals.NextTab();
                    return true;
                case PhysicalKey.PageUp:
                    Terminals.PreviousTab();
                    return true;
                case >= PhysicalKey.Digit1 and <= PhysicalKey.Digit9:
                    Terminals.SelectTabByIndex(key - PhysicalKey.Digit1);
                    return true;
            }
            return false;
        }

        if (modifiers == (KeyModifiers.Control | KeyModifiers.Shift))
        {
            switch (key)
            {
                case PhysicalKey.KeyT:
                    CurrentPage = Pages.HostList;
                    return true;
                case PhysicalKey.KeyW:
                    Terminals.CloseCurrent();
                    return true;
                case PhysicalKey.KeyF:
                    Terminals.SelectedTab?.ToggleSearch();
                    return true;
                case PhysicalKey.KeyI when CurrentPage == Pages.Terminal && Terminals.SelectedTab is { } aiTab:
                    aiTab.ToggleAi();
                    return true;
                case PhysicalKey.KeyM when CurrentPage == Pages.Terminal && Terminals.SelectedTab is { } sidebarTab:
                    sidebarTab.ToggleSidebar();
                    return true;
                case PhysicalKey.Tab:
                    Terminals.PreviousTab();
                    return true;
            }
        }

        return false;
    }

    public void ToggleFullScreen()
    {
        if (AppHost.MainWindow is not { } window) return;
        if (window.WindowState == WindowState.FullScreen)
        {
            window.WindowState = _stateBeforeFullScreen == WindowState.FullScreen ? WindowState.Normal : _stateBeforeFullScreen;
        }
        else
        {
            _stateBeforeFullScreen = window.WindowState;
            window.WindowState = WindowState.FullScreen;
        }
    }
}
