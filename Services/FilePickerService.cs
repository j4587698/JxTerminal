using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;

namespace JxTerminal.Services;

/// <summary>Native file / folder pickers returning local paths (empty or null when cancelled).</summary>
public interface IFilePickerService
{
    Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple);
    Task<string?> PickSaveFileAsync(string title, string suggestedFileName);
    Task<string?> PickFolderAsync(string title);
}

/// <summary>
/// <see cref="IFilePickerService"/> backed by the AwAUI platform storage provider of the main window.
/// Pickers must be started from the UI thread.
/// </summary>
public sealed class PlatformFilePickerService : IFilePickerService
{
    public static PlatformFilePickerService Instance { get; } = new();

    private static PlatformServices? Platform =>
        AppHost.MainWindow?.Platform ?? Application.Current?.Platform;

    public async Task<IReadOnlyList<string>> PickFilesAsync(string title, bool allowMultiple)
    {
        if (Platform is not { } platform) return [];
        var result = await platform.Files.PickFilesAsync(new FilePickerOptions { Title = title, AllowMultiple = allowMultiple });
        if (result.Status != PickerStatus.Ok || result.Value is not { } files) return [];

        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            if (!string.IsNullOrEmpty(file.Path)) paths.Add(file.Path);
        }
        return paths;
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedFileName)
    {
        if (Platform is not { } platform) return null;
        var result = await platform.Files.PickSaveFileAsync(new FilePickerOptions { Title = title, SuggestedFileName = suggestedFileName });
        return result.Status == PickerStatus.Ok ? NullIfEmpty(result.Value?.Path) : null;
    }

    public async Task<string?> PickFolderAsync(string title)
    {
        if (Platform is not { } platform) return null;
        var result = await platform.Files.PickFolderAsync(new FilePickerOptions { Title = title });
        return result.Status == PickerStatus.Ok ? NullIfEmpty(result.Value?.Path) : null;
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrEmpty(value) ? null : value;
}
