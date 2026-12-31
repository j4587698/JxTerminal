using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using JxTerminal.Models;
using JxTerminal.Services;

namespace JxTerminal.Stores;

/// <summary>
/// Editable form state for the add / edit connection dialog. Produces a new
/// <see cref="SavedConnection"/> on save; editing keeps the original <see cref="SavedConnection.Id"/>.
/// </summary>
public sealed class ConnectionDraft : ReactiveModel
{
    public static readonly IReadOnlyList<int> BaudRates = [1200, 2400, 4800, 9600, 19200, 38400, 57600, 115200];
    public static readonly IReadOnlyList<int> DataBitOptions = [5, 6, 7, 8];
    public static readonly IReadOnlyList<Parity> Parities = [Parity.None, Parity.Even, Parity.Odd, Parity.Mark, Parity.Space];
    public static readonly IReadOnlyList<StopBits> StopBitOptions = [StopBits.One, StopBits.OnePointFive, StopBits.Two];
    public static readonly IReadOnlyList<Handshake> Handshakes = [Handshake.None, Handshake.XOnXOff, Handshake.RequestToSend, Handshake.RequestToSendXOnXOff];

    private readonly Guid _id;

    private ConnectionDraft(IReadOnlyList<string> groups, Guid id, bool isNew)
    {
        AvailableGroups = groups.Count > 0 ? groups : ["Default"];
        _id = id;
        IsNew = isNew;
        _selectedGroup = AvailableGroups[0];
        _name = LocalizationService.Instance["NewConnection"];
        RefreshSerialPorts();
    }

    public static ConnectionDraft CreateNew(IReadOnlyList<string> groups, string? preferredGroup = null)
    {
        var draft = new ConnectionDraft(groups, Guid.NewGuid(), isNew: true);
        if (preferredGroup != null && draft.AvailableGroups.Contains(preferredGroup))
            draft._selectedGroup = preferredGroup;
        return draft;
    }

    public static ConnectionDraft FromExisting(SavedConnection existing, IReadOnlyList<string> groups)
    {
        var draft = new ConnectionDraft(groups, existing.Id, isNew: false)
        {
            _name = existing.Name,
            _type = existing.Type,
            _host = existing.Host,
            _port = existing.Port,
            _username = existing.Username,
            _password = existing.Password,
            _authenticationType = existing.AuthenticationType,
            _keyFilePath = existing.KeyFilePath,
            _keyStoreId = existing.KeyStoreId,
            _passphrase = existing.Passphrase,
            _shellPath = existing.ShellPath,
            _serialPortName = existing.SerialPortName,
            _baudRate = existing.BaudRate,
            _dataBits = existing.DataBits,
            _parity = existing.Parity,
            _stopBits = existing.StopBits,
            _handshake = existing.Handshake,
        };
        if (draft.AvailableGroups.Contains(existing.GroupName))
            draft._selectedGroup = existing.GroupName;
        return draft;
    }

    public bool IsNew { get; }
    public IReadOnlyList<string> AvailableGroups { get; }

    private ConnectionType _type = ConnectionType.Ssh;
    public ConnectionType Type
    {
        get { Track(); return _type; }
        set
        {
            var old = _type;
            if (!Set(ref _type, value)) return;
            // Move to the new protocol's well-known port, unless the user typed a custom one.
            if (Port == DefaultPortFor(old)) Port = DefaultPortFor(value);
            if (value == ConnectionType.Serial) RefreshSerialPorts();
        }
    }

    private static int DefaultPortFor(ConnectionType type) => type switch
    {
        ConnectionType.Telnet => 23,
        ConnectionType.Ssh => 22,
        _ => 0
    };

    private SshAuthenticationType _authenticationType = SshAuthenticationType.Password;
    public SshAuthenticationType AuthenticationType { get { Track(); return _authenticationType; } set => Set(ref _authenticationType, value); }

    private string _name;
    public string Name { get { Track(); return _name; } set => Set(ref _name, value ?? ""); }

    private string _host = "";
    public string Host { get { Track(); return _host; } set => Set(ref _host, value ?? ""); }

    private int _port = 22;
    public int Port { get { Track(); return _port; } set => Set(ref _port, value); }

    private string _username = "root";
    public string Username { get { Track(); return _username; } set => Set(ref _username, value ?? ""); }

    private string _password = "";
    public string Password { get { Track(); return _password; } set => Set(ref _password, value ?? ""); }

    private string _keyFilePath = "";
    public string KeyFilePath { get { Track(); return _keyFilePath; } set => Set(ref _keyFilePath, value ?? ""); }

    private Guid? _keyStoreId;
    public Guid? KeyStoreId { get { Track(); return _keyStoreId; } set => Set(ref _keyStoreId, value); }

    private string _passphrase = "";
    public string Passphrase { get { Track(); return _passphrase; } set => Set(ref _passphrase, value ?? ""); }

    private string _selectedGroup;
    public string SelectedGroup { get { Track(); return _selectedGroup; } set => Set(ref _selectedGroup, value ?? AvailableGroups[0]); }

    // Local shell path (no dedicated UI) must round-trip so editing a Local connection keeps it.
    private string _shellPath = "";

    private string _serialPortName = "";
    public string SerialPortName { get { Track(); return _serialPortName; } set => Set(ref _serialPortName, value ?? ""); }

    private int _baudRate = 9600;
    public int BaudRate { get { Track(); return _baudRate; } set => Set(ref _baudRate, value); }

    private int _dataBits = 8;
    public int DataBits { get { Track(); return _dataBits; } set => Set(ref _dataBits, value); }

    private Parity _parity = Parity.None;
    public Parity Parity { get { Track(); return _parity; } set => Set(ref _parity, value); }

    private StopBits _stopBits = StopBits.One;
    public StopBits StopBits { get { Track(); return _stopBits; } set => Set(ref _stopBits, value); }

    private Handshake _handshake = Handshake.None;
    public Handshake Handshake { get { Track(); return _handshake; } set => Set(ref _handshake, value); }

    private IReadOnlyList<string> _availableSerialPorts = [];
    public IReadOnlyList<string> AvailableSerialPorts { get { Track(); return _availableSerialPorts; } private set => Set(ref _availableSerialPorts, value); }

    public void RefreshSerialPorts()
    {
        try
        {
            AvailableSerialPorts = SerialPort.GetPortNames().OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            if (_availableSerialPorts.Count > 0 && string.IsNullOrEmpty(_serialPortName))
                SerialPortName = _availableSerialPorts[0];
        }
        catch (Exception)
        {
            AvailableSerialPorts = [];
        }
    }

    /// <summary>A connection is only savable once its target is filled in.</summary>
    public bool CanSave => Type == ConnectionType.Serial
        ? !string.IsNullOrWhiteSpace(SerialPortName)
        : !string.IsNullOrWhiteSpace(Host);

    public SavedConnection ToConnection() => new()
    {
        Id = _id,
        Name = _name,
        Type = _type,
        Host = _host.Trim(),
        Port = _port,
        Username = _username,
        Password = _password,
        AuthenticationType = _authenticationType,
        KeyFilePath = _keyFilePath,
        KeyStoreId = _keyStoreId,
        Passphrase = _passphrase,
        GroupName = _selectedGroup,
        ShellPath = _shellPath,
        SerialPortName = _serialPortName,
        BaudRate = _baudRate,
        DataBits = _dataBits,
        Parity = _parity,
        StopBits = _stopBits,
        Handshake = _handshake,
    };
}
