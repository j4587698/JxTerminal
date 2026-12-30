using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AwA.Arc;
using AwAUI.UI;
using JxTerminal.Models;
using JxTerminal.Services;
using JxTerminal.Services.Ai;

namespace JxTerminal.Stores;

/// <summary>
/// Per-tab AI assistant: keeps the conversation shown by the Arc chat thread, drives the
/// tool-calling loop and bridges the model's read_terminal / send_input tools to the terminal.
/// UI-thread only.
/// </summary>
public sealed class AiAssistant
{
    public const string UserId = "me";
    public const string AssistantId = "assistant";
    public const string ToolId = "tool";

    /// <summary>Fallback tool-call round limit when the setting is unset.</summary>
    public const int DefaultMaxToolRounds = 25;

    /// <summary>Character budget for one read_terminal result.</summary>
    private const int MaxReadChars = 6000;

    public delegate Task<AiCompletionResult> CompletionHandler(IReadOnlyList<AiChatMessage> history, CancellationToken ct);

    private readonly TerminalSettings _settings;
    private readonly Func<int, Task<string>> _readTerminalAsync;
    private readonly Action<string> _sendInput;
    private readonly Func<string, string, Task<bool>> _confirmAsync;
    private readonly string _sessionDescription;
    private readonly CompletionHandler _complete;
    private readonly List<AiChatMessage> _history = new();
    private readonly State<bool> _isBusy = new(false);
    private CancellationTokenSource? _runCts;
    private int _nextMessageId;

    public AiAssistant(
        TerminalSettings settings,
        Func<int, Task<string>> readTerminalAsync,
        Action<string> sendInput,
        Func<string, string, Task<bool>> confirmAsync,
        string sessionDescription,
        CompletionHandler? complete = null)
    {
        _settings = settings;
        _readTerminalAsync = readTerminalAsync;
        _sendInput = sendInput;
        _confirmAsync = confirmAsync;
        _sessionDescription = sessionDescription;
        if (complete == null)
        {
            var service = new AiService();
            complete = (history, ct) => service.CompleteAsync(_settings.AiEndpoint, _settings.AiApiKey, _settings.AiModel, history, ct);
        }
        _complete = complete;
        Reset();
    }

    public ObservableCollection<ChatMessage> Messages { get; } = new();

    public bool IsBusy { get => _isBusy.Value; private set => _isBusy.Value = value; }

    /// <summary>Mirrors the shared settings object, so the banner updates as soon as AI is configured.</summary>
    public bool IsAiConfigured => _settings.IsAiConfigured;

    /// <summary>Participants of the chat thread (display names follow the UI language).</summary>
    public static IReadOnlyList<ChatParticipant> Participants
    {
        get
        {
            var l = LocalizationService.Instance;
            return
            [
                new ChatParticipant(UserId, l["You"]),
                new ChatParticipant(AssistantId, l["AiAssistant"]),
                new ChatParticipant(ToolId, l["AiToolActivity"]),
            ];
        }
    }

    /// <summary>Text of the latest assistant reply (copy button).</summary>
    public string? LastReply => Messages.LastOrDefault(m => m.AuthorId == AssistantId)?.Text;

    private void AddMessage(string authorId, string text, ChatMessageFormat format)
    {
        Messages.Add(new ChatMessage($"m{Interlocked.Increment(ref _nextMessageId)}", authorId, text, DateTimeOffset.Now)
        {
            Format = format,
        });
    }

    private void AddAssistant(string text) => AddMessage(AssistantId, text, ChatMessageFormat.Markdown);

    // User input and tool activity stay plain so shell commands are never reinterpreted as Markdown.
    private void AddUser(string text) => AddMessage(UserId, text, ChatMessageFormat.PlainText);

    private void AddTool(string text) => AddMessage(ToolId, text, ChatMessageFormat.PlainText);

    private void Reset()
    {
        Messages.Clear();
        _history.Clear();
        _history.Add(AiChatMessage.System(string.Format(LocalizationService.Instance["AiSystemPrompt"], _sessionDescription)));
        AddAssistant(LocalizationService.Instance["AiWelcome"]);
    }

    public void Clear()
    {
        Stop();
        Reset();
    }

    /// <summary>Stops the running request; the conversation keeps what was already exchanged.</summary>
    public void Stop() => _runCts?.Cancel();

    public Task SendAsync(string text)
    {
        text = text?.Trim() ?? string.Empty;
        if (text.Length == 0 || IsBusy) return Task.CompletedTask;
        return RunConversationAsync(text, screenSnapshot: null);
    }

    /// <summary>One-click action: analyze the visible screen and act on it.</summary>
    public async Task AnalyzeScreenAsync()
    {
        if (IsBusy) return;

        string snapshot;
        try
        {
            snapshot = await _readTerminalAsync(0);
        }
        catch (Exception ex)
        {
            snapshot = $"({ex.Message})";
        }

        await RunConversationAsync(LocalizationService.Instance["AiAnalyzeRequest"], snapshot);
    }

    private async Task RunConversationAsync(string userText, string? screenSnapshot)
    {
        var l = LocalizationService.Instance;

        if (!_settings.IsAiConfigured)
        {
            AddAssistant(l["AiNotConfigured"]);
            return;
        }

        AddUser(userText);
        _history.Add(AiChatMessage.User(screenSnapshot != null ? $"{userText}\n\n```\n{screenSnapshot}\n```" : userText));

        IsBusy = true;
        using var cts = new CancellationTokenSource();
        _runCts = cts;
        // Tool calls of the current turn that have no result yet. An assistant tool_calls message must be followed
        // by a result for every call id, otherwise OpenAI-compatible endpoints reject the whole history (HTTP 400).
        List<AiToolCall>? unanswered = null;
        try
        {
            var maxRounds = _settings.AiMaxToolRounds > 0 ? _settings.AiMaxToolRounds : DefaultMaxToolRounds;
            for (var round = 0; round < maxRounds; round++)
            {
                var result = await _complete(_history, cts.Token);
                cts.Token.ThrowIfCancellationRequested();

                if (!result.HasToolCalls)
                {
                    var reply = string.IsNullOrWhiteSpace(result.Text) ? l["AiEmptyReply"] : result.Text!;
                    _history.Add(AiChatMessage.Assistant(reply));
                    AddAssistant(reply);
                    return;
                }

                // Record the tool-call turn, execute each tool and feed the results back.
                _history.Add(new AiChatMessage("assistant", result.Text ?? "") { ToolCalls = result.ToolCalls.ToList() });
                unanswered = result.ToolCalls.ToList();
                foreach (var call in result.ToolCalls)
                {
                    cts.Token.ThrowIfCancellationRequested();
                    var execution = await ExecuteToolAsync(call);
                    AddTool(execution.DisplayLine);
                    _history.Add(AiChatMessage.ToolResult(call.Id, execution.ResultForModel));
                    unanswered.Remove(call);
                }
                unanswered = null;
            }

            AddAssistant(string.Format(l["AiTooManyRounds"], maxRounds));
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            AnswerPendingToolCalls(unanswered, "cancelled by user");
            AddTool(l["AiStopped"]);
        }
        catch (Exception ex)
        {
            AnswerPendingToolCalls(unanswered, $"error: {ex.Message}");
            AppLog.Warn($"AI request failed: {ex.Message}");
            AddAssistant($"{l["AiErrorPrefix"]}{ex.Message}");
        }
        finally
        {
            _runCts = null;
            IsBusy = false;
        }
    }

    private void AnswerPendingToolCalls(List<AiToolCall>? calls, string result)
    {
        if (calls == null) return;
        foreach (var call in calls)
        {
            _history.Add(AiChatMessage.ToolResult(call.Id, result));
        }
    }

    private sealed record ToolExecution(string DisplayLine, string ResultForModel);

    private async Task<ToolExecution> ExecuteToolAsync(AiToolCall call)
    {
        var l = LocalizationService.Instance;

        switch (call.Name)
        {
            case "read_terminal":
            {
                var lines = 0;
                if (call.Arguments.TryGetPropertyValue("lines", out var linesNode)
                    && int.TryParse(linesNode?.ToString(), out var parsed) && parsed > 0)
                {
                    lines = parsed;
                }

                var text = await _readTerminalAsync(lines);
                if (text.Length > MaxReadChars) text = text[^MaxReadChars..];

                var display = string.Format(l["AiToolRead"], lines > 0 ? lines.ToString() : l["AiVisibleScreen"]);
                return new ToolExecution(display, text.Length == 0 ? "(empty screen)" : text);
            }

            case "send_input":
            {
                var text = call.Arguments.TryGetPropertyValue("text", out var textNode) ? textNode?.GetValue<string>() ?? "" : "";
                var enter = call.Arguments.TryGetPropertyValue("enter", out var enterNode) && enterNode?.GetValue<bool>() == true;

                if (string.IsNullOrEmpty(text))
                    return new ToolExecution(l["AiToolWriteEmpty"], "error: empty text");

                var shown = text + (enter ? " ⏎" : "");
                if (!_settings.AiAutoApproveCommands
                    && !await _confirmAsync(l["AiConfirmRunTitle"], string.Format(l["AiConfirmRunMessage"], shown)))
                {
                    return new ToolExecution(l["AiToolWriteDenied"], "denied by user");
                }

                _sendInput(enter ? text + "\r" : text);
                return new ToolExecution(string.Format(l["AiToolWrote"], shown), "ok");
            }

            default:
                return new ToolExecution(string.Format(l["AiToolUnknown"], call.Name), $"error: unknown tool '{call.Name}'");
        }
    }
}
