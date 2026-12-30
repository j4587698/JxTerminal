namespace JxTerminal.Models;

/// <summary>
/// 进程信息（用于显示Top CPU进程）
/// </summary>
public class ProcessInfo : ReactiveModel
{
    private int _pid;
    public int Pid { get { Track(); return _pid; } set => Set(ref _pid, value); }

    private string _name = "";
    public string Name { get { Track(); return _name; } set => Set(ref _name, value); }

    private double _cpuPercent;
    public double CpuPercent { get { Track(); return _cpuPercent; } set => Set(ref _cpuPercent, value); }

    private double _memPercent;
    public double MemPercent { get { Track(); return _memPercent; } set => Set(ref _memPercent, value); }

    private string _user = "";
    public string User { get { Track(); return _user; } set => Set(ref _user, value); }

    public string DisplayCpu => $"{CpuPercent:0.0}%";
    public string DisplayMem => $"{MemPercent:0.0}%";

    /// <summary>
    /// 从另一个 ProcessInfo 就地更新所有属性
    /// </summary>
    public void UpdateFrom(ProcessInfo other)
    {
        Pid = other.Pid;
        Name = other.Name;
        CpuPercent = other.CpuPercent;
        MemPercent = other.MemPercent;
        User = other.User;
    }
}

/// <summary>
/// 网络端口信息
/// </summary>
public class PortInfo : ReactiveModel
{
    private int _port;
    public int Port { get { Track(); return _port; } set => Set(ref _port, value); }

    private string _protocol = "TCP";
    public string Protocol { get { Track(); return _protocol; } set => Set(ref _protocol, value); }

    private string _state = "LISTEN";
    public string State { get { Track(); return _state; } set => Set(ref _state, value); }

    private string _process = "";
    public string Process { get { Track(); return _process; } set => Set(ref _process, value); }

    private string _localAddress = "";
    public string LocalAddress { get { Track(); return _localAddress; } set => Set(ref _localAddress, value); }

    public string Display => $"{Protocol}:{Port}";

    /// <summary>
    /// 从另一个 PortInfo 就地更新所有属性
    /// </summary>
    public void UpdateFrom(PortInfo other)
    {
        Port = other.Port;
        Protocol = other.Protocol;
        State = other.State;
        Process = other.Process;
        LocalAddress = other.LocalAddress;
    }
}
