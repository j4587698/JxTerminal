using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AwAUI.UI;

namespace JxTerminal.Services.Dialog;

public enum DialogKind
{
    Message,
    Confirm,
    Input,
}

/// <summary>One pending dialog; rendered by <c>DialogHost.awaui</c> and completed by its buttons.</summary>
public sealed class DialogRequest
{
    private readonly Action<DialogRequest, object?> _complete;

    internal DialogRequest(DialogKind kind, string title, string message, Action<DialogRequest, object?> complete)
    {
        Kind = kind;
        Title = title;
        Message = message;
        _complete = complete;
    }

    public DialogKind Kind { get; }
    public string Title { get; }
    public string Message { get; }
    public string? ConfirmText { get; init; }
    public bool Danger { get; init; }
    public bool IsPassword { get; init; }

    /// <summary>Text typed into an input dialog.</summary>
    public State<string> Input { get; } = new("");

    /// <summary>Accepts the dialog (OK / confirm / submit).</summary>
    public void Accept() => _complete(this, Kind == DialogKind.Input ? Input.Peek() : true);

    /// <summary>Dismisses the dialog (cancel button, Escape, outside click).</summary>
    public void Dismiss() => _complete(this, null);
}

/// <summary>
/// Reactive dialog store. Dialogs stack: a prompt raised while another dialog is open renders on top
/// and the one below resumes when it closes. Every entry point is safe to call from any thread.
/// </summary>
public class DialogService : IDialogService
{
    private static DialogService? _instance;
    public static DialogService Instance => _instance ??= new DialogService();

    private readonly State<IReadOnlyList<DialogRequest>> _requests = new(Array.Empty<DialogRequest>());
    private readonly Dictionary<DialogRequest, Action<object?>> _completions = new();

    /// <summary>Open dialogs, bottom to top.</summary>
    public IReadOnlyList<DialogRequest> Requests => _requests.Value;

    private Task<object?> Push(DialogRequest request)
    {
        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        UiThread.Run(() =>
        {
            _completions[request] = r => tcs.TrySetResult(r);
            var list = new List<DialogRequest>(_requests.Peek()) { request };
            _requests.Value = list;
        });
        return tcs.Task;
    }

    private void Complete(DialogRequest request, object? result)
    {
        UiThread.Run(() =>
        {
            if (!_completions.Remove(request, out var complete)) return;
            var list = new List<DialogRequest>(_requests.Peek());
            list.Remove(request);
            _requests.Value = list;
            complete(result);
        });
    }

    public void CloseDialog()
    {
        UiThread.Run(() =>
        {
            var list = _requests.Peek();
            if (list.Count > 0) list[^1].Dismiss();
        });
    }

    public void ShowMessage(string title, string message)
    {
        _ = Push(new DialogRequest(DialogKind.Message, title, message, Complete));
    }

    public async Task<bool> ShowConfirmAsync(string title, string message, string? confirmText = null, bool danger = false)
    {
        var result = await Push(new DialogRequest(DialogKind.Confirm, title, message, Complete)
        {
            ConfirmText = confirmText,
            Danger = danger,
        });
        return result is true;
    }

    public async Task<string?> ShowInputAsync(string title, string message, bool isPassword = false, string? defaultValue = null)
    {
        var request = new DialogRequest(DialogKind.Input, title, message, Complete) { IsPassword = isPassword };
        request.Input.Value = defaultValue ?? string.Empty;
        return await Push(request) as string;
    }

    public Task<string?> ShowPasswordAsync(string title, string message)
        => ShowInputAsync(title, message, isPassword: true);
}
