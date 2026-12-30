using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.Diagnostics;
using System.IO;
using System.Linq;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Transfer;

namespace JxTerminal.Stores;

/// <summary>
/// Transfer center page state: a filtered, searchable view over the shared transfer queue.
/// The queue is a plain observable collection, so a version counter mirrors its membership changes;
/// per-item progress and status are reactive through <see cref="TransferItem"/> itself.
/// </summary>
public sealed class TransferStore : IDisposable
{
    public const string FilterAll = "All";
    public const string FilterActive = "Active";
    public const string FilterCompleted = "Completed";
    public const string FilterFailed = "Failed";

    public static readonly IReadOnlyList<string> Filters = [FilterAll, FilterActive, FilterCompleted, FilterFailed];

    private readonly ITransferService _service;
    private readonly State<int> _version = new(0);
    private readonly State<string> _searchText = new("");
    private readonly State<string> _filter = new(FilterAll);

    public TransferStore(ITransferService? service = null)
    {
        _service = service ?? TransferService.Instance;
        _service.Transfers.CollectionChanged += OnTransfersChanged;
    }

    public string SearchText { get => _searchText.Value; set => _searchText.Value = value ?? string.Empty; }
    public string Filter { get => _filter.Value; set => _filter.Value = value ?? FilterAll; }

    /// <summary>Snapshot of the whole queue (newest first); reading it subscribes to membership changes.</summary>
    public IReadOnlyList<TransferItem> All
    {
        get
        {
            _ = _version.Value;
            return _service.Transfers.ToArray();
        }
    }

    /// <summary>Transfers matching the active status filter and search text.</summary>
    public IReadOnlyList<TransferItem> FilteredTransfers
    {
        get
        {
            var filter = Filter;
            var search = SearchText.Trim();
            return All.Where(t => MatchesFilter(t, filter) && MatchesSearch(t, search)).ToArray();
        }
    }

    /// <summary>Queued or running transfers across every session (nav badge).</summary>
    public int ActiveCount => All.Count(t => t.Status is TransferStatus.Queued or TransferStatus.Running);

    public bool HasFinished => All.Any(t => t.Status is TransferStatus.Completed or TransferStatus.Failed or TransferStatus.Canceled);

    public static bool MatchesFilter(TransferItem item, string filter) => filter switch
    {
        FilterActive => item.Status is TransferStatus.Running or TransferStatus.Queued,
        FilterCompleted => item.Status == TransferStatus.Completed,
        FilterFailed => item.Status is TransferStatus.Failed or TransferStatus.Canceled,
        _ => true,
    };

    public static bool MatchesSearch(TransferItem item, string search)
    {
        if (string.IsNullOrEmpty(search)) return true;
        return item.FileName.Contains(search, StringComparison.OrdinalIgnoreCase)
            || item.RemotePath.Contains(search, StringComparison.OrdinalIgnoreCase)
            || item.LocalPath.Contains(search, StringComparison.OrdinalIgnoreCase)
            || item.SessionTarget.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Localized label of a transfer status.</summary>
    public static string StatusLabel(TransferStatus status)
    {
        var l = LocalizationService.Instance;
        return status switch
        {
            TransferStatus.Queued => l["Queued"],
            TransferStatus.Running => l["Active"],
            TransferStatus.Completed => l["Completed"],
            TransferStatus.Failed => l["Failed"],
            TransferStatus.Canceled => l["Canceled"],
            _ => status.ToString(),
        };
    }

    public void Cancel(TransferItem item) => _service.CancelTransfer(item.Id);

    public void Retry(TransferItem item) => _service.RetryTransfer(item.Id);

    public void Remove(TransferItem item) => _service.RemoveTransfer(item.Id);

    public void ClearFinished() => _service.ClearFinished();

    /// <summary>Reveals the local file (or folder) of a transfer in the OS file manager.</summary>
    public static void OpenLocalFolder(TransferItem item)
    {
        if (string.IsNullOrWhiteSpace(item.LocalPath)) return;

        try
        {
            var path = item.LocalPath;
            if (File.Exists(path))
            {
                if (OperatingSystem.IsWindows())
                {
                    Process.Start("explorer.exe", $"/select,\"{path}\"");
                    return;
                }
                path = Path.GetDirectoryName(path) ?? path;
            }

            if (Directory.Exists(path))
            {
                if (OperatingSystem.IsWindows()) Process.Start("explorer.exe", path);
                else if (OperatingSystem.IsMacOS()) Process.Start("open", path);
                else Process.Start("xdg-open", path);
            }
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Open transfer folder failed: {ex.Message}");
        }
    }

    private void OnTransfersChanged(object? sender, NotifyCollectionChangedEventArgs e)
        => UiThread.Run(() => _version.Update(v => unchecked(v + 1)));

    public void Dispose() => _service.Transfers.CollectionChanged -= OnTransfersChanged;
}
