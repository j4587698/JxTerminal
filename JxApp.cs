using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;
using AwAUI.Platform;
using AwAUI.UI;
using JxTerminal.Services;
using JxTerminal.Services.CommandLine;
using JxTerminal.Services.Sync;
using JxTerminal.Stores;
using JxTerminal.Ui.Shell;

namespace JxTerminal;

/// <summary>
/// Application entry: prepares the reactive dispatcher and stores, then hosts the
/// <see cref="MainShell"/> markup component in the main window.
/// </summary>
public sealed class JxApp : Application
{
    private AppStore? _store;
    private IDisposable? _titleEffect;

    public override void Initialize()
    {
        // Dot as the decimal separator everywhere (persisted numbers, terminal sizes).
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.InvariantCulture;

        // Global stores are created before any UI root exists: give them the UI dispatcher so
        // writes from sessions / ping probes / sync are marshalled to the UI thread.
        if (Lifetime?.PlatformBackend?.Dispatcher is { } dispatcher)
        {
            Reactive.DefaultDispatcher = dispatcher;
            Reactive.CurrentThreadDispatcher ??= dispatcher;
        }

        // Pre-load sync configuration & decrypt the sync key so SecurityService can decrypt
        // credentials that were synced with the account's sync key.
        try
        {
            Task.Run(() => SyncService.Instance.LoadConfigAsync()).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Sync config pre-load failed: {ex.Message}");
        }

        // Settings are loaded synchronously BEFORE the window is created.
        _store = AppStore.Initialize();

        _ = Task.Run(async () =>
        {
            try { await AppStore.Instance.Keys.LoadAsync(); }
            catch (Exception ex) { AppLog.Warn($"Loading key store failed: {ex.Message}"); }
        });
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (Lifetime is not DesktopApplicationLifetime desktop || _store is not { } store) return;

        var options = ApplyMainWindowDefaults(new WindowOptions
        {
            Title = LocalizationService.Instance["AppName"],
            Size = new Size(1280, 800),
            MinWidth = 900,
            MinHeight = 560,
            Icon = LoadIcon(),
            StartupLocation = WindowStartupLocation.CenterScreen,
            // The app draws its own title bar (AppTitleBar) but keeps the native frame: snap, shadow, resize.
            Decorations = WindowDecorations.ExtendClientArea,
        });

        var window = new Window(options) { Content = new MainShell { Store = store } };
        desktop.MainWindow = window;
        AppHost.MainWindow = window;

        // Window title follows the active terminal tab.
        _titleEffect = Reactive.Effect(() => window.Title = store.WindowTitle);

        _ = store.Hosts.LoadAsync();

        SyncService.Instance.SnapshotApplied += () => UiThread.Post(() => store.ApplySyncedData(restored: true));

        // Startup auto-sync in the background, if enabled.
        _ = Task.Run(async () =>
        {
            try
            {
                if (SyncService.Instance.IsAuthenticated && SyncService.Instance.Config.AutoSyncEnabled)
                {
                    await SyncService.Instance.SyncNowAsync();
                }
            }
            catch (Exception ex)
            {
                AppLog.Warn($"Startup auto-sync failed: {ex.Message}");
            }
        });

        window.Closing += () =>
        {
            store.FlushSettings();
            return true;
        };

        // Subsequent CLI launches (bastion, terminal) forward their arguments here so they open as
        // a tab in this window instead of a new process.
        SingleInstanceService.StartServer(incomingArgs =>
        {
            SingleInstanceService.BringWindowToFront(window);
            _ = ConnectFromCommandLineAsync(store, incomingArgs);
        });

        // Connection requested via the initial CLI arguments (PuTTY / OpenSSH syntax).
        if (desktop.Args is { Length: > 0 } launchArgs && CommandLineParser.Parse(launchArgs).HasConnection)
        {
            void OnOpened(Window w)
            {
                w.Opened -= OnOpened;
                _ = ConnectFromCommandLineAsync(store, launchArgs);
            }

            window.Opened += OnOpened;
        }
    }

    public override void OnExit(int exitCode)
    {
        _titleEffect?.Dispose();
        _store?.FlushSettings();
        SingleInstanceService.StopServer();
        _store?.DisposeSessions();
    }

    private static async Task ConnectFromCommandLineAsync(AppStore store, string[] args)
    {
        try
        {
            var options = CommandLineParser.Parse(args);
            if (!options.HasConnection) return;

            var groups = await DataStore.LoadConnectionsAsync();
            var target = CommandLineParser.ResolveConnection(options, groups);
            if (target != null)
            {
                await UiThread.InvokeAsync(() => store.ConnectAsync(target, options.InitialCommand));
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"Command line connection failed: {ex.Message}");
        }
    }

    private static Bitmap? LoadIcon()
    {
        try
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("JxTerminal.Assets.jxterminal.png");
            if (stream == null) return null;
            using var buffer = new MemoryStream();
            stream.CopyTo(buffer);
            return ImageDecoder.Decode(buffer.ToArray());
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Loading window icon failed: {ex.Message}");
            return null;
        }
    }
}
