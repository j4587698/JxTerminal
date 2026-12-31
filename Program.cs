using System;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI.Desktop;

namespace JxTerminal;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        // Enable legacy code pages (GBK, GB18030, Big5, Shift-JIS, ...) used by the
        // configurable session encodings; without this they silently fall back to UTF-8.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        // Surface background failures in the log instead of losing them silently.
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Services.AppLog.Error($"Unhandled: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Services.AppLog.Error($"Unobserved task: {e.Exception}");
            e.SetObserved();
        };

        // If invoked with arguments (e.g. from a bastion host or the CLI), try to forward them to a
        // running instance so they open as a new tab instead of a new window.
        if (args is { Length: > 0 } && TryForwardToRunningInstance(args))
        {
            return 0;
        }

        try
        {
            ArcControls.Register();
            AwA.Arc.Terminal.ArcTerminalControls.Register();
            return AwAppBuilder.Create()
#if DEBUG
                // DevTools only ships in Debug builds: F12 picks elements, Ctrl+Shift+I toggles the panel.
                .UseDevToolsPanel()
#endif
                .UseArcTheme()
                .Run<JxApp>(args);
        }
        catch (Exception ex)
        {
            // Crash log belongs in the app data root, next to the other diagnostics.
            try
            {
                System.IO.File.WriteAllText(
                    System.IO.Path.Combine(Services.PathConfig.AppDataRoot, "crash.log"),
                    ex.ToString());
            }
            catch { /* nothing more we can do */ }
            throw;
        }
    }

    private static bool TryForwardToRunningInstance(string[] args)
    {
        var options = Services.CommandLine.CommandLineParser.Parse(args);
        if (!options.HasConnection || options.ForceNewWindow) return false;

        bool shouldReuse = options.ForceReuseWindow;
        if (!shouldReuse)
        {
            try
            {
                shouldReuse = Services.DataStore.LoadSettings().ReuseWindowForCommandLine;
            }
            catch
            {
                shouldReuse = true;
            }
        }

        return shouldReuse && Services.CommandLine.SingleInstanceService
            .TrySendArgsToExistingInstanceAsync(args, timeoutMs: 1000)
            .GetAwaiter()
            .GetResult();
    }
}
