using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Linq;
using AwA.Arc;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.KeyStore;
using JxTerminal.Stores;

namespace JxTerminal.Ui;

/// <summary>
/// Option lists for Arc <c>Select</c> / <c>SegmentedControl</c> controls. Select values are strings, so
/// enums round-trip through their names.
/// </summary>
public static class UiOptions
{
    private static LocalizationService L => LocalizationService.Instance;

    public const string AllValue = "*";

    public static IReadOnlyList<SelectOption> ProtocolFilter =>
    [
        new(AllValue, L["ProtocolFilterAll"]),
        new(nameof(ConnectionType.Ssh), "SSH", Icon: UiIcons.For(ConnectionType.Ssh)),
        new(nameof(ConnectionType.Telnet), "Telnet", Icon: UiIcons.For(ConnectionType.Telnet)),
        new(nameof(ConnectionType.Serial), L["Serial"], Icon: UiIcons.For(ConnectionType.Serial)),
        new(nameof(ConnectionType.Local), L["Local"], Icon: UiIcons.For(ConnectionType.Local)),
    ];

    public static string ToValue(ConnectionType? type) => type?.ToString() ?? AllValue;

    public static ConnectionType? ParseProtocolFilter(string? value)
        => Enum.TryParse<ConnectionType>(value, out var t) ? t : null;

    public static IReadOnlyList<SegmentedOption> ConnectionTypes =>
    [
        new(nameof(ConnectionType.Ssh), "SSH", UiIcons.For(ConnectionType.Ssh)),
        new(nameof(ConnectionType.Telnet), "Telnet", UiIcons.For(ConnectionType.Telnet)),
        new(nameof(ConnectionType.Serial), L["Serial"], UiIcons.For(ConnectionType.Serial)),
    ];

    public static IReadOnlyList<SelectOption> AuthTypes =>
    [
        new(nameof(SshAuthenticationType.Password), L["Password"]),
        new(nameof(SshAuthenticationType.Key), L["PrivateKey"]),
        new(nameof(SshAuthenticationType.Ask), L["AskInteractive"]),
    ];

    public static IReadOnlyList<SelectOption> Groups(IEnumerable<string> names)
        => names.Select(n => new SelectOption(n, n, Icon: ArcIcons.Folder)).ToList();

    /// <summary>Keys stored in the key manager; the empty value means "use the key path / none".</summary>
    public static IReadOnlyList<SelectOption> KeyStoreKeys()
    {
        var list = new List<SelectOption> { new(string.Empty, "—") };
        list.AddRange(KeyStoreService.Instance.Keys.ToList().Select(k => new SelectOption(k.Id.ToString(), k.Name, Icon: ArcIcons.Key)));
        return list;
    }

    public static bool HasStoredKeys => KeyStoreService.Instance.Keys.Count > 0;

    public static IReadOnlyList<SelectOption> SerialPorts(IReadOnlyList<string> ports)
        => ports.Select(p => new SelectOption(p, p)).ToList();

    public static IReadOnlyList<SelectOption> BaudRates { get; } =
        ConnectionDraft.BaudRates.Select(b => new SelectOption(b.ToString(), b.ToString())).ToList();

    public static IReadOnlyList<SelectOption> DataBits { get; } =
        ConnectionDraft.DataBitOptions.Select(b => new SelectOption(b.ToString(), b.ToString())).ToList();

    public static IReadOnlyList<SelectOption> Parities =>
        ConnectionDraft.Parities.Select(p => new SelectOption(p.ToString(), Label(p))).ToList();

    public static IReadOnlyList<SelectOption> StopBitOptions =>
        ConnectionDraft.StopBitOptions.Select(s => new SelectOption(s.ToString(), Label(s))).ToList();

    public static IReadOnlyList<SelectOption> Handshakes =>
        ConnectionDraft.Handshakes.Select(h => new SelectOption(h.ToString(), Label(h))).ToList();

    public static string Label(Parity parity) => parity switch
    {
        Parity.None => L["ParityNone"],
        Parity.Even => L["ParityEven"],
        Parity.Odd => L["ParityOdd"],
        Parity.Mark => L["ParityMark"],
        Parity.Space => L["ParitySpace"],
        _ => parity.ToString(),
    };

    // Stop bits are numeric everywhere; no translation needed.
    public static string Label(StopBits stopBits) => stopBits switch
    {
        StopBits.One => "1",
        StopBits.OnePointFive => "1.5",
        StopBits.Two => "2",
        _ => stopBits.ToString(),
    };

    public static string Label(Handshake handshake) => handshake switch
    {
        Handshake.None => L["FlowNone"],
        Handshake.XOnXOff => L["FlowXOnXOff"],
        Handshake.RequestToSend => L["FlowRtsCts"],
        Handshake.RequestToSendXOnXOff => L["FlowBoth"],
        _ => handshake.ToString(),
    };

    public static T ParseEnum<T>(string? value, T fallback) where T : struct, Enum
        => Enum.TryParse<T>(value, out var parsed) ? parsed : fallback;

    public static int ParseInt(string? value, int fallback)
        => int.TryParse(value, out var parsed) ? parsed : fallback;

    // ---------------- Settings ----------------

    public static IReadOnlyList<SelectOption> Choices(IEnumerable<SettingsChoice> choices)
        => choices.Select(c => new SelectOption(c.Value, L[c.LabelKey])).ToList();

    public static IReadOnlyList<SegmentedOption> SegmentedChoices(IEnumerable<SettingsChoice> choices)
        => choices.Select(c => new SegmentedOption(c.Value, L[c.LabelKey])).ToList();

    public static IReadOnlyList<SelectOption> Plain(IEnumerable<string> values)
        => values.Select(v => new SelectOption(v, v)).ToList();

    public static IReadOnlyList<SelectOption> ColorSchemes(IEnumerable<TerminalColorScheme> schemes)
        => schemes.Select(s => new SelectOption(s.Name, s.Name, s.IsBuiltIn ? null : L["Custom"], s.IsBuiltIn ? ArcIcons.Palette : ArcIcons.Pencil)).ToList();
}
