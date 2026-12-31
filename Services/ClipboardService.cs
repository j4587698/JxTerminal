using System;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace JxTerminal.Services;

public static class ClipboardService
{
    private static PlatformServices? Platform =>
        AppHost.MainWindow?.Platform ?? Application.Current?.Platform;

    public static async Task SetTextAsync(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        try
        {
            await UiThread.InvokeAsync(async () =>
            {
                if (Platform is { } platform)
                {
                    return await platform.Clipboard.SetTextAsync(text);
                }
                return false;
            });
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to set clipboard text: {ex.Message}");
        }
    }

    public static async Task<string?> GetTextAsync()
    {
        try
        {
            return await UiThread.InvokeAsync(async () =>
                Platform is { } platform ? await platform.Clipboard.GetTextAsync() : null);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Failed to read clipboard text: {ex.Message}");
            return null;
        }
    }
}
