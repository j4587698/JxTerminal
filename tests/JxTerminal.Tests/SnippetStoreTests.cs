using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
[DoNotParallelize]
public class SnippetStoreTests
{
    private sealed class AcceptingDialogs : IDialogService
    {
        public int ConfirmCount { get; private set; }

        public void CloseDialog() { }
        public void ShowMessage(string title, string message) { }

        public Task<bool> ShowConfirmAsync(string title, string message, string? confirmText = null, bool danger = false)
        {
            ConfirmCount++;
            return Task.FromResult(true);
        }

        public Task<string?> ShowInputAsync(string title, string message, bool isPassword = false, string? defaultValue = null)
            => Task.FromResult<string?>(defaultValue);

        public Task<string?> ShowPasswordAsync(string title, string message) => Task.FromResult<string?>(null);
    }

    private string _testDbPath = "";

    [TestInitialize]
    public void Setup()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"jxterminal_store_test_{Guid.NewGuid():N}.db");
        DataStore.SetDatabasePathForTesting(_testDbPath);
    }

    [TestCleanup]
    public void Cleanup()
    {
        DataStore.SetDatabasePathForTesting(null);
        try
        {
            if (File.Exists(_testDbPath)) File.Delete(_testDbPath);
            var wal = Path.Combine(Path.GetDirectoryName(_testDbPath)!, Path.GetFileNameWithoutExtension(_testDbPath) + "-wal.db");
            if (File.Exists(wal)) File.Delete(wal);
        }
        catch { }
    }

    [TestMethod]
    public async Task TabSwitching_UpdatesSelection()
    {
        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();

        Assert.IsTrue(store.IsSnippetsTab);
        Assert.IsTrue(store.SnippetCount > 0, "Default presets should be loaded");

        store.SelectTab(SnippetStore.HistoryTab);
        Assert.IsTrue(store.IsHistoryTab);
        Assert.IsFalse(store.IsSnippetsTab);

        store.SelectTab(SnippetStore.SnippetsTab);
        Assert.IsTrue(store.IsSnippetsTab);
    }

    [TestMethod]
    public async Task Snippets_FilterByNameAndCommand()
    {
        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();

        store.SearchText = "docker ps";
        Assert.IsTrue(store.FilteredSnippets.Count > 0);
        Assert.IsTrue(store.FilteredSnippets.All(s => s.Command.Contains("docker ps", StringComparison.OrdinalIgnoreCase)
                                                   || s.Name.Contains("docker ps", StringComparison.OrdinalIgnoreCase)));

        store.SearchText = "不存在的神秘命令XYZ999";
        Assert.AreEqual(0, store.FilteredSnippets.Count);
        Assert.IsTrue(store.HasNoSnippets);

        store.SearchText = "";
        Assert.AreEqual(store.SnippetCount, store.FilteredSnippets.Count);
    }

    [TestMethod]
    public async Task History_FilterByCommand()
    {
        await DataStore.SaveCommandHistoryAsync("npm run build");
        await DataStore.SaveCommandHistoryAsync("npm test");
        await DataStore.SaveCommandHistoryAsync("cargo build --release");

        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();
        store.SelectTab(SnippetStore.HistoryTab);
        Assert.AreEqual(3, store.HistoryCount);

        store.SearchText = "npm";
        Assert.AreEqual(2, store.FilteredHistoryItems.Count);

        store.SearchText = "cargo";
        Assert.AreEqual(1, store.FilteredHistoryItems.Count);
        Assert.AreEqual("cargo build --release", store.FilteredHistoryItems[0].Command);
    }

    [TestMethod]
    public async Task History_DeleteAndClear_UpdatesCounts()
    {
        await DataStore.SaveCommandHistoryAsync("cmd-1");
        await DataStore.SaveCommandHistoryAsync("cmd-2");

        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();
        Assert.AreEqual(2, store.HistoryCount);

        await store.DeleteHistoryItemAsync(store.HistoryItems[0]);
        Assert.AreEqual(1, store.HistoryCount);
        Assert.AreEqual(1, (await DataStore.LoadCommandHistoryItemsAsync()).Count);

        await store.ClearHistoryAsync();
        Assert.AreEqual(0, store.HistoryCount);
        Assert.IsTrue(store.HasNoHistory);
        Assert.AreEqual(0, (await DataStore.LoadCommandHistoryItemsAsync()).Count);
    }

    [TestMethod]
    public async Task Editor_AddEditAndDelete_Persist()
    {
        var dialogs = new AcceptingDialogs();
        var store = new SnippetStore(dialogs);
        await store.LoadAsync();
        var initial = store.SnippetCount;

        store.AddSnippet();
        Assert.IsNotNull(store.Editor);
        Assert.IsFalse(store.Editor.CanSave);
        store.Editor.Name = "  Disk usage  ";
        store.Editor.Command = "df -h";
        await store.SaveEditorAsync();

        Assert.IsNull(store.Editor);
        Assert.AreEqual(initial + 1, store.SnippetCount);
        var added = store.Snippets[0];
        Assert.AreEqual("Disk usage", added.Name);

        store.EditSnippet(added);
        store.Editor!.Command = "df -hT";
        await store.SaveEditorAsync();

        var reloaded = await DataStore.LoadSnippetsAsync();
        var persisted = reloaded.Single(s => s.Id == added.Id);
        Assert.AreEqual("df -hT", persisted.Command);
        Assert.AreEqual(initial + 1, reloaded.Count);

        await store.DeleteSnippetAsync(store.Snippets[0]);
        Assert.AreEqual(1, dialogs.ConfirmCount);
        Assert.AreEqual(initial, store.SnippetCount);
        Assert.IsFalse((await DataStore.LoadSnippetsAsync()).Any(s => s.Id == added.Id));
    }

    [TestMethod]
    public async Task SaveHistoryAsSnippet_PrefillsCommandAsNewSnippet()
    {
        await DataStore.SaveCommandHistoryAsync("journalctl -u nginx -f");

        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();

        store.SaveHistoryAsSnippet(store.HistoryItems[0]);
        Assert.IsNotNull(store.Editor);
        Assert.IsTrue(store.Editor.IsNew);
        Assert.AreEqual("journalctl -u nginx -f", store.Editor.Command);
        Assert.IsFalse(store.Editor.CanSave, "A name is still required");
    }

    [TestMethod]
    public async Task RestoreDefaultSnippets_AddsMissingPresets()
    {
        var store = new SnippetStore(new AcceptingDialogs());
        await store.LoadAsync();
        var presetCount = store.SnippetCount;
        Assert.IsTrue(presetCount >= 70);

        var removed = store.Snippets.Where(s => s.Command == "ls -la").Concat(store.Snippets.Take(2)).Distinct().ToList();
        foreach (var item in removed)
        {
            await store.DeleteSnippetAsync(item);
        }
        Assert.AreEqual(presetCount - removed.Count, store.SnippetCount);

        await store.RestoreDefaultSnippetsAsync();

        Assert.AreEqual(presetCount, store.SnippetCount, "Only the missing presets are added back, without duplicates");
        Assert.IsTrue(store.Snippets.Any(s => s.Command == "ls -la"));
    }

    [TestMethod]
    public async Task SendToTerminal_ForwardsCommand()
    {
        string? sent = null;
        var store = new SnippetStore(new AcceptingDialogs(), sendToTerminal: cmd => sent = cmd);
        await store.LoadAsync();

        store.SendToTerminal("uptime");
        Assert.AreEqual("uptime", sent);
    }
}
