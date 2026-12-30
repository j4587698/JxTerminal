using System;
using System.Threading.Tasks;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.Sync;

namespace JxTerminal.Stores;

/// <summary>Tone of the server connection status line in the sync settings.</summary>
public enum SyncServerStatus
{
    None,
    Success,
    Warning,
    Error,
}

/// <summary>
/// Cloud sync settings: server address / device name, connection test, account login / register /
/// logout, password change, auto sync and manual "sync now".
/// </summary>
public sealed class SyncStore
{
    private readonly IDialogService _dialogs;
    private readonly SyncService _sync;
    private Task? _initTask;

    private readonly State<string> _serverUrl = new("");
    private readonly State<string> _username = new("");
    private readonly State<string> _password = new("");
    private readonly State<string> _registrationSecret = new("");
    private readonly State<string> _deviceName = new("");
    private readonly State<bool> _isEditingServer = new(false);
    private readonly State<string> _editingServerUrl = new("");
    private readonly State<string> _editingDeviceName = new("");
    private readonly State<bool> _autoSyncEnabled = new(true);
    private readonly State<string> _lastSyncTimeText = new("");
    private readonly State<bool> _isBusy = new(false);
    private readonly State<bool> _isLoggedIn = new(false);
    private readonly State<string> _statusText = new("");
    private readonly State<bool> _isServerConnected = new(false);
    private readonly State<string> _serverStatusText = new("");
    private readonly State<SyncServerStatus> _serverStatus = new(SyncServerStatus.None);
    private readonly State<ChangePasswordDraft?> _changePassword = new(null);

    public SyncStore(IDialogService dialogs, SyncService? sync = null)
    {
        _dialogs = dialogs;
        _sync = sync ?? SyncService.Instance;
        _sync.SyncStatusChanged += key => UiThread.Post(() => StatusText = LocalizationService.Instance[key]);
        _sync.SyncCompleted += result => UiThread.Post(() => ApplySyncResult(result));
    }

    private static LocalizationService L => LocalizationService.Instance;

    // ---------------- State ----------------

    public string ServerUrl { get => _serverUrl.Value; set => _serverUrl.Value = value ?? ""; }
    public string Username { get => _username.Value; set => _username.Value = value ?? ""; }
    public string Password { get => _password.Value; set => _password.Value = value ?? ""; }
    public string RegistrationSecret { get => _registrationSecret.Value; set => _registrationSecret.Value = value ?? ""; }
    public string DeviceName { get => _deviceName.Value; set => _deviceName.Value = value ?? ""; }
    public bool IsEditingServer { get => _isEditingServer.Value; set => _isEditingServer.Value = value; }
    public string EditingServerUrl { get => _editingServerUrl.Value; set => _editingServerUrl.Value = value ?? ""; }
    public string EditingDeviceName { get => _editingDeviceName.Value; set => _editingDeviceName.Value = value ?? ""; }
    public string LastSyncTimeText { get => _lastSyncTimeText.Value; private set => _lastSyncTimeText.Value = value; }
    public bool IsBusy { get => _isBusy.Value; private set => _isBusy.Value = value; }
    public bool IsLoggedIn { get => _isLoggedIn.Value; private set => _isLoggedIn.Value = value; }
    public string StatusText { get => _statusText.Value; private set => _statusText.Value = value; }
    public bool IsServerConnected { get => _isServerConnected.Value; private set => _isServerConnected.Value = value; }
    public string ServerStatusText { get => _serverStatusText.Value; private set => _serverStatusText.Value = value; }
    public SyncServerStatus ServerStatus { get => _serverStatus.Value; private set => _serverStatus.Value = value; }

    /// <summary>Open change-password form; null when the dialog is closed.</summary>
    public ChangePasswordDraft? ChangePassword => _changePassword.Value;

    public bool AutoSyncEnabled
    {
        get => _autoSyncEnabled.Value;
        set
        {
            if (_autoSyncEnabled.Peek() == value) return;
            _autoSyncEnabled.Value = value;
            if (_sync.Config.AutoSyncEnabled == value) return;

            _sync.Config.AutoSyncEnabled = value;
            _ = SaveConfigCoreAsync();
            if (value && IsLoggedIn)
            {
                _ = _sync.SyncNowAsync();
            }
        }
    }

    public bool HasConfiguredServer => !string.IsNullOrWhiteSpace(ServerUrl);
    public bool CanShowServerDisplay => HasConfiguredServer && !IsEditingServer;
    public bool CanShowServerEdit => !HasConfiguredServer || IsEditingServer;
    public bool CanCancelServerEdit => HasConfiguredServer && IsEditingServer;
    public bool CanShowLoggedIn => !IsEditingServer && IsServerConnected && IsLoggedIn;
    public bool CanShowLoginForm => !IsEditingServer && IsServerConnected && !IsLoggedIn;
    public bool CanShowDisconnected => IsEditingServer || !IsServerConnected;

    // ---------------- Initialization ----------------

    /// <summary>Loads the sync configuration once and silently checks the server connection.</summary>
    public Task InitializeAsync() => _initTask ??= InitializeCoreAsync();

    private async Task InitializeCoreAsync()
    {
        await _sync.LoadConfigAsync();
        var config = _sync.Config;
        ServerUrl = config.ServerUrl;
        Username = config.Username;
        DeviceName = config.DeviceName;
        EditingServerUrl = config.ServerUrl;
        EditingDeviceName = string.IsNullOrWhiteSpace(config.DeviceName) ? Environment.MachineName : config.DeviceName;
        _autoSyncEnabled.Value = config.AutoSyncEnabled;
        IsLoggedIn = _sync.IsAuthenticated;
        IsEditingServer = !HasConfiguredServer;
        UpdateLastSyncDisplay();

        if (HasConfiguredServer)
        {
            _ = CheckConnectionSilentlyAsync();
        }
    }

    // ---------------- Server ----------------

    public void StartEditingServer()
    {
        EditingServerUrl = ServerUrl;
        EditingDeviceName = string.IsNullOrWhiteSpace(DeviceName) ? Environment.MachineName : DeviceName;
        IsEditingServer = true;
    }

    public void CancelEditingServer()
    {
        EditingServerUrl = ServerUrl;
        EditingDeviceName = DeviceName;
        IsEditingServer = false;
    }

    public async Task SaveServerAsync()
    {
        if (IsBusy) return;
        var newUrl = EditingServerUrl.Trim();
        if (string.IsNullOrWhiteSpace(newUrl))
        {
            _dialogs.ShowMessage(L["Error"], L["SyncServerUrlEmpty"]);
            return;
        }

        var newDevice = string.IsNullOrWhiteSpace(EditingDeviceName) ? Environment.MachineName : EditingDeviceName.Trim();
        var urlChanged = !string.Equals(newUrl.TrimEnd('/'), ServerUrl.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);

        IsBusy = true;
        try
        {
            if (urlChanged)
            {
                // Switching servers resets the previous session completely.
                await _sync.LogoutAsync();
                IsLoggedIn = false;
                Username = "";
                Password = "";
                RegistrationSecret = "";
                LastSyncTimeText = "";
                IsServerConnected = false;
                SetServerStatus("", SyncServerStatus.None);
            }

            ServerUrl = newUrl.TrimEnd('/');
            DeviceName = newDevice;
            IsEditingServer = false;

            await SaveConfigCoreAsync();
            await TestConnectionCoreAsync(showDialogOnSuccess: false);
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task TestConnectionAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        try
        {
            await SaveConfigCoreAsync();
            await TestConnectionCoreAsync(showDialogOnSuccess: true);
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Checks the server and the session token without showing dialogs.</summary>
    public async Task CheckConnectionSilentlyAsync()
    {
        if (!_sync.IsConfigured)
        {
            IsServerConnected = false;
            return;
        }

        var (ok, error) = await _sync.TestConnectionDetailedAsync();
        if (!ok)
        {
            IsServerConnected = false;
            var errorMsg = !string.IsNullOrEmpty(error) ? L[error] : L["SyncConnectionFailed"];
            SetServerStatus($"{L["SyncConnectionFailed"]} ({errorMsg})", SyncServerStatus.Error);
            return;
        }

        IsServerConnected = true;
        if (IsLoggedIn && !await _sync.ValidateTokenAsync() && !_sync.IsAuthenticated)
        {
            IsLoggedIn = false;
            SetServerStatus($"{L["SyncConnected"]} · {L["SyncAuthInvalid"]}", SyncServerStatus.Warning);
            return;
        }

        SetConnectedStatus();
        if (IsLoggedIn && AutoSyncEnabled)
        {
            _ = _sync.SyncNowAsync();
        }
    }

    private async Task<bool> TestConnectionCoreAsync(bool showDialogOnSuccess)
    {
        SetServerStatus(L["SyncStatusConnecting"], SyncServerStatus.None);
        try
        {
            var (ok, error) = await _sync.TestConnectionDetailedAsync();
            if (!ok)
            {
                IsServerConnected = false;
                var errorMsg = !string.IsNullOrEmpty(error) ? L[error] : L["SyncConnectionFailed"];
                SetServerStatus($"{L["SyncConnectionFailed"]} ({errorMsg})", SyncServerStatus.Error);
                _dialogs.ShowMessage(L["Error"],
                    $"{L["SyncConnectionFailed"]}\n\n{L["SyncServerUrl"]}: {_sync.BaseUrl}\n{L["Error"]}: {errorMsg}");
                return false;
            }

            IsServerConnected = true;
            if (IsLoggedIn && !await _sync.ValidateTokenAsync() && !_sync.IsAuthenticated)
            {
                IsLoggedIn = false;
                SetServerStatus($"{L["SyncConnected"]} · {L["SyncAuthInvalid"]}", SyncServerStatus.Warning);
                _dialogs.ShowMessage(L["Warning"], $"{L["SyncConnected"]}\n\n{L["SyncAuthInvalid"]}");
                return false;
            }

            SetConnectedStatus();
            if (showDialogOnSuccess)
            {
                _dialogs.ShowMessage(L["Success"], $"{L["SyncConnected"]}\n\n{L["SyncServerUrl"]}: {_sync.BaseUrl}");
            }

            if (IsLoggedIn && AutoSyncEnabled)
            {
                _ = _sync.SyncNowAsync();
            }
            return true;
        }
        catch (Exception ex)
        {
            IsServerConnected = false;
            SetServerStatus($"{L["SyncConnectionFailed"]} ({ex.Message})", SyncServerStatus.Error);
            _dialogs.ShowMessage(L["Error"],
                $"{L["SyncConnectionFailed"]}\n\n{L["SyncServerUrl"]}: {_sync.BaseUrl}\n{L["Error"]}: {ex.Message}");
            return false;
        }
    }

    // ---------------- Account ----------------

    /// <summary>Persists the server URL, device name and auto-sync flag (session token and key are kept).</summary>
    public Task SaveConfigAsync() => RunAsync(async () =>
    {
        await SaveConfigCoreAsync();
        StatusText = L["SyncConfigSaved"];
        if (_sync.IsConfigured)
        {
            _ = CheckConnectionSilentlyAsync();
        }
    });

    public Task RegisterAsync() => RunAsync(async () =>
    {
        await SaveConfigCoreAsync();
        var secret = string.IsNullOrWhiteSpace(RegistrationSecret) ? null : RegistrationSecret.Trim();
        var result = await _sync.RegisterAsync(Username, Password, secret);
        OnSignedIn(result.Username);
        await SaveConfigCoreAsync();
        StatusText = L["SyncRegistered"];
        if (AutoSyncEnabled) _ = _sync.SyncNowAsync();
    });

    public Task LoginAsync() => RunAsync(async () =>
    {
        await SaveConfigCoreAsync();
        var result = await _sync.LoginAsync(Username, Password);
        OnSignedIn(result.Username);
        await SaveConfigCoreAsync();
        StatusText = L["SyncLoggedIn"];
        if (AutoSyncEnabled) _ = _sync.SyncNowAsync();
    });

    public Task LogoutAsync() => RunAsync(async () =>
    {
        await _sync.LogoutAsync();
        IsLoggedIn = false;
        Username = "";
        Password = "";
        UpdateLastSyncDisplay();
        StatusText = L["SyncLoggedOut"];
        if (IsServerConnected)
        {
            SetServerStatus(L["SyncConnected"], SyncServerStatus.Success);
        }
    });

    public Task SyncNowAsync() => RunAsync(async () =>
    {
        StatusText = L["SyncStatusSyncing"];
        var result = await _sync.SyncNowAsync();
        ApplySyncResult(result);
        if (!result.Success && string.IsNullOrEmpty(result.Message))
        {
            StatusText = L["SyncFailed"];
        }
    });

    private void OnSignedIn(string username)
    {
        Password = "";
        Username = username;
        IsLoggedIn = true;
        UpdateLastSyncDisplay();
    }

    // ---------------- Change password ----------------

    public void OpenChangePassword()
    {
        if (!IsServerConnected)
        {
            _dialogs.ShowMessage(L["Error"], $"{L["SyncServerDisconnectedPrompt"]}\n\n{L["SyncServerDisconnectedDesc"]}");
            return;
        }

        if (!IsLoggedIn)
        {
            _dialogs.ShowMessage(L["Error"], L["SyncNotLoggedIn"]);
            return;
        }

        _changePassword.Value = new ChangePasswordDraft();
    }

    public void CancelChangePassword() => _changePassword.Value = null;

    public async Task ConfirmChangePasswordAsync()
    {
        if (_changePassword.Peek() is not { } draft || draft.IsBusy) return;

        draft.ErrorMessage = "";
        var error = draft.Validate();
        if (error != null)
        {
            draft.ErrorMessage = L[error];
            return;
        }

        draft.IsBusy = true;
        try
        {
            await _sync.ChangePasswordAsync(draft.CurrentPassword, draft.NewPassword);
            _changePassword.Value = null;
            UpdateLastSyncDisplay();
            _dialogs.ShowMessage(L["Success"], L["SyncChangePasswordSuccess"]);
        }
        catch (Exception ex)
        {
            draft.ErrorMessage = L[ex.Message];
        }
        finally
        {
            draft.IsBusy = false;
        }
    }

    // ---------------- Helpers ----------------

    private void SetConnectedStatus() => SetServerStatus(
        IsLoggedIn ? $"{L["SyncConnected"]} · {L["SyncLoggedInAs"]} ({Username})" : L["SyncConnected"],
        SyncServerStatus.Success);

    private void SetServerStatus(string text, SyncServerStatus status)
    {
        ServerStatusText = text;
        ServerStatus = status;
    }

    private void ApplySyncResult(SyncResult result)
    {
        UpdateLastSyncDisplay();
        if (result.Success)
        {
            StatusText = result.Action switch
            {
                SyncActionTaken.Pushed => L["SyncPushed"],
                SyncActionTaken.Pulled => L["SyncPulled"],
                _ => L["SyncUpToDate"],
            };
        }
        else if (!string.IsNullOrEmpty(result.Message))
        {
            StatusText = $"{L["SyncFailed"]}: {L[result.Message]}";
        }
    }

    private void UpdateLastSyncDisplay()
    {
        var last = _sync.Config.LastSyncTime;
        LastSyncTimeText = last.HasValue
            ? $"{L["LastSyncTime"]}: {last.Value.ToLocalTime():yyyy-MM-dd HH:mm:ss}"
            : $"{L["LastSyncTime"]}: {L["NeverSynced"]}";
    }

    private SyncConfig BuildConfig() => new()
    {
        ServerUrl = ServerUrl.Trim(),
        Username = Username.Trim(),
        DeviceName = DeviceName.Trim(),
        Token = _sync.Config.Token,
        TokenExpiresAt = _sync.Config.TokenExpiresAt,
        EncryptedSyncKey = _sync.Config.EncryptedSyncKey,
        AutoSyncEnabled = AutoSyncEnabled,
        LastSyncTime = _sync.Config.LastSyncTime,
    };

    private Task SaveConfigCoreAsync() => _sync.SaveConfigAsync(BuildConfig());

    private async Task RunAsync(Func<Task> action)
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusText = "";
        try
        {
            await action();
        }
        catch (Exception ex)
        {
            _dialogs.ShowMessage(L["Error"], $"{L["SyncFailed"]}: {L[ex.Message]}");
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Form state of the "change sync password" dialog.</summary>
public sealed class ChangePasswordDraft
{
    private readonly State<string> _currentPassword = new("");
    private readonly State<string> _newPassword = new("");
    private readonly State<string> _confirmPassword = new("");
    private readonly State<string> _errorMessage = new("");
    private readonly State<bool> _isBusy = new(false);

    public string CurrentPassword { get => _currentPassword.Value; set => _currentPassword.Value = value ?? ""; }
    public string NewPassword { get => _newPassword.Value; set => _newPassword.Value = value ?? ""; }
    public string ConfirmPassword { get => _confirmPassword.Value; set => _confirmPassword.Value = value ?? ""; }
    public string ErrorMessage { get => _errorMessage.Value; set => _errorMessage.Value = value ?? ""; }
    public bool IsBusy { get => _isBusy.Value; set => _isBusy.Value = value; }

    /// <summary>Returns the localization key of the first validation error, or null when the form is valid.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(CurrentPassword)) return "SyncErrorCurrentPasswordIncorrect";
        if (string.IsNullOrWhiteSpace(NewPassword) || NewPassword.Length < 6) return "SyncErrorPasswordTooShort";
        if (NewPassword != ConfirmPassword) return "SyncPasswordMismatch";
        return null;
    }
}
