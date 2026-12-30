using System.Collections.Generic;
using AwA.Arc;
using AwAUI.Svg;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Stores;

namespace JxTerminal.Ui;

/// <summary>Navigation entry of the main shell sidebar.</summary>
public sealed record NavItem(string Key, SvgDocument Icon);

/// <summary>Maps domain values to Arc glyphs and display labels used by the markup views.</summary>
public static class UiIcons
{
    public static readonly IReadOnlyList<NavItem> NavItems =
    [
        new(Pages.HostList, ArcIcons.Server),
        new(Pages.Terminal, ArcIcons.Terminal),
        new(Pages.Transfer, ArcIcons.ArrowDownUp),
        new(Pages.Snippets, ArcIcons.SquareCode),
        new(Pages.Keys, ArcIcons.Key),
        new(Pages.Settings, ArcIcons.Settings),
    ];

    public static SvgDocument For(ConnectionType type) => type switch
    {
        ConnectionType.Ssh => ArcIcons.Server,
        ConnectionType.Telnet => ArcIcons.Globe,
        ConnectionType.Serial => ArcIcons.Cpu,
        _ => ArcIcons.Monitor,
    };

    public static string Label(ConnectionType type) => type switch
    {
        ConnectionType.Ssh => "SSH",
        ConnectionType.Telnet => "Telnet",
        ConnectionType.Serial => LocalizationService.Instance["Serial"],
        _ => LocalizationService.Instance["Local"],
    };

    public static SvgDocument For(FileIconKind kind) => kind switch
    {
        FileIconKind.Folder => ArcIcons.Folder,
        FileIconKind.Document => ArcIcons.FileText,
        FileIconKind.Image => ArcIcons.FileImage,
        FileIconKind.Archive => ArcIcons.FileArchive,
        FileIconKind.Code => ArcIcons.FileCode,
        FileIconKind.Script => ArcIcons.FileCode2,
        _ => ArcIcons.File,
    };
}
