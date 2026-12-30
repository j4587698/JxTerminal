using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Dialog;
using JxTerminal.Services.KeyStore;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
[DoNotParallelize]
public class KeyManagerStoreTests
{
    private sealed class ScriptedDialogs : IDialogService
    {
        public Queue<string?> Inputs { get; } = new();
        public bool ConfirmResult { get; set; } = true;
        public int ConfirmCount { get; private set; }

        public void CloseDialog() { }
        public void ShowMessage(string title, string message) { }

        public Task<bool> ShowConfirmAsync(string title, string message, string? confirmText = null, bool danger = false)
        {
            ConfirmCount++;
            return Task.FromResult(ConfirmResult);
        }

        public Task<string?> ShowInputAsync(string title, string message, bool isPassword = false, string? defaultValue = null)
            => Task.FromResult(Inputs.Count > 0 ? Inputs.Dequeue() : defaultValue);

        public Task<string?> ShowPasswordAsync(string title, string message) => Task.FromResult<string?>(null);
    }

    private string _testDbPath = "";

    [TestInitialize]
    public void Setup()
    {
        _testDbPath = Path.Combine(Path.GetTempPath(), $"jxterminal_keys_test_{Guid.NewGuid():N}.db");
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
    public async Task Generate_SelectsNewKey_AndSearchFilters()
    {
        var dialogs = new ScriptedDialogs();
        dialogs.Inputs.Enqueue("  build-server  ");
        dialogs.Inputs.Enqueue("deploy");
        var store = new KeyManagerStore(new KeyStoreService(), dialogs);
        await store.LoadAsync();
        Assert.AreEqual(0, store.Keys.Count);
        Assert.IsNull(store.SelectedKey);

        await store.GenerateKeyAsync();
        await store.GenerateKeyAsync();

        Assert.AreEqual(2, store.Keys.Count);
        Assert.AreEqual("deploy", store.SelectedKey?.Name, "The most recently generated key is selected");
        Assert.AreEqual(KeyType.ECDSA, store.SelectedKey!.Type);

        store.SearchText = "build";
        Assert.AreEqual(1, store.FilteredKeys.Count);
        Assert.AreEqual("build-server", store.FilteredKeys[0].Name);
        Assert.AreEqual("build-server", store.SelectedKey?.Name, "Selection falls back to the first visible key");
    }

    [TestMethod]
    public async Task Generate_CancelledPrompt_DoesNothing()
    {
        var dialogs = new ScriptedDialogs();
        dialogs.Inputs.Enqueue(null);
        var store = new KeyManagerStore(new KeyStoreService(), dialogs);
        await store.LoadAsync();

        await store.GenerateRsaKeyAsync();

        Assert.AreEqual(0, store.Keys.Count);
    }

    [TestMethod]
    public async Task Delete_RequiresConfirmation_AndPersists()
    {
        var dialogs = new ScriptedDialogs();
        var service = new KeyStoreService();
        var store = new KeyManagerStore(service, dialogs);
        await store.LoadAsync();
        await store.GenerateKeyAsync();
        var key = store.Keys.Single();

        dialogs.ConfirmResult = false;
        await store.DeleteKeyAsync(key);
        Assert.AreEqual(1, store.Keys.Count);

        dialogs.ConfirmResult = true;
        await store.DeleteKeyAsync(key);
        Assert.AreEqual(0, store.Keys.Count);
        Assert.AreEqual(2, dialogs.ConfirmCount);
        Assert.AreEqual(0, (await DataStore.LoadKeysAsync()).Count);
    }
}
