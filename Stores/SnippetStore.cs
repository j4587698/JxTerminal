using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.Terminal;

namespace JxTerminal.Stores;

/// <summary>
/// Command center: reusable command snippets and the executed command history.
/// UI-thread only; persistence runs through <see cref="DataStore"/>.
/// </summary>
public sealed class SnippetStore
{
    public const string SnippetsTab = "Snippets";
    public const string HistoryTab = "History";

    private readonly IDialogService _dialogs;
    private readonly Func<int> _historyLimit;
    private readonly Action<string>? _sendToTerminal;
    private readonly SemaphoreSlim _loadLock = new(1, 1);

    private readonly State<string> _tab = new(SnippetsTab);
    private readonly State<string> _searchText = new("");
    private readonly State<IReadOnlyList<SnippetItem>> _snippets = new(Array.Empty<SnippetItem>());
    private readonly State<IReadOnlyList<TerminalHistoryItem>> _history = new(Array.Empty<TerminalHistoryItem>());
    private readonly State<SnippetDraft?> _editor = new(null);

    /// <param name="dialogs">Confirmation prompts (delete, clear history, restore presets).</param>
    /// <param name="historyLimit">Maximum number of history records to load; defaults to 1000.</param>
    /// <param name="sendToTerminal">Sends a command line to the active terminal tab.</param>
    public SnippetStore(IDialogService dialogs, Func<int>? historyLimit = null, Action<string>? sendToTerminal = null)
    {
        _dialogs = dialogs;
        _historyLimit = historyLimit ?? (() => 1000);
        _sendToTerminal = sendToTerminal;
    }

    private static LocalizationService L => LocalizationService.Instance;

    // ---------------- Tabs and search ----------------

    public string Tab => _tab.Value;
    public bool IsSnippetsTab => Tab == SnippetsTab;
    public bool IsHistoryTab => Tab == HistoryTab;

    public void SelectTab(string tab) => _tab.Value = tab == HistoryTab ? HistoryTab : SnippetsTab;

    public string SearchText
    {
        get => _searchText.Value;
        set => _searchText.Value = value ?? string.Empty;
    }

    // ---------------- Lists ----------------

    public IReadOnlyList<SnippetItem> Snippets => _snippets.Value;
    public IReadOnlyList<TerminalHistoryItem> HistoryItems => _history.Value;

    public int SnippetCount => Snippets.Count;
    public int HistoryCount => HistoryItems.Count;

    public IReadOnlyList<SnippetItem> FilteredSnippets
    {
        get
        {
            var query = SearchText.Trim();
            if (query.Length == 0) return Snippets;
            return Snippets
                .Where(s => (s.Name?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false) ||
                            (s.Command?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                .ToList();
        }
    }

    public IReadOnlyList<TerminalHistoryItem> FilteredHistoryItems
    {
        get
        {
            var query = SearchText.Trim();
            if (query.Length == 0) return HistoryItems;
            return HistoryItems.Where(h => h.Command.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        }
    }

    public bool HasNoSnippets => FilteredSnippets.Count == 0;
    public bool HasNoHistory => FilteredHistoryItems.Count == 0;

    // ---------------- Loading ----------------

    /// <summary>Reloads snippets and history (history grows while terminals run, so the page refreshes on open).</summary>
    public async Task LoadAsync()
    {
        await _loadLock.WaitAsync();
        try
        {
            var snippets = await DataStore.LoadSnippetsAsync();
            var limit = _historyLimit();
            var history = await DataStore.LoadCommandHistoryItemsAsync(limit <= 0 ? 1000 : limit);
            await UiThread.InvokeAsync(() =>
            {
                _snippets.Value = snippets.ToList();
                _history.Value = history;
            });
        }
        finally
        {
            _loadLock.Release();
        }
    }

    private async Task SaveSnippetsAsync(List<SnippetItem> snippets)
    {
        _snippets.Value = snippets;
        await DataStore.SaveSnippetsAsync(snippets);
        _ = TerminalSuggestionService.Instance.RefreshSnippetsAsync();
    }

    // ---------------- Snippet editor ----------------

    public SnippetDraft? Editor => _editor.Value;

    public void AddSnippet() => _editor.Value = new SnippetDraft(null, isNew: true);

    public void EditSnippet(SnippetItem item) => _editor.Value = new SnippetDraft(item, isNew: false);

    /// <summary>Opens the editor pre-filled with a history command.</summary>
    public void SaveHistoryAsSnippet(TerminalHistoryItem item)
    {
        if (string.IsNullOrWhiteSpace(item.Command)) return;
        _editor.Value = new SnippetDraft(new SnippetItem { Command = item.Command }, isNew: true);
    }

    public void CancelEdit() => _editor.Value = null;

    public async Task SaveEditorAsync()
    {
        if (Editor is not { CanSave: true } draft) return;
        _editor.Value = null;

        var list = Snippets.ToList();
        if (draft.Target is { } target)
        {
            // Replace with a fresh instance (same Id) so keyed rows re-render with the new text.
            var index = list.FindIndex(s => s.Id == target.Id);
            var updated = new SnippetItem { Id = target.Id, Name = draft.Name.Trim(), Command = draft.Command };
            if (index >= 0) list[index] = updated;
            else list.Insert(0, updated);
        }
        else
        {
            list.Insert(0, new SnippetItem { Name = draft.Name.Trim(), Command = draft.Command });
        }

        await SaveSnippetsAsync(list);
    }

    // ---------------- Snippet actions ----------------

    public async Task DeleteSnippetAsync(SnippetItem item)
    {
        if (!await _dialogs.ShowConfirmAsync(
                L["DeleteConfirmTitle"],
                string.Format(L["DeleteConfirmMessage"], item.Name),
                L["Delete"],
                danger: true))
        {
            return;
        }

        var list = Snippets.Where(s => s.Id != item.Id).ToList();
        await SaveSnippetsAsync(list);
    }

    public async Task RestoreDefaultSnippetsAsync()
    {
        if (!await _dialogs.ShowConfirmAsync(
                L["RestoreDefaultSnippetsConfirmTitle"],
                L["RestoreDefaultSnippetsConfirmMessage"],
                L["RestoreDefaultSnippets"]))
        {
            return;
        }

        var list = Snippets.ToList();
        var existing = new HashSet<string>(list.Select(s => s.Command?.Trim() ?? ""), StringComparer.OrdinalIgnoreCase);
        foreach (var preset in PresetCommands.GetDefaultSnippets())
        {
            if (existing.Add(preset.Command.Trim()))
            {
                list.Add(preset);
            }
        }

        await SaveSnippetsAsync(list);
    }

    public static Task CopyCommandAsync(string? command)
        => string.IsNullOrEmpty(command) ? Task.CompletedTask : ClipboardService.SetTextAsync(command);

    /// <summary>Sends a command to the active terminal tab and switches to the terminal page.</summary>
    public void SendToTerminal(string? command)
    {
        if (!string.IsNullOrEmpty(command)) _sendToTerminal?.Invoke(command);
    }

    // ---------------- History actions ----------------

    public async Task DeleteHistoryItemAsync(TerminalHistoryItem item)
    {
        await DataStore.DeleteCommandHistoryItemAsync(item.Id);
        await UiThread.InvokeAsync(() => _history.Value = HistoryItems.Where(h => h.Id != item.Id).ToList());
    }

    public async Task ClearHistoryAsync()
    {
        if (HistoryItems.Count == 0) return;

        if (!await _dialogs.ShowConfirmAsync(
                L["ClearHistoryConfirmTitle"],
                L["ClearHistoryConfirmMessage"],
                L["ClearHistory"],
                danger: true))
        {
            return;
        }

        await DataStore.ClearCommandHistoryAsync();
        await UiThread.InvokeAsync(() => _history.Value = Array.Empty<TerminalHistoryItem>());
    }
}
