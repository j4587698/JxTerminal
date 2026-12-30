using AwAUI.UI;

namespace JxTerminal.Services;

/// <summary>Process-wide handles to the running AwAUI application.</summary>
public static class AppHost
{
    /// <summary>The main application window, once <see cref="JxApp"/> created it.</summary>
    public static Window? MainWindow { get; internal set; }
}
