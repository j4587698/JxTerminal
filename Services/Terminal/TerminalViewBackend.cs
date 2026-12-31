using System;
using AwA.Arc.Terminal;

namespace JxTerminal.Services.Terminal;

/// <summary>
/// The backend handed to the Arc <c>TerminalView</c>: forwards everything to the tab's
/// <see cref="ManagedVtBackend"/> but turns Ctrl+wheel into font zoom. The view consumes wheel events on its
/// drawing surface (encoding them for the remote program or scrolling) before any ancestor sees them, and
/// AwAUI has no capture phase for wheel, so the backend calls it makes are the only place to intercept.
/// </summary>
public sealed class TerminalViewBackend : ITerminalBackend
{
    private readonly ManagedVtBackend _inner;
    private readonly Action<int> _zoom;
    private bool _swallowNextScroll;

    /// <param name="inner">The tab's backend (owned and disposed by the tab, not by this wrapper).</param>
    /// <param name="zoom">Receives +1 (zoom in) or -1 (zoom out) per Ctrl+wheel step.</param>
    public TerminalViewBackend(ManagedVtBackend inner, Action<int> zoom)
    {
        _inner = inner;
        _zoom = zoom;
    }

    public int Columns => _inner.Columns;
    public int Rows => _inner.Rows;
    public string Title => _inner.Title;
    public bool BracketedPasteMode => _inner.BracketedPasteMode;
    public bool ApplicationCursorKeys => _inner.ApplicationCursorKeys;
    public bool IsAlternateScreen => _inner.IsAlternateScreen;
    public TerminalPalette Palette { get => _inner.Palette; set => _inner.Palette = value; }
    public TerminalInputModeState InputModes => _inner.InputModes;
    public int? LastCommandExitCode => _inner.LastCommandExitCode;

    public event EventHandler? FrameChanged { add => _inner.FrameChanged += value; remove => _inner.FrameChanged -= value; }
    public event EventHandler? Bell { add => _inner.Bell += value; remove => _inner.Bell -= value; }
    public event EventHandler<string>? TitleChanged { add => _inner.TitleChanged += value; remove => _inner.TitleChanged -= value; }
    public event EventHandler<byte[]>? OutputReady { add => _inner.OutputReady += value; remove => _inner.OutputReady -= value; }

    public event EventHandler<TerminalShellCommandEvent>? ShellCommandChanged
    {
        add => _inner.ShellCommandChanged += value;
        remove => _inner.ShellCommandChanged -= value;
    }

    public event EventHandler<TerminalClipboardRequest>? ClipboardRequested
    {
        add => _inner.ClipboardRequested += value;
        remove => _inner.ClipboardRequested -= value;
    }

    public void Feed(ReadOnlySpan<byte> utf8Bytes) => _inner.Feed(utf8Bytes);
    public void Feed(string text) => _inner.Feed(text);
    public void Resize(int columns, int rows) => _inner.Resize(columns, rows);
    public void Reset() => _inner.Reset();

    public void Scroll(ViewportScroll scroll)
    {
        // The view scrolls right after asking for wheel bytes; skip that scroll when the wheel zoomed instead.
        if (_swallowNextScroll)
        {
            _swallowNextScroll = false;
            return;
        }

        _inner.Scroll(scroll);
    }

    public void Select(SelectionRequest request) => _inner.Select(request);
    public void ClearSelection() => _inner.ClearSelection();
    public string GetSelectedText(TextFormat format = TextFormat.Plain) => _inner.GetSelectedText(format);
    public void Search(string? needle) => _inner.Search(needle);
    public void NextMatch() => _inner.NextMatch();
    public void PreviousMatch() => _inner.PreviousMatch();
    public byte[] EncodeKey(TerminalKeyEvent keyEvent) => _inner.EncodeKey(keyEvent);
    public byte[] EncodeMouse(TerminalMouseEvent mouseEvent) => _inner.EncodeMouse(mouseEvent);
    public byte[] EncodeFocus(bool focused) => _inner.EncodeFocus(focused);

    public byte[] EncodeWheel(int deltaLines, int column, int row, TerminalKeyModifiers modifiers = TerminalKeyModifiers.None)
    {
        _swallowNextScroll = false;
        if ((modifiers & TerminalKeyModifiers.Control) != 0 && deltaLines != 0)
        {
            _swallowNextScroll = true;
            _zoom(deltaLines < 0 ? 1 : -1);
            return [];
        }

        return _inner.EncodeWheel(deltaLines, column, row, modifiers);
    }

    public FrameSnapshot CaptureFrame() => _inner.CaptureFrame();

    public void Dispose()
    {
    }
}
