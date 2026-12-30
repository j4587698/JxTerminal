using System;
using System.Collections.Generic;
using System.Linq;
using AwAUI.UI;
using JxTerminal.Models;

namespace JxTerminal.Stores;

/// <summary>Open terminal tabs and the selected tab. UI-thread only.</summary>
public sealed class TerminalStore
{
    private readonly State<IReadOnlyList<TerminalTab>> _tabs = new(Array.Empty<TerminalTab>());
    private readonly State<TerminalTab?> _selectedTab = new(null);

    /// <summary>Raised when "duplicate tab" asks for a new session to the same connection.</summary>
    public event Action<SavedConnection>? DuplicateRequested;

    public IReadOnlyList<TerminalTab> Tabs => _tabs.Value;

    public bool HasTabs => _tabs.Value.Count > 0;

    public TerminalTab? SelectedTab
    {
        get => _selectedTab.Value;
        set
        {
            var tabs = _tabs.Peek();
            if (value == null && tabs.Count > 0) value = tabs[0];
            if (value != null && !tabs.Contains(value)) return;

            Reactive.Batch(() =>
            {
                _selectedTab.Value = value;
                foreach (var tab in tabs)
                    tab.IsActiveTab = ReferenceEquals(tab, value);
                if (value != null)
                    value.HasUnseenOutput = false;
            });
        }
    }

    public void Add(TerminalTab tab, bool select = true)
    {
        _tabs.Value = [.. _tabs.Peek(), tab];
        if (select || _selectedTab.Peek() == null) SelectedTab = tab;
    }

    public void Close(TerminalTab tab)
    {
        var tabs = _tabs.Peek().ToList();
        int index = tabs.IndexOf(tab);
        if (index < 0) return;

        tabs.RemoveAt(index);
        tab.IsActiveTab = false;
        _tabs.Value = tabs;

        // Move the selection to a neighbor BEFORE disposing so nothing keeps pointing at a disposed
        // tab (window title, snippet sending, sidebar).
        if (ReferenceEquals(_selectedTab.Peek(), tab))
        {
            SelectedTab = tabs.Count > 0 ? tabs[Math.Min(index, tabs.Count - 1)] : null;
            if (tabs.Count == 0) _selectedTab.Value = null;
        }

        tab.Dispose();
    }

    public void CloseCurrent()
    {
        if (_selectedTab.Peek() is { } tab) Close(tab);
    }

    public void CloseOthers(TerminalTab keep)
    {
        foreach (var t in _tabs.Peek().Where(t => !ReferenceEquals(t, keep)).ToList()) Close(t);
    }

    public void CloseLeft(TerminalTab tab)
    {
        var tabs = _tabs.Peek();
        int index = IndexOf(tabs, tab);
        if (index <= 0) return;
        foreach (var t in tabs.Take(index).ToList()) Close(t);
    }

    public void CloseRight(TerminalTab tab)
    {
        var tabs = _tabs.Peek();
        int index = IndexOf(tabs, tab);
        if (index < 0 || index >= tabs.Count - 1) return;
        foreach (var t in tabs.Skip(index + 1).ToList()) Close(t);
    }

    public void CloseAll()
    {
        foreach (var t in _tabs.Peek().ToList()) Close(t);
    }

    public void Duplicate(TerminalTab tab)
    {
        if (tab.ConnectionInfo != null) DuplicateRequested?.Invoke(tab.ConnectionInfo);
    }

    public void NextTab() => CycleTab(1);

    public void PreviousTab() => CycleTab(-1);

    /// <summary>Ctrl+1..9 support: jumps to the Nth tab (0-based), ignoring out-of-range.</summary>
    public void SelectTabByIndex(int index)
    {
        var tabs = _tabs.Peek();
        if (index < 0 || index >= tabs.Count) return;
        SelectedTab = tabs[index];
    }

    private void CycleTab(int offset)
    {
        var tabs = _tabs.Peek();
        if (tabs.Count < 2 || _selectedTab.Peek() is not { } selected) return;
        int index = IndexOf(tabs, selected);
        if (index < 0) return;
        SelectedTab = tabs[((index + offset) % tabs.Count + tabs.Count) % tabs.Count];
    }

    private static int IndexOf(IReadOnlyList<TerminalTab> tabs, TerminalTab tab)
    {
        for (int i = 0; i < tabs.Count; i++)
            if (ReferenceEquals(tabs[i], tab)) return i;
        return -1;
    }
}
