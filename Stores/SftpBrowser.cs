using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.Transfer;

namespace JxTerminal.Stores;

/// <summary>
/// SFTP file browser of one SSH tab: remote directory listing, file operations and transfer entry
/// points. Transfers run in the background through <see cref="ITransferService"/>; this store only
/// tracks the ones belonging to its session for the inline progress strip. UI-thread only.
/// </summary>
public sealed class SftpBrowser : IDisposable
{
    private readonly SshSession _session;
    private readonly IDialogService _dialogs;
    private readonly IFilePickerService _pickers;
    private readonly ITransferService _transfers;
    private readonly TerminalSettings? _settings;
    private readonly Action<string>? _openInTerminal;
    private readonly Func<Task<string?>>? _getTerminalCwd;
    private readonly string _sessionTarget;
    private readonly HashSet<TransferItem> _tracked = new();
    private readonly Dictionary<TransferItem, TransferStatus> _lastStatus = new();

    private readonly State<string> _currentPath = new("/");
    private readonly State<string> _pathInput = new("/");
    private readonly State<bool> _isLoading = new(false);
    private readonly State<IReadOnlyList<SftpFileItem>> _files = new(Array.Empty<SftpFileItem>());
    private readonly State<SftpFileItem?> _selected = new(null);
    private readonly State<string> _errorMessage = new("");
    private readonly State<int> _activeTransferCount = new(0);
    private readonly State<double> _overallTransferProgress = new(0);
    private readonly State<bool> _overallTransferIndeterminate = new(true);
    private readonly State<bool> _isDragOver = new(false);

    private int _listGeneration;
    private bool _disposed;

    public SftpBrowser(
        SshSession session,
        IDialogService? dialogs = null,
        IFilePickerService? pickers = null,
        ITransferService? transfers = null,
        TerminalSettings? settings = null,
        Action<string>? openInTerminal = null,
        Func<Task<string?>>? getTerminalCwd = null)
    {
        _session = session;
        _dialogs = dialogs ?? DialogService.Instance;
        _pickers = pickers ?? PlatformFilePickerService.Instance;
        _transfers = transfers ?? TransferService.Instance;
        _settings = settings;
        _openInTerminal = openInTerminal;
        _getTerminalCwd = getTerminalCwd;
        _sessionTarget = $"{session.Username}@{session.Host}";

        _transfers.Transfers.CollectionChanged += OnTransfersCollectionChanged;
        SyncTrackedTransfers();
        UpdateActiveTransfers();
    }

    public string CurrentPath
    {
        get => _currentPath.Value;
        private set
        {
            _currentPath.Value = value;
            _pathInput.Value = value;
        }
    }

    /// <summary>Text of the editable path box; applied with <see cref="NavigateToInputAsync"/>.</summary>
    public string PathInput { get => _pathInput.Value; set => _pathInput.Value = value ?? string.Empty; }

    public Task NavigateToInputAsync() => NavigateToAsync(_pathInput.Peek());
    public bool IsLoading { get => _isLoading.Value; internal set => _isLoading.Value = value; }
    public IReadOnlyList<SftpFileItem> Files { get => _files.Value; internal set => _files.Value = value; }
    public SftpFileItem? Selected { get => _selected.Value; set => _selected.Value = value; }
    public string ErrorMessage { get => _errorMessage.Value; private set => _errorMessage.Value = value; }
    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
    public bool IsDragOver { get => _isDragOver.Value; set => _isDragOver.Value = value; }

    /// <summary>True while the first listing of a directory is loading (nothing to show yet).</summary>
    public bool IsLoadingAndEmpty => IsLoading && Files.Count == 0;

    public bool CanGoUp => CurrentPath != "/";

    public int ActiveTransferCount => _activeTransferCount.Value;
    public bool HasActiveTransfers => ActiveTransferCount > 0;
    public double OverallTransferProgress => _overallTransferProgress.Value;
    public bool OverallTransferIndeterminate => _overallTransferIndeterminate.Value;
    public string ActiveTransferSummary =>
        string.Format(LocalizationService.Instance["ActiveTransfersCountFormat"], ActiveTransferCount);

    public void DismissError() => ErrorMessage = "";

    private void ReportError(string key, string detail)
    {
        var text = string.Format(LocalizationService.Instance[key], detail);
        UiThread.Run(() => ErrorMessage = text);
    }

    // ---------------- Transfer tracking ----------------

    private void OnTransfersCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        SyncTrackedTransfers();
        UpdateActiveTransfers();
    }

    /// <summary>Subscribes to the transfers of this session (the queue is shared by every tab).</summary>
    private void SyncTrackedTransfers()
    {
        var current = _transfers.Transfers.Where(t => t.SessionTarget == _sessionTarget).ToHashSet();
        foreach (var gone in _tracked.Where(t => !current.Contains(t)).ToList())
        {
            gone.Changed -= OnTrackedTransferChanged;
            _tracked.Remove(gone);
            _lastStatus.Remove(gone);
        }
        foreach (var added in current.Where(t => !_tracked.Contains(t)))
        {
            added.Changed += OnTrackedTransferChanged;
            _tracked.Add(added);
        }
    }

    // Raised on the transfer worker thread.
    private void OnTrackedTransferChanged(string propertyName)
    {
        if (propertyName is not (nameof(TransferItem.Status) or nameof(TransferItem.TransferredBytes) or nameof(TransferItem.TotalBytes)))
            return;

        UiThread.Run(() =>
        {
            if (_disposed) return;
            UpdateActiveTransfers();
        });
    }

    private void UpdateActiveTransfers()
    {
        var mine = _transfers.Transfers.Where(t => t.SessionTarget == _sessionTarget).ToList();
        foreach (var item in mine) ReportStatusTransition(item);

        var active = mine.Where(t => t.Status is TransferStatus.Queued or TransferStatus.Running).ToList();
        long totalBytes = 0, transferredBytes = 0;
        foreach (var t in active)
        {
            if (t.TotalBytes <= 0) continue;
            totalBytes += t.TotalBytes;
            transferredBytes += t.TransferredBytes;
        }

        _activeTransferCount.Value = active.Count;
        _overallTransferIndeterminate.Value = totalBytes <= 0;
        _overallTransferProgress.Value = totalBytes > 0
            ? Math.Clamp((double)transferredBytes / totalBytes * 100.0, 0, 100.0)
            : 0;
    }

    /// <summary>Refreshes the listing after an upload into the current folder; surfaces failures.</summary>
    private void ReportStatusTransition(TransferItem item)
    {
        var status = item.Status;
        if (_lastStatus.TryGetValue(item, out var previous) && previous == status) return;
        var known = _lastStatus.ContainsKey(item);
        _lastStatus[item] = status;
        if (!known) return;

        if (status == TransferStatus.Completed && item.Direction == TransferDirection.Upload)
        {
            var parentDir = Path.GetDirectoryName(item.RemotePath)?.Replace('\\', '/') ?? "/";
            if (NormalizePath(parentDir) == NormalizePath(_currentPath.Peek()))
            {
                _ = RefreshAsync();
            }
        }
        else if (status == TransferStatus.Failed)
        {
            ReportError(item.Direction == TransferDirection.Upload ? "SftpUploadFailed" : "SftpDownloadFailed", item.ErrorMessage);
        }
    }

    /// <summary>Cancels every queued or running transfer of this session.</summary>
    public void CancelTransfers()
    {
        var active = _transfers.Transfers
            .Where(t => t.SessionTarget == _sessionTarget && t.Status is TransferStatus.Queued or TransferStatus.Running)
            .ToList();
        foreach (var t in active)
        {
            _transfers.CancelTransfer(t.Id);
        }
    }

    // ---------------- Navigation ----------------

    private static string NormalizePath(string path)
    {
        var p = path.Replace('\\', '/').TrimEnd('/');
        return string.IsNullOrEmpty(p) ? "/" : p;
    }

    internal static string ParentOf(string path)
    {
        var p = NormalizePath(path);
        if (p == "/") return "/";
        var index = p.LastIndexOf('/');
        return index <= 0 ? "/" : p[..index];
    }

    private static string JoinRemote(string dir, string name) => $"{dir.TrimEnd('/')}/{name}";

    /// <summary>A remote entry name must be a single path segment (no separators or traversal).</summary>
    internal static bool IsValidRemoteName(string name)
        => !string.IsNullOrWhiteSpace(name)
           && name != "." && name != ".."
           && name.IndexOf('/') < 0 && name.IndexOf('\\') < 0;

    /// <summary>Follows the terminal's directory (OSC 7 / probe) and refreshes when connected.</summary>
    public void SetCurrentPathFromTerminal(string path, bool autoRefresh = true)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        var clean = NormalizePath(path);
        if (_currentPath.Peek() == clean) return;

        CurrentPath = clean;
        if (autoRefresh && _session.IsConnected)
        {
            _ = RefreshAsync();
        }
    }

    public async Task SyncWithTerminalAsync()
    {
        if (_getTerminalCwd != null)
        {
            var cwd = await _getTerminalCwd();
            if (!string.IsNullOrWhiteSpace(cwd))
            {
                SetCurrentPathFromTerminal(cwd);
                if (NormalizePath(cwd) == _currentPath.Peek() && _files.Peek().Count == 0) await RefreshAsync();
                return;
            }
        }
        await RefreshAsync();
    }

    public async Task RefreshAsync()
    {
        if (_session.SftpClient is not { } client || !_session.IsConnected) return;

        var generation = ++_listGeneration;
        var path = _currentPath.Peek();
        IsLoading = true;
        try
        {
            var items = await Task.Run(() =>
            {
                // SftpClient is not thread-safe: serialize with transfers and other operations.
                _session.SftpLock.Wait();
                try
                {
                    return client.ListDirectory(path)
                        .Where(f => f.Name != ".")
                        .OrderByDescending(f => f.IsDirectory)
                        .ThenBy(f => f.Name, StringComparer.Ordinal)
                        .Select(f => new SftpFileItem(f))
                        .ToList();
                }
                finally
                {
                    _session.SftpLock.Release();
                }
            });

            if (generation != _listGeneration || _disposed) return;
            Files = items;
            ErrorMessage = "";
            if (_selected.Peek() is { } selected && items.All(i => i.Path != selected.Path)) Selected = null;
        }
        catch (Exception ex)
        {
            if (generation == _listGeneration) ReportError("SftpListFailed", ex.Message);
        }
        finally
        {
            if (generation == _listGeneration) IsLoading = false;
        }
    }

    public Task NavigateToAsync(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return Task.CompletedTask;
        CurrentPath = NormalizePath(path.Trim());
        Selected = null;
        return RefreshAsync();
    }

    /// <summary>Opens a directory entry (".." goes to the parent); files are ignored.</summary>
    public Task OpenAsync(SftpFileItem item)
    {
        if (!item.IsDirectory) return Task.CompletedTask;
        return NavigateToAsync(item.Name == ".." ? ParentOf(_currentPath.Peek()) : item.Path);
    }

    public Task NavigateUpAsync() =>
        _currentPath.Peek() == "/" ? Task.CompletedTask : NavigateToAsync(ParentOf(_currentPath.Peek()));

    // ---------------- Terminal / clipboard ----------------

    public void OpenInTerminal(SftpFileItem? item = null)
    {
        var target = item ?? _selected.Peek();
        _openInTerminal?.Invoke(target is { IsDirectory: true } && target.Name != ".." ? target.Path : _currentPath.Peek());
    }

    public void OpenCurrentPathInTerminal() => _openInTerminal?.Invoke(_currentPath.Peek());

    public Task CopyPathAsync(SftpFileItem item) => ClipboardService.SetTextAsync(item.Path);

    public Task CopyNameAsync(SftpFileItem item) => ClipboardService.SetTextAsync(item.Name);

    public Task CopyCurrentPathAsync() => ClipboardService.SetTextAsync(_currentPath.Peek());

    // ---------------- File operations ----------------

    private async Task RunRemoteAsync(string errorKey, Action<Renci.SshNet.SftpClient> action)
    {
        if (_session.SftpClient is not { } client) return;
        try
        {
            IsLoading = true;
            await Task.Run(() =>
            {
                _session.SftpLock.Wait();
                try { action(client); }
                finally { _session.SftpLock.Release(); }
            });
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ReportError(errorKey, ex.Message);
        }
        finally
        {
            IsLoading = false;
        }
    }

    private async Task<string?> PromptNameAsync(string titleKey, string messageKey, string? defaultValue = null)
    {
        var l = LocalizationService.Instance;
        var name = await _dialogs.ShowInputAsync(l[titleKey], l[messageKey], defaultValue: defaultValue);
        if (string.IsNullOrWhiteSpace(name)) return null;
        name = name.Trim();
        if (IsValidRemoteName(name)) return name;

        ReportError("SftpInvalidName", name);
        return null;
    }

    public async Task CreateFolderAsync()
    {
        if (await PromptNameAsync("NewFolder", "PromptFolderName") is not { } name) return;
        var path = JoinRemote(_currentPath.Peek(), name);
        await RunRemoteAsync("SftpMkdirFailed", c => c.CreateDirectory(path));
    }

    public async Task CreateFileAsync()
    {
        if (await PromptNameAsync("NewFile", "PromptFileName") is not { } name) return;
        var path = JoinRemote(_currentPath.Peek(), name);
        await RunRemoteAsync("SftpCreateFileFailed", c =>
        {
            using var stream = c.Create(path);
        });
    }

    public async Task RenameAsync(SftpFileItem item)
    {
        if (item.Name == "..") return;
        if (await PromptNameAsync("RenameItem", "PromptNewName", item.Name) is not { } newName || newName == item.Name) return;
        var target = JoinRemote(_currentPath.Peek(), newName);
        await RunRemoteAsync("SftpRenameFailed", c => c.RenameFile(item.Path, target));
    }

    public async Task DeleteAsync(SftpFileItem item)
    {
        if (item.Name == "..") return;
        var l = LocalizationService.Instance;
        if (!await _dialogs.ShowConfirmAsync(l["DeleteConfirmTitle"], string.Format(l["DeleteConfirmMessage"], item.Name), l["Delete"], danger: true))
            return;

        await RunRemoteAsync("SftpDeleteFailed", c =>
        {
            if (item.IsDirectory) c.DeleteDirectory(item.Path);
            else c.DeleteFile(item.Path);
        });
    }

    // ---------------- Downloads ----------------

    private FolderTransferMode DefaultFolderMode => _settings?.FolderTransferMode ?? FolderTransferMode.TarGz;
    private bool AutoExtract => _settings?.AutoExtractAfterTransfer ?? true;

    /// <summary>Downloads a file (save dialog) or a folder (folder dialog, configured transfer mode).</summary>
    public async Task DownloadAsync(SftpFileItem item)
    {
        if (item.Name == "..") return;
        if (item.IsDirectory)
        {
            await DownloadFolderAsync(item, DefaultFolderMode, AutoExtract);
            return;
        }
        if (_session.SftpClient == null) return;

        try
        {
            var localPath = await _pickers.PickSaveFileAsync(LocalizationService.Instance["DownloadFile"], item.Name);
            if (localPath == null) return;
            _transfers.EnqueueDownload(_session, item.Path, localPath, item.Size);
        }
        catch (Exception ex)
        {
            ReportError("SftpDownloadFailed", ex.Message);
        }
    }

    /// <summary>Compresses a remote file or folder on the server and downloads the archive.</summary>
    public async Task DownloadCompressedAsync(SftpFileItem item, FolderTransferMode mode)
    {
        if (item.Name == "..") return;
        if (item.IsDirectory)
        {
            await DownloadFolderAsync(item, mode, AutoExtract);
            return;
        }
        if (_session.SftpClient == null) return;

        try
        {
            var localDir = await _pickers.PickFolderAsync(LocalizationService.Instance["DownloadFile"]);
            if (localDir == null) return;
            _transfers.EnqueueDownloadFileCompressed(_session, item.Path, localDir, mode, AutoExtract);
        }
        catch (Exception ex)
        {
            ReportError("SftpDownloadFailed", ex.Message);
        }
    }

    /// <summary>Downloads a folder file by file (no server-side archive).</summary>
    public Task DownloadFolderStandardAsync(SftpFileItem item) =>
        item.IsDirectory ? DownloadFolderAsync(item, FolderTransferMode.Standard, false) : Task.CompletedTask;

    private async Task DownloadFolderAsync(SftpFileItem item, FolderTransferMode mode, bool autoExtract)
    {
        if (_session.SftpClient == null) return;
        try
        {
            var localDir = await _pickers.PickFolderAsync(LocalizationService.Instance["DownloadFolder"]);
            if (localDir == null) return;
            _transfers.EnqueueDownloadFolder(_session, item.Path, localDir, mode, autoExtract);
        }
        catch (Exception ex)
        {
            ReportError("SftpDownloadFailed", ex.Message);
        }
    }

    // ---------------- Uploads ----------------

    /// <summary>Picks local files and uploads them into the current folder.</summary>
    public async Task UploadFilesAsync()
    {
        if (_session.SftpClient == null) return;
        try
        {
            var paths = await _pickers.PickFilesAsync(LocalizationService.Instance["UploadFile"], allowMultiple: true);
            await UploadPathsAsync(paths);
        }
        catch (Exception ex)
        {
            ReportError("SftpUploadFailed", ex.Message);
        }
    }

    /// <summary>Picks local files and uploads each as an archive that is extracted on the server.</summary>
    public async Task UploadFilesCompressedAsync(FolderTransferMode mode)
    {
        if (_session.SftpClient == null) return;
        try
        {
            var paths = await _pickers.PickFilesAsync(LocalizationService.Instance["UploadFile"], allowMultiple: true);
            var dir = _currentPath.Peek();
            foreach (var path in paths)
            {
                if (Directory.Exists(path)) _transfers.EnqueueUploadFolder(_session, path, dir, mode, AutoExtract);
                else if (File.Exists(path)) _transfers.EnqueueUploadFileCompressed(_session, path, dir, mode, AutoExtract);
            }
        }
        catch (Exception ex)
        {
            ReportError("SftpUploadFailed", ex.Message);
        }
    }

    /// <summary>Picks a local folder and uploads it; <paramref name="mode"/> null uses the configured mode.</summary>
    public async Task UploadFolderAsync(FolderTransferMode? mode = null)
    {
        if (_session.SftpClient == null) return;
        var effectiveMode = mode ?? DefaultFolderMode;
        var autoExtract = effectiveMode != FolderTransferMode.Standard && AutoExtract;
        try
        {
            var localDir = await _pickers.PickFolderAsync(LocalizationService.Instance["UploadFolder"]);
            if (localDir == null || !Directory.Exists(localDir)) return;
            _transfers.EnqueueUploadFolder(_session, localDir, _currentPath.Peek(), effectiveMode, autoExtract);
        }
        catch (Exception ex)
        {
            ReportError("SftpUploadFailed", ex.Message);
        }
    }

    /// <summary>
    /// Uploads local files and folders (picker results or an OS drag &amp; drop) into the current
    /// folder. Existing remote files are only replaced after confirmation.
    /// </summary>
    public async Task UploadPathsAsync(IEnumerable<string> localPaths)
    {
        if (_session.SftpClient is not { } client) return;
        var l = LocalizationService.Instance;
        var dir = _currentPath.Peek();

        foreach (var localPath in localPaths)
        {
            try
            {
                if (Directory.Exists(localPath))
                {
                    _transfers.EnqueueUploadFolder(_session, localPath, dir, DefaultFolderMode, AutoExtract);
                    continue;
                }
                if (!File.Exists(localPath)) continue;

                var name = Path.GetFileName(localPath);
                var remotePath = JoinRemote(dir, name);
                var exists = await Task.Run(() =>
                {
                    _session.SftpLock.Wait();
                    try
                    {
                        var attr = client.GetAttributes(remotePath);
                        return attr != null && !attr.IsDirectory;
                    }
                    catch { return false; }
                    finally { _session.SftpLock.Release(); }
                });

                if (exists)
                {
                    if (!await _dialogs.ShowConfirmAsync(l["UploadFile"], string.Format(l["OverwriteConfirmMessage"], name)))
                        continue;

                    // Confirmed overwrite: start clean instead of mixing old and new bytes.
                    await Task.Run(() =>
                    {
                        _session.SftpLock.Wait();
                        try { client.DeleteFile(remotePath); }
                        finally { _session.SftpLock.Release(); }
                    });
                }

                _transfers.EnqueueUpload(_session, localPath, dir);
            }
            catch (Exception ex)
            {
                ReportError("SftpUploadFailed", $"{Path.GetFileName(localPath)}: {ex.Message}");
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _transfers.Transfers.CollectionChanged -= OnTransfersCollectionChanged;
        foreach (var item in _tracked) item.Changed -= OnTrackedTransferChanged;
        _tracked.Clear();
    }
}
