using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Monitoring;
using JxTerminal.Services.Network;

namespace JxTerminal.Stores;

/// <summary>
/// Live system metrics of the remote host of one SSH tab. Samples every two seconds over the SSH
/// exec channel while the sidebar is visible; each sample replaces the snapshot wholesale.
/// </summary>
public sealed class SystemMonitor : IDisposable
{
    public const string OverviewTab = "overview";
    public const string ProcessorTab = "cpu";
    public const string GpuTab = "gpu";
    public const string MemoryTab = "memory";
    public const string DiskTab = "disk";
    public const string NetworkTab = "network";
    public const string SftpTab = "sftp";

    /// <summary>Number of samples kept for the usage sparklines (two minutes at 2 s).</summary>
    public const int HistoryLength = 60;

    private static readonly TimeSpan SampleInterval = TimeSpan.FromSeconds(2);

    private readonly SshSession _session;
    private readonly CancellationTokenSource _cts = new();
    private readonly State<string> _tab = new(OverviewTab);
    private readonly State<SystemStaticInfo?> _staticInfo = new(null);
    private readonly State<SystemSnapshotData?> _snapshot = new(null);
    private readonly State<string> _pingStatus = new("-");
    private readonly State<IReadOnlyList<double>> _cpuHistory = new(Array.Empty<double>());
    private readonly State<IReadOnlyList<double>> _memHistory = new(Array.Empty<double>());
    private volatile bool _isPollingActive;
    private ISystemMonitorProvider _provider = new LinuxProcMonitorProvider();

    public SystemMonitor(SshSession session, bool startPolling = true)
    {
        _session = session;
        if (startPolling) _ = RunAsync(_cts.Token);
    }

    /// <summary>Raised when the user opens the SFTP section (the browser syncs with the terminal).</summary>
    public event Action? SftpTabSelected;

    public string Tab
    {
        get => _tab.Value;
        set
        {
            if (_tab.Peek() == value) return;
            _tab.Value = value;
            if (value == SftpTab) SftpTabSelected?.Invoke();
        }
    }

    /// <summary>Polling runs only while the sidebar is visible to spare the remote host.</summary>
    public bool IsPollingActive { get => _isPollingActive; set => _isPollingActive = value; }

    public SystemStaticInfo? StaticInfo => _staticInfo.Value;
    public SystemSnapshotData? Snapshot => _snapshot.Value;
    public bool HasSnapshot => Snapshot != null;

    /// <summary>The latest sample, or an all-zero placeholder until the first one arrives.</summary>
    public SystemSnapshotData Data => _snapshot.Value ?? EmptySnapshot;

    private static readonly SystemSnapshotData EmptySnapshot = new();
    public string PingStatus => _pingStatus.Value;
    public IReadOnlyList<double> CpuHistory => _cpuHistory.Value;
    public IReadOnlyList<double> MemoryHistory => _memHistory.Value;

    private static LocalizationService L => LocalizationService.Instance;

    public string Hostname => NonEmpty(StaticInfo?.Hostname, _session.Host);
    public string SystemInfo => NonEmpty(StaticInfo?.SystemInfo, "-");
    public string CpuModel => NonEmpty(StaticInfo?.CpuModel, "-");
    public int CpuCoreCount => StaticInfo?.CpuCoreCount ?? 0;
    public int CpuThreadCount => StaticInfo?.CpuThreadCount ?? 0;

    public string UptimeDisplay => string.Format(L["RuntimeFormat"], NonEmpty(Snapshot?.Uptime, "-"));
    public string CpuCoreCountDisplay => string.Format(L["CoreCountFormat"], CpuCoreCount);
    public string LoadDisplay => Snapshot is { } s ? $"{L["SystemLoad"]}{s.Load1:0.00} / {s.Load5:0.00} / {s.Load15:0.00}" : "-";
    public string MemFreeCachedDisplay => Snapshot is { } s ? $"{L["AvailableLabel"]}{s.MemFree:0.0} GB  {L["CachedLabel"]}{s.MemCached:0.0} GB" : "-";
    public string DiskTitle => string.Format(L["DiskTitleFormat"], Snapshot?.DiskPath ?? "/");
    public string PingStatusDisplay => string.Format(L["LatencyFormat"], PingStatus);
    public string NetTotalRecvDisplay => string.Format(L["TotalCountFormat"], Snapshot?.NetTotalRecv ?? "0 B");
    public string NetTotalSentDisplay => string.Format(L["TotalCountFormat"], Snapshot?.NetTotalSent ?? "0 B");
    public string TcpConnectionsDisplay => string.Format(L["TcpConnectionsFormat"], Snapshot?.TcpConnections ?? 0);
    public string TotalPacketsDisplay => string.Format(L["TotalPacketsFormat"], Snapshot?.TotalPacketsRecv ?? 0);

    private static string NonEmpty(string? value, string fallback) => string.IsNullOrWhiteSpace(value) ? fallback : value;

    /// <summary>"used / total GB" for gauges.</summary>
    public static string FormatGb(double used, double total) => $"{used:0.0} / {total:0.0} GB";

    public static double Percent(double used, double total) => total > 0 ? Math.Clamp(used / total * 100.0, 0, 100) : 0;

    // ---------------- Process actions ----------------

    public Task KillProcessAsync(ProcessInfo process) => SignalAsync(process, "-15");

    public Task ForceKillProcessAsync(ProcessInfo process) => SignalAsync(process, "-9");

    private async Task SignalAsync(ProcessInfo process, string signal)
    {
        if (!_session.IsConnected || process.Pid <= 0) return;
        try
        {
            await _session.ExecuteCommandAsync($"kill {signal} {process.Pid}");
        }
        catch (Exception ex)
        {
            AppLog.Warn($"Failed to signal process {process.Pid}: {ex.Message}");
        }
    }

    public static Task CopyTextAsync(string text) => ClipboardService.SetTextAsync(text);

    // ---------------- Sampling ----------------

    private async Task RunAsync(CancellationToken token)
    {
        while (!_session.IsConnected && !token.IsCancellationRequested)
        {
            try { await Task.Delay(200, token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }
        if (token.IsCancellationRequested) return;

        try
        {
            var uname = await _session.ExecuteCommandAsync("uname").ConfigureAwait(false);
            _provider = uname.Contains("Darwin", StringComparison.OrdinalIgnoreCase)
                ? new MacOsMonitorProvider()
                : new LinuxProcMonitorProvider();

            var info = await _provider.ProbeStaticInfoAsync(_session, token).ConfigureAwait(false);
            UiThread.Post(() => _staticInfo.Value = info);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            AppLog.Warn($"System monitor probe failed: {ex.Message}");
        }

        while (_session.IsConnected && !token.IsCancellationRequested)
        {
            try
            {
                if (_isPollingActive)
                {
                    var snapshotTask = _provider.SampleMetricsAsync(_session, token);
                    var pingTask = PingService.MeasureLatencyAsync(_session.Host, _session.Port, 1500, token);
                    await Task.WhenAll(snapshotTask, pingTask).ConfigureAwait(false);

                    var snapshot = snapshotTask.Result;
                    var latency = pingTask.Result;
                    UiThread.Post(() => Apply(snapshot, latency));
                }

                await Task.Delay(SampleInterval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                AppLog.Warn($"System monitor sample failed: {ex.Message}");
                try { await Task.Delay(SampleInterval, token).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    internal void Apply(SystemSnapshotData? snapshot, int? latencyMs)
    {
        if (_cts.IsCancellationRequested) return;

        if (latencyMs.HasValue) _pingStatus.Value = $"{latencyMs.Value} ms";
        if (snapshot == null) return;

        _snapshot.Value = snapshot;
        _cpuHistory.Value = Append(_cpuHistory.Peek(), snapshot.CpuUsage);
        _memHistory.Value = Append(_memHistory.Peek(), snapshot.RamUsage);
    }

    private static IReadOnlyList<double> Append(IReadOnlyList<double> history, double value)
    {
        var skip = Math.Max(0, history.Count + 1 - HistoryLength);
        var next = new List<double>(Math.Min(history.Count + 1, HistoryLength));
        for (var i = skip; i < history.Count; i++) next.Add(history[i]);
        next.Add(value);
        return next;
    }

    public void Dispose()
    {
        // Cancel only: the loop may still be awaiting Task.Delay with this token.
        _cts.Cancel();
    }
}
