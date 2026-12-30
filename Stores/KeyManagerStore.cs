using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI.Platform;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.KeyStore;

namespace JxTerminal.Stores;

/// <summary>
/// SSH key manager page: generate, import, inspect, export and delete keys held by
/// <see cref="IKeyStoreService"/>. UI-thread only.
/// </summary>
public sealed class KeyManagerStore
{
    private readonly IKeyStoreService _keyStore;
    private readonly IDialogService _dialogs;
    private readonly ToastStore? _toasts;

    // KeyStoreService exposes a plain ObservableCollection; this counter makes readers of Keys
    // re-render after every change made through this store.
    private readonly State<int> _revision = new(0);
    private readonly State<string> _searchText = new("");
    private readonly State<Guid?> _selectedId = new(null);

    public KeyManagerStore(IKeyStoreService keyStore, IDialogService dialogs, ToastStore? toasts = null)
    {
        _keyStore = keyStore;
        _dialogs = dialogs;
        _toasts = toasts;
    }

    private static LocalizationService L => LocalizationService.Instance;

    public async Task LoadAsync()
    {
        await _keyStore.LoadKeysAsync();
        await UiThread.InvokeAsync(Touch);
    }

    private void Touch() => _revision.Update(v => unchecked(v + 1));

    public IReadOnlyList<KeyItem> Keys
    {
        get
        {
            _ = _revision.Value;
            return _keyStore.Keys.ToList();
        }
    }

    public string SearchText
    {
        get => _searchText.Value;
        set => _searchText.Value = value ?? string.Empty;
    }

    public IReadOnlyList<KeyItem> FilteredKeys
    {
        get
        {
            var keys = Keys;
            var query = SearchText.Trim();
            if (query.Length == 0) return keys;
            return keys.Where(k => k.Name.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                   k.Fingerprint.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                                   k.DisplayType.Contains(query, StringComparison.OrdinalIgnoreCase))
                       .ToList();
        }
    }

    /// <summary>The key shown in the detail panel: the explicit selection, or the first visible key.</summary>
    public KeyItem? SelectedKey
    {
        get
        {
            var visible = FilteredKeys;
            var id = _selectedId.Value;
            return visible.FirstOrDefault(k => k.Id == id) ?? visible.FirstOrDefault();
        }
    }

    public void Select(KeyItem key) => _selectedId.Value = key.Id;

    // ---------------- Create ----------------

    /// <summary>One-click generation: ECDSA P-256 (compact, supported by the built-in crypto stack and SSH.NET).</summary>
    public Task GenerateKeyAsync() => GenerateAsync(KeyType.ECDSA, "id_ecdsa");

    public Task GenerateRsaKeyAsync() => GenerateAsync(KeyType.RSA4096, "id_rsa_4096");

    private async Task GenerateAsync(KeyType type, string defaultName)
    {
        var name = await _dialogs.ShowInputAsync(L["GenerateKeyTitle"], L["PromptKeyName"], defaultValue: defaultName);
        if (string.IsNullOrWhiteSpace(name)) return;

        try
        {
            var key = await _keyStore.GenerateKeyAsync(name.Trim(), type);
            await UiThread.InvokeAsync(() =>
            {
                _selectedId.Value = key.Id;
                Touch();
            });
        }
        catch (Exception ex)
        {
            AppLog.Error($"GenerateKey failed: {ex.Message}");
            _dialogs.ShowMessage(L["Error"], ex.Message);
        }
    }

    /// <summary>Imports a private key file; falls back to pasting the key when the platform has no file picker.</summary>
    public async Task ImportKeyAsync(PlatformServices platform)
    {
        var result = await platform.Files.PickFilesAsync(new FilePickerOptions
        {
            Title = L["ImportKeyTitle"],
            AllowMultiple = false,
        });
        if (result.Status is PickerStatus.Unsupported or PickerStatus.Failed)
        {
            await ImportKeyFromTextAsync();
            return;
        }
        if (result.Status != PickerStatus.Ok || result.Value is not { Count: > 0 } files || files[0].Path is not { Length: > 0 } path) return;

        try
        {
            var content = await File.ReadAllTextAsync(path);
            await ImportAsync(Path.GetFileNameWithoutExtension(path), content);
        }
        catch (Exception ex)
        {
            AppLog.Error($"ImportKey failed: {ex.Message}");
            _dialogs.ShowMessage(L["Error"], ex.Message);
        }
    }

    /// <summary>Imports a pasted private key (PEM / OpenSSH text).</summary>
    public async Task ImportKeyFromTextAsync()
    {
        var pem = await _dialogs.ShowInputAsync(L["ImportKeyTitle"], L["PastePrivateKeyPrompt"]);
        if (string.IsNullOrWhiteSpace(pem)) return;

        try
        {
            await ImportAsync("imported_key", pem);
        }
        catch (Exception ex)
        {
            AppLog.Error($"ImportKey failed: {ex.Message}");
            _dialogs.ShowMessage(L["Error"], ex.Message);
        }
    }

    public async Task<KeyItem> ImportAsync(string name, string privateKeyContent)
    {
        var key = await _keyStore.ImportKeyAsync(name, privateKeyContent);
        await UiThread.InvokeAsync(() =>
        {
            _selectedId.Value = key.Id;
            Touch();
        });
        return key;
    }

    // ---------------- Inspect / export ----------------

    public async Task CopyPublicKeyAsync(KeyItem key)
    {
        if (string.IsNullOrEmpty(key.PublicKeyOpenSsh)) return;
        await ClipboardService.SetTextAsync(key.PublicKeyOpenSsh);
        _toasts?.Show(L["Copied"], L["PublicKeyCopied"], ToastTone.Success);
    }

    public async Task CopyFingerprintAsync(KeyItem key)
    {
        if (string.IsNullOrEmpty(key.Fingerprint)) return;
        await ClipboardService.SetTextAsync(key.Fingerprint);
        _toasts?.Show(L["Copied"], L["FingerprintCopied"], ToastTone.Success);
    }

    public async Task ExportPrivateKeyAsync(KeyItem key, PlatformServices platform)
    {
        if (string.IsNullOrEmpty(key.PrivateKeyPem)) return;

        if (!await _dialogs.ShowConfirmAsync(L["ExportPrivateKeyTitle"], L["ExportPrivateKeyWarning"], L["Confirm"], danger: true))
            return;

        try
        {
            var result = await platform.Files.PickSaveFileAsync(new FilePickerOptions
            {
                Title = L["SavePrivateKeyTitle"],
                SuggestedFileName = $"{key.Name}.pem",
            });
            if (result.Status != PickerStatus.Ok || result.Value?.Path is not { Length: > 0 } path) return;

            await File.WriteAllTextAsync(path, key.PrivateKeyPem);
            _toasts?.Show(L["Success"], L["PrivateKeySaved"], ToastTone.Success);
        }
        catch (Exception ex)
        {
            AppLog.Error($"ExportPrivateKey failed: {ex.Message}");
            _dialogs.ShowMessage(L["Error"], ex.Message);
        }
    }

    // ---------------- Delete ----------------

    public async Task DeleteKeyAsync(KeyItem key)
    {
        if (!await _dialogs.ShowConfirmAsync(L["DeleteKeyTitle"], string.Format(L["DeleteKeyMessage"], key.Name), L["Delete"], danger: true))
            return;

        await _keyStore.DeleteKeyAsync(key.Id);
        await UiThread.InvokeAsync(Touch);
    }
}
