using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using AwA.Arc.Terminal;

namespace JxTerminal.Models;

/// <summary>
/// Local shell session hosted in a native pseudo terminal (ConPTY on Windows, POSIX PTY elsewhere)
/// through AwA.Arc.Terminal's <see cref="TerminalPty"/>.
/// </summary>
public class PtyLocalShellSession : ITerminalSession
{
    private readonly string _shellKind;
    private ITerminalPty? _pty;
    private volatile bool _isConnected;
    // Stateful so multi-byte characters split across reads survive.
    private readonly Decoder _decoder;
    private readonly Encoding _encoding;
    private readonly object _decodeLock = new();
    // Guards against raising Disconnected more than once per connection lifetime.
    private int _disconnectedInvoked;

    // Window dimensions (persist across the connect lifecycle so the PTY starts at the real size)
    private int _cols = 80;
    private int _rows = 24;

    public event Action<string>? DataReceived;
    public event Action? Connected;
    public event Action? Disconnected;
    public event Action<Exception>? ErrorOccurred;

    public bool IsConnected => _isConnected;

    private readonly object _writeLock = new();

    public PtyLocalShellSession(string shellKind = "Auto")
    {
        _shellKind = shellKind;
        // Modern ConPTY (Windows 10/11) and Unix PTYs emit and consume UTF-8 across the VT pipe.
        _encoding = new UTF8Encoding(false);
        _decoder = _encoding.GetDecoder();
    }

    /// <summary>
    /// Resolves the requested shell kind to a platform executable.
    /// Accepts preset names (Auto/PowerShell/Cmd/Wsl/Bash) or an explicit path.
    /// Falls back to the platform default when the request cannot be honoured.
    /// </summary>
    internal static string ResolveShell(string shellKind)
    {
        var isWindows = RuntimeInformation.IsOSPlatform(OSPlatform.Windows);
        var kind = (shellKind ?? "Auto").Trim();

        // Explicit path from a saved connection: use it verbatim when it exists.
        if (kind.Contains('/') || kind.Contains('\\') || kind.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return File.Exists(kind) ? kind : DefaultShell(isWindows);
        }

        switch (kind)
        {
            case "PowerShell" when isWindows:
            {
                var pwsh = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "PowerShell", "7", "pwsh.exe");
                return File.Exists(pwsh)
                    ? pwsh
                    : Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");
            }
            case "Cmd" when isWindows:
                return Path.Combine(Environment.SystemDirectory, "cmd.exe");
            case "Wsl" when isWindows && File.Exists(Path.Combine(Environment.SystemDirectory, "wsl.exe")):
                return Path.Combine(Environment.SystemDirectory, "wsl.exe");
            case "Bash" when !isWindows:
                return "/bin/bash";
        }

        return DefaultShell(isWindows);
    }

    private static string DefaultShell(bool isWindows)
        => isWindows
            ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
            : Environment.GetEnvironmentVariable("SHELL") is { Length: > 0 } sh ? sh : "/bin/bash";

    public async Task ConnectAsync()
    {
        try
        {
            var options = new TerminalPtyOptions
            {
                FileName = ResolveShell(_shellKind),
                Columns = _cols > 0 ? _cols : 80,
                Rows = _rows > 0 ? _rows : 24,
                WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                Term = "xterm-256color",
                Environment = new Dictionary<string, string?>
                {
                    ["COLORTERM"] = "truecolor"
                }
            };

            Interlocked.Exchange(ref _disconnectedInvoked, 0);
            // Spawning a ConPTY host can take a moment; keep it off the UI thread.
            _pty = await Task.Run(() => TerminalPty.Start(options, OnOutput, OnExited));
            _isConnected = !_pty.HasExited;
            if (!_isConnected)
            {
                FireDisconnectedOnce();
                return;
            }

            Connected?.Invoke();
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
    }

    private void OnOutput(object? sender, byte[] bytes)
    {
        if (bytes.Length == 0) return;
        string text;
        // Stateful decode keeps UTF-8 sequences that span read boundaries intact.
        lock (_decodeLock)
        {
            var chars = new char[_decoder.GetCharCount(bytes, 0, bytes.Length, false)];
            int count = _decoder.GetChars(bytes, 0, bytes.Length, chars, 0, false);
            if (count == 0) return;
            text = new string(chars, 0, count);
        }
        DataReceived?.Invoke(text);
    }

    private void OnExited(object? sender, int exitCode) => FireDisconnectedOnce();

    private void FireDisconnectedOnce()
    {
        if (Interlocked.Exchange(ref _disconnectedInvoked, 1) == 0)
        {
            _isConnected = false;
            Disconnected?.Invoke();
        }
    }

    public void Send(string data)
    {
        var pty = _pty;
        if (pty == null || !_isConnected) return;
        try
        {
            byte[] bytes = _encoding.GetBytes(data);
            lock (_writeLock)
            {
                pty.Write(bytes);
            }
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void Resize(int rows, int cols, int width, int height)
    {
        if (cols <= 0 || rows <= 0) return;
        _cols = cols;
        _rows = rows;

        var pty = _pty;
        if (pty == null || !_isConnected) return;
        try
        {
            pty.Resize(cols, rows);
        }
        catch (Exception ex)
        {
            ErrorOccurred?.Invoke(ex);
        }
    }

    public void Dispose()
    {
        var pty = Interlocked.Exchange(ref _pty, null);
        if (pty != null)
        {
            pty.OutputReceived -= OnOutput;
            pty.Exited -= OnExited;
            try { pty.Kill(); } catch { }
            try { pty.Dispose(); } catch { }
        }

        FireDisconnectedOnce();
    }
}