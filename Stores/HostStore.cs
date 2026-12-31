using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.Platform;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.ImportExport;
using DialogService = JxTerminal.Services.Dialog.DialogService;

namespace JxTerminal.Stores;

/// <summary>A group as rendered by the host list after search / protocol filtering.</summary>
public sealed record HostGroupView(ConnectionGroup Group, IReadOnlyList<SavedConnection> Connections);

/// <summary>Saved connections grouped by folder, plus host-list filters and the connection editor state.</summary>
public sealed class HostStore
{
    private readonly AppStore _app;
    private readonly State<IReadOnlyList<ConnectionGroup>> _groups = new(Array.Empty<ConnectionGroup>());
    // Bumped whenever a group's connection collection is mutated in place.
    private readonly State<int> _revision = new(0);
    private readonly State<string> _searchText = new("");
    private readonly State<Guid?> _selectedGroupId = new(null);
    private readonly State<ConnectionType?> _protocolFilter = new(null);
    private readonly State<ConnectionDraft?> _editor = new(null);
    private readonly State<int> _searchFocusRequest = new(0);
    private readonly State<bool> _isLoaded = new(false);

    public HostStore(AppStore app)
    {
        _app = app;
    }

    public IReadOnlyList<ConnectionGroup> Groups
    {
        get
        {
            _ = _revision.Value;
            return _groups.Value;
        }
    }

    public bool IsLoaded => _isLoaded.Value;

    public string SearchText
    {
        get => _searchText.Value;
        set => _searchText.Value = value ?? string.Empty;
    }

    /// <summary>Selected group in the side tree; null shows all hosts.</summary>
    public Guid? SelectedGroupId
    {
        get => _selectedGroupId.Value;
        set => _selectedGroupId.Value = value;
    }

    public ConnectionType? ProtocolFilter
    {
        get => _protocolFilter.Value;
        set => _protocolFilter.Value = value;
    }

    /// <summary>The open add / edit connection form, or null when the editor is closed.</summary>
    public ConnectionDraft? Editor
    {
        get => _editor.Value;
        private set => _editor.Value = value;
    }

    /// <summary>Incremented by Ctrl+K; the host list focuses its search box when it changes.</summary>
    public int SearchFocusRequest => _searchFocusRequest.Value;

    public void RequestSearchFocus() => _searchFocusRequest.Update(v => v + 1);

    private int _consumedSearchFocus;

    /// <summary>True once per new focus request, so remounting the page does not steal focus again.</summary>
    public bool TryConsumeSearchFocus(int request)
    {
        if (request <= _consumedSearchFocus) return false;
        _consumedSearchFocus = request;
        return true;
    }

    public int TotalConnections => Groups.Sum(g => g.Connections.Count);

    /// <summary>Groups and connections that match the current group / protocol / search filters.</summary>
    public IReadOnlyList<HostGroupView> DisplayGroups
    {
        get
        {
            var groups = Groups;
            var selectedId = SelectedGroupId;
            var typeFilter = ProtocolFilter;
            var search = SearchText.Trim();

            var result = new List<HostGroupView>();
            foreach (var group in groups)
            {
                if (selectedId.HasValue && group.Id != selectedId.Value) continue;

                IEnumerable<SavedConnection> matching = group.Connections;
                if (typeFilter.HasValue)
                    matching = matching.Where(c => c.Type == typeFilter.Value);
                if (search.Length > 0)
                    matching = matching.Where(c =>
                        c.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        c.Host.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                        c.Username.Contains(search, StringComparison.OrdinalIgnoreCase));

                var list = matching.ToList();
                if (list.Count > 0) result.Add(new HostGroupView(group, list));
            }
            return result;
        }
    }

    // ---------------- Loading & saving ----------------

    public async Task LoadAsync()
    {
        try
        {
            var loaded = await DataStore.LoadConnectionsAsync();
            UiThread.Run(() =>
            {
                _groups.Value = loaded.ToList();
                if (_selectedGroupId.Peek() is { } id && !loaded.Any(g => g.Id == id))
                    _selectedGroupId.Value = null;
                _revision.Update(v => v + 1);
                _isLoaded.Value = true;
            });
            _ = PingAllAsync();

            if (DataStore.ConnectionsLoadFailed)
            {
                var l = LocalizationService.Instance;
                DialogService.Instance.ShowMessage(l["Warning"], l["ConnectionsFileCorrupt"]);
            }
        }
        catch (Exception ex)
        {
            AppLog.Error($"LoadConnections failed: {ex.Message}");
        }
    }

    private void Changed()
    {
        _revision.Update(v => v + 1);
        _ = SaveAsync();
    }

    private async Task SaveAsync()
    {
        try
        {
            await DataStore.SaveConnectionsAsync(_groups.Peek());
        }
        catch (Exception ex)
        {
            AppLog.Error($"SaveConnections failed: {ex.Message}");
        }
    }

    private ConnectionGroup GetOrCreateGroup(string name)
    {
        var group = _groups.Peek().FirstOrDefault(g => g.Name == name);
        if (group == null)
        {
            group = new ConnectionGroup(name);
            _groups.Value = [.. _groups.Peek(), group];
        }
        return group;
    }

    // ---------------- Groups ----------------

    public async Task AddGroupAsync()
    {
        var l = LocalizationService.Instance;
        var name = await DialogService.Instance.ShowInputAsync(l["CreateGroupTitle"], l["GroupNamePlaceholder"]);
        CreateGroup(name?.Trim() ?? "");
    }

    public void CreateGroup(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || _groups.Peek().Any(g => g.Name == name)) return;
        _groups.Value = [.. _groups.Peek(), new ConnectionGroup(name)];
        Changed();
    }

    public async Task DeleteGroupAsync(ConnectionGroup group)
    {
        if (!_groups.Peek().Contains(group)) return;

        var l = LocalizationService.Instance;
        if (!await DialogService.Instance.ShowConfirmAsync(
                l["DeleteConfirmTitle"],
                string.Format(l["DeleteConfirmMessage"], group.Name),
                l["Delete"],
                danger: true))
        {
            return;
        }

        _groups.Value = _groups.Peek().Where(g => !ReferenceEquals(g, group)).ToList();
        if (_selectedGroupId.Peek() == group.Id) _selectedGroupId.Value = null;
        Changed();
    }

    // ---------------- Connections ----------------

    private IReadOnlyList<string> GroupNames()
    {
        var names = _groups.Peek().Select(g => g.Name).ToList();
        return names.Count > 0 ? names : ["Default"];
    }

    public void AddConnection()
    {
        var preferred = _groups.Peek().FirstOrDefault(g => g.Id == _selectedGroupId.Peek())?.Name;
        Editor = ConnectionDraft.CreateNew(GroupNames(), preferred);
    }

    public void EditConnection(SavedConnection connection)
    {
        Editor = ConnectionDraft.FromExisting(connection, GroupNames());
    }

    public void CancelEdit() => Editor = null;

    public void SaveEditor()
    {
        if (_editor.Peek() is not { } draft || !draft.CanSave) return;
        Editor = null;
        HandleConnectionResult(draft.ToConnection());
    }

    public void HandleConnectionResult(SavedConnection result)
    {
        // Remove the previous version (it may move to another group).
        foreach (var group in _groups.Peek())
        {
            var existing = group.Connections.FirstOrDefault(c => c.Id == result.Id);
            if (existing != null)
            {
                group.Connections.Remove(existing);
                break;
            }
        }

        GetOrCreateGroup(result.GroupName).Connections.Add(result);
        Changed();
        _ = PingAsync(result);
    }

    public async Task DeleteConnectionAsync(SavedConnection connection)
    {
        var group = _groups.Peek().FirstOrDefault(g => g.Connections.Contains(connection));
        if (group == null) return;

        var l = LocalizationService.Instance;
        if (!await DialogService.Instance.ShowConfirmAsync(
                l["DeleteConfirmTitle"],
                string.Format(l["DeleteConfirmMessage"], connection.Name),
                l["Delete"],
                danger: true))
        {
            return;
        }

        group.Connections.Remove(connection);
        Changed();
    }

    public void DuplicateConnection(SavedConnection connection)
    {
        var copy = connection.Duplicate();
        GetOrCreateGroup(copy.GroupName).Connections.Add(copy);
        Changed();
    }

    public Task ConnectAsync(SavedConnection connection) => _app.ConnectAsync(connection);

    public Task QuickConnectLocalAsync() => _app.ConnectAsync(new SavedConnection
    {
        Name = LocalizationService.Instance["QuickLocal"],
        Type = ConnectionType.Local
    });

    // ---------------- Import / export ----------------

    public async Task ExportConnectionsAsync(PlatformServices platform)
    {
        var l = LocalizationService.Instance;
        try
        {
            var result = await platform.Files.PickSaveFileAsync(new FilePickerOptions
            {
                Title = l["ExportConnections"],
                SuggestedFileName = "jxterminal-connections.json",
            });
            if (result.Status != PickerStatus.Ok || result.Value?.Path is not { Length: > 0 } path) return;

            await ImportExportService.Instance.ExportConnectionsAsync(path, _groups.Peek());
            _app.Toasts.Show(l["Success"], l["ExportSuccess"], AwA.Arc.ToastTone.Success);
        }
        catch (Exception ex)
        {
            AppLog.Error($"ExportConnections failed: {ex.Message}");
            DialogService.Instance.ShowMessage(l["Error"], string.Format(l["ExportFailed"], ex.Message));
        }
    }

    public async Task ImportConnectionsAsync(PlatformServices platform)
    {
        var l = LocalizationService.Instance;
        try
        {
            var result = await platform.Files.PickFilesAsync(new FilePickerOptions
            {
                Title = l["ImportConnections"],
                AllowMultiple = false,
            });
            if (result.Status != PickerStatus.Ok || result.Value is not { Count: > 0 } files || files[0].Path is not { Length: > 0 } path) return;

            var imported = await ImportExportService.Instance.ImportConnectionsAsync(path);

            int total = 0;
            int decryptFailed = 0;
            foreach (var g in imported)
            {
                // Regenerate IDs so importing the same file twice cannot produce duplicate identities.
                foreach (var c in g.Connections)
                {
                    c.Id = Guid.NewGuid();
                    total++;
                    if (c.PasswordDecryptFailed) decryptFailed++;
                }

                var existing = _groups.Peek().FirstOrDefault(x => x.Name == g.Name);
                if (existing == null)
                {
                    _groups.Value = [.. _groups.Peek(), g];
                }
                else
                {
                    foreach (var c in g.Connections) existing.Connections.Add(c);
                }
            }
            Changed();
            _app.Toasts.Show(l["Success"], string.Format(l["ImportSuccess"], total), AwA.Arc.ToastTone.Success);

            // Passwords were encrypted with the origin machine's master key; on another machine they
            // cannot be decrypted.
            if (decryptFailed > 0)
            {
                DialogService.Instance.ShowMessage(l["Warning"], string.Format(l["ImportPasswordsLost"], decryptFailed));
            }
            _ = PingAllAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error($"ImportConnections failed: {ex.Message}");
            DialogService.Instance.ShowMessage(l["Error"], string.Format(l["ImportFailed"], ex.Message));
        }
    }

    public async Task ImportSshConfigAsync(PlatformServices platform)
    {
        var l = LocalizationService.Instance;
        try
        {
            var defaultSshConfig = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".ssh", "config");

            string content = "";
            if (File.Exists(defaultSshConfig))
            {
                content = await File.ReadAllTextAsync(defaultSshConfig);
            }
            else
            {
                var result = await platform.Files.PickFilesAsync(new FilePickerOptions
                {
                    Title = l["ImportSshConfig"],
                    AllowMultiple = false,
                });
                if (result.Status == PickerStatus.Ok && result.Value is { Count: > 0 } files && files[0].Path is { Length: > 0 } path)
                {
                    content = await File.ReadAllTextAsync(path);
                }
            }

            if (string.IsNullOrWhiteSpace(content)) return;

            var connections = ImportExportService.Instance.ParseOpenSshConfig(content);
            if (connections.Count == 0) return;

            var group = GetOrCreateGroup("SSH Config");
            foreach (var c in connections)
            {
                c.Id = Guid.NewGuid();
                c.GroupName = group.Name;
                group.Connections.Add(c);
            }
            Changed();
            _app.Toasts.Show(l["Success"], string.Format(l["ImportSuccess"], connections.Count), AwA.Arc.ToastTone.Success);
            _ = PingAllAsync();
        }
        catch (Exception ex)
        {
            AppLog.Error($"ImportSshConfig failed: {ex.Message}");
            DialogService.Instance.ShowMessage(l["Error"], string.Format(l["ImportFailed"], ex.Message));
        }
    }

    // ---------------- Latency probes ----------------

    public async Task PingAllAsync()
    {
        var connections = _groups.Peek()
            .SelectMany(g => g.Connections)
            .Where(c => c.CanPing)
            .Distinct()
            .ToList();
        if (connections.Count == 0) return;

        using var semaphore = new SemaphoreSlim(6);
        await Task.WhenAll(connections.Select(async conn =>
        {
            await semaphore.WaitAsync();
            try
            {
                await PingAsync(conn);
            }
            finally
            {
                semaphore.Release();
            }
        }));
    }

    public async Task PingAsync(SavedConnection connection)
    {
        if (!connection.CanPing) return;

        connection.PingStatus = PingStatus.Pinging;
        var latency = await Services.Network.PingService.MeasureLatencyAsync(connection.Host, connection.Port);
        if (latency.HasValue)
        {
            connection.PingMs = latency.Value;
            connection.PingStatus = PingStatus.Success;
        }
        else
        {
            connection.PingMs = null;
            connection.PingStatus = PingStatus.Timeout;
        }
    }
}
