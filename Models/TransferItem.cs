using System;
using System.Threading;
using System.Threading.Tasks;

namespace JxTerminal.Models;

public enum TransferDirection
{
    Upload,
    Download
}

public enum TransferStatus
{
    Queued,
    Running,
    Completed,
    Failed,
    Canceled
}

public class TransferItem : ReactiveModel
{
    public Guid Id { get; set; } = Guid.NewGuid();

    private string _fileName = string.Empty;
    public string FileName { get { Track(); return _fileName; } set => Set(ref _fileName, value); }
    private string _localPath = string.Empty;
    public string LocalPath { get { Track(); return _localPath; } set => Set(ref _localPath, value); }
    private string _remotePath = string.Empty;
    public string RemotePath { get { Track(); return _remotePath; } set => Set(ref _remotePath, value); }
    private TransferDirection _direction;
    public TransferDirection Direction { get { Track(); return _direction; } set => Set(ref _direction, value); }

    private TransferStatus _status = TransferStatus.Queued;
    public TransferStatus Status { get { Track(); return _status; } set => Set(ref _status, value); }

    private long _totalBytes;
    public long TotalBytes { get { Track(); return _totalBytes; } set => Set(ref _totalBytes, value); }

    private long _transferredBytes;
    public long TransferredBytes { get { Track(); return _transferredBytes; } set => Set(ref _transferredBytes, value); }

    private double _speedBytesPerSec;
    public double SpeedBytesPerSec { get { Track(); return _speedBytesPerSec; } set => Set(ref _speedBytesPerSec, value); }

    private string _errorMessage = string.Empty;
    public string ErrorMessage { get { Track(); return _errorMessage; } set => Set(ref _errorMessage, value); }
    private string _sessionTarget = string.Empty;
    public string SessionTarget { get { Track(); return _sessionTarget; } set => Set(ref _sessionTarget, value); }
    private DateTime _startTime = DateTime.Now;
    public DateTime StartTime { get { Track(); return _startTime; } set => Set(ref _startTime, value); }

    // Folder and compression aggregate states
    private bool _isDirectory;
    public bool IsDirectory { get { Track(); return _isDirectory; } set => Set(ref _isDirectory, value); }

    private bool _isCompressed;
    public bool IsCompressed { get { Track(); return _isCompressed; } set => Set(ref _isCompressed, value); }

    private string _compressionFormat = string.Empty; // "tar.gz", "zip"
    public string CompressionFormat { get { Track(); return _compressionFormat; } set => Set(ref _compressionFormat, value); }

    private int _totalFiles;
    public int TotalFiles { get { Track(); return _totalFiles; } set => Set(ref _totalFiles, value); }

    private int _transferredFiles;
    public int TransferredFiles { get { Track(); return _transferredFiles; } set => Set(ref _transferredFiles, value); }

    private string _currentSubFileName = string.Empty;
    public string CurrentSubFileName { get { Track(); return _currentSubFileName; } set => Set(ref _currentSubFileName, value); }

    public CancellationTokenSource? Cts { get; set; }
    public Func<CancellationToken, IProgress<long>, Task>? WorkerAction { get; set; }

    public double ProgressPercentage => TotalBytes > 0 ? Math.Clamp((double)TransferredBytes * 100.0 / TotalBytes, 0.0, 100.0) : 0.0;

    public string DisplayPercentage => $"{ProgressPercentage:0.#}%";

    public bool IsRunning => Status == TransferStatus.Running;
    public bool IsCompleted => Status == TransferStatus.Completed;
    public bool IsFailed => Status == TransferStatus.Failed;
    public bool IsQueued => Status == TransferStatus.Queued;
    public bool IsCanceled => Status == TransferStatus.Canceled;

    public string StatusText => Status switch
    {
        TransferStatus.Queued => "排队中",
        TransferStatus.Running => "传输中",
        TransferStatus.Completed => "已完成",
        TransferStatus.Failed => "失败",
        TransferStatus.Canceled => "已取消",
        _ => Status.ToString()
    };

    public string DisplayProgress => $"{FormatSize(TransferredBytes)} / {FormatSize(TotalBytes)}";

    public string DisplaySpeed => Status == TransferStatus.Running
        ? Services.Monitoring.LinuxProcMonitorProvider.FormatSpeed(SpeedBytesPerSec)
        : string.Empty;

    public bool HasDirectorySummary => (IsDirectory || IsCompressed) && !string.IsNullOrEmpty(DirectorySubStatus);

    public string DirectorySubStatus
    {
        get
        {
            if (!IsDirectory && !IsCompressed) return string.Empty;

            if (IsCompressed)
            {
                if (!string.IsNullOrEmpty(CurrentSubFileName))
                {
                    return CurrentSubFileName;
                }
                return Status switch
                {
                    TransferStatus.Queued => "排队中",
                    TransferStatus.Running => "正在传输压缩包...",
                    TransferStatus.Completed => "解压完成",
                    TransferStatus.Failed => "传输失败",
                    TransferStatus.Canceled => "已取消",
                    _ => string.Empty
                };
            }

            // Standard recursive
            if (TotalFiles > 0)
            {
                var prefix = $"已传输 {TransferredFiles}/{TotalFiles} 个文件";
                if (!string.IsNullOrEmpty(CurrentSubFileName) && Status == TransferStatus.Running)
                {
                    return $"{prefix} · {CurrentSubFileName}";
                }
                return prefix;
            }

            if (!string.IsNullOrEmpty(CurrentSubFileName))
            {
                return CurrentSubFileName;
            }

            return Status switch
            {
                TransferStatus.Queued => "排队中",
                TransferStatus.Running => "正在扫描目录并传输...",
                TransferStatus.Completed => "文件夹传输完成",
                TransferStatus.Failed => "传输失败",
                TransferStatus.Canceled => "已取消",
                _ => string.Empty
            };
        }
    }

    public string DirectoryTransferSummary
    {
        get
        {
            if (!IsDirectory && !IsCompressed) return string.Empty;
            var sub = DirectorySubStatus;
            if (string.IsNullOrEmpty(sub)) return string.Empty;
            if (IsCompressed && !string.IsNullOrEmpty(CompressionFormat))
            {
                return $"[{CompressionFormat}] {sub}";
            }
            return sub;
        }
    }

    /// <summary>Cancel only makes sense while the transfer is queued or running.</summary>
    public bool CanCancel => Status is TransferStatus.Queued or TransferStatus.Running;

    /// <summary>Retry only makes sense after a failure or cancellation.</summary>
    public bool CanRetry => Status is TransferStatus.Failed or TransferStatus.Canceled;


    public static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        if (bytes < 1024 * 1024 * 1024) return $"{bytes / (1024.0 * 1024.0):0.0} MB";
        return $"{bytes / (1024.0 * 1024.0 * 1024.0):0.0} GB";
    }
}
