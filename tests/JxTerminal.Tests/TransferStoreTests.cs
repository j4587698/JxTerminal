using System;
using System.Collections.ObjectModel;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Transfer;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
public class TransferStoreTests
{
    private sealed class FakeTransferService : ITransferService
    {
        public ObservableCollection<TransferItem> Transfers { get; } = new();
        public TransferItem EnqueueUpload(SshSession session, string localFilePath, string remoteDirPath) => throw new NotSupportedException();
        public TransferItem EnqueueDownload(SshSession session, string remoteFilePath, string localSavePath, long fileSize) => throw new NotSupportedException();
        public TransferItem EnqueueUploadFileCompressed(SshSession session, string localFilePath, string remoteDirPath, FolderTransferMode mode, bool autoExtract = true) => throw new NotSupportedException();
        public TransferItem EnqueueDownloadFileCompressed(SshSession session, string remoteFilePath, string localSaveDir, FolderTransferMode mode, bool autoExtract = true) => throw new NotSupportedException();
        public TransferItem EnqueueUploadFolder(SshSession session, string localDirPath, string remoteDirPath, FolderTransferMode mode, bool autoExtract = true) => throw new NotSupportedException();
        public TransferItem EnqueueDownloadFolder(SshSession session, string remoteDirPath, string localSaveDir, FolderTransferMode mode, bool autoExtract = true) => throw new NotSupportedException();
        public void CancelTransfer(Guid transferId) { }
        public void RetryTransfer(Guid transferId) { }
        public void RemoveTransfer(Guid transferId) { }
        public void ClearFinished() { }
    }

    private static TransferItem Item(string name, TransferStatus status, string target = "alice@host") => new()
    {
        FileName = name,
        RemotePath = "/srv/" + name,
        LocalPath = @"C:\data\" + name,
        SessionTarget = target,
        Status = status,
    };

    [TestMethod]
    public void FilteredTransfers_AppliesStatusFilterAndSearch()
    {
        var service = new FakeTransferService();
        using var store = new TransferStore(service);
        service.Transfers.Add(Item("running.iso", TransferStatus.Running));
        service.Transfers.Add(Item("queued.bin", TransferStatus.Queued));
        service.Transfers.Add(Item("done.txt", TransferStatus.Completed));
        service.Transfers.Add(Item("broken.zip", TransferStatus.Failed));
        service.Transfers.Add(Item("stopped.tar.gz", TransferStatus.Canceled, target: "bob@other"));

        Assert.AreEqual(5, store.FilteredTransfers.Count);
        Assert.AreEqual(2, store.ActiveCount);
        Assert.IsTrue(store.HasFinished);

        store.Filter = TransferStore.FilterActive;
        CollectionAssert.AreEquivalent(new[] { "running.iso", "queued.bin" }, Names(store));

        store.Filter = TransferStore.FilterCompleted;
        CollectionAssert.AreEquivalent(new[] { "done.txt" }, Names(store));

        // Canceled transfers are grouped with failures so they can be retried from one place.
        store.Filter = TransferStore.FilterFailed;
        CollectionAssert.AreEquivalent(new[] { "broken.zip", "stopped.tar.gz" }, Names(store));

        store.Filter = TransferStore.FilterAll;
        store.SearchText = "BOB@";
        CollectionAssert.AreEquivalent(new[] { "stopped.tar.gz" }, Names(store));
    }

    [TestMethod]
    public void ActiveCount_FollowsQueueChanges()
    {
        var service = new FakeTransferService();
        using var store = new TransferStore(service);
        Assert.AreEqual(0, store.ActiveCount);
        Assert.IsFalse(store.HasFinished);

        var item = Item("a.bin", TransferStatus.Running);
        service.Transfers.Add(item);
        Assert.AreEqual(1, store.ActiveCount);

        service.Transfers.Remove(item);
        Assert.AreEqual(0, store.ActiveCount);
    }

    private static string[] Names(TransferStore store)
    {
        var list = store.FilteredTransfers;
        var names = new string[list.Count];
        for (var i = 0; i < list.Count; i++) names[i] = list[i].FileName;
        return names;
    }
}
