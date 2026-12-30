using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using JxTerminal.Models;
using JxTerminal.Services.Ai;
using JxTerminal.Stores;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JxTerminal.Tests;

[TestClass]
public class AiAssistantTests
{
    private static TerminalSettings Configured(bool autoApprove) => new()
    {
        AiEndpoint = "https://ai.example/v1",
        AiApiKey = "test-key",
        AiModel = "test-model",
        AiAutoApproveCommands = autoApprove,
    };

    private static AiCompletionResult ToolCalls(params AiToolCall[] calls) => new(null, calls);

    private static AiCompletionResult Reply(string text) => new(text, Array.Empty<AiToolCall>());

    [TestMethod]
    public async Task SendAsync_RunsToolsAndFeedsResultsBackToTheModel()
    {
        var reads = new List<int>();
        var sent = new List<string>();
        var rounds = new List<IReadOnlyList<AiChatMessage>>();
        var ai = new AiAssistant(
            Configured(autoApprove: true),
            lines => { reads.Add(lines); return Task.FromResult("$ uptime\n 10:00 up 3 days"); },
            sent.Add,
            (_, _) => throw new AssertFailedException("auto-approve must not ask for confirmation"),
            "alice@host",
            (history, _) =>
            {
                rounds.Add(history.ToList());
                return Task.FromResult(rounds.Count == 1
                    ? ToolCalls(
                        new AiToolCall("c1", "read_terminal", new JsonObject { ["lines"] = 40 }),
                        new AiToolCall("c2", "send_input", new JsonObject { ["text"] = "df -h", ["enter"] = true }))
                    : Reply("Disk usage looks fine."));
            });

        await ai.SendAsync("check the server");

        Assert.IsFalse(ai.IsBusy);
        CollectionAssert.AreEqual(new[] { 40 }, reads);
        CollectionAssert.AreEqual(new[] { "df -h\r" }, sent);
        Assert.AreEqual(2, rounds.Count);

        var toolResults = rounds[1].Where(m => m.Role == "tool").ToList();
        Assert.AreEqual(2, toolResults.Count);
        Assert.AreEqual("c1", toolResults[0].ToolCallId);
        StringAssert.Contains(toolResults[0].Content, "10:00 up 3 days");
        Assert.AreEqual("ok", toolResults[1].Content);

        var last = ai.Messages[^1];
        Assert.AreEqual(AiAssistant.AssistantId, last.AuthorId);
        Assert.AreEqual("Disk usage looks fine.", last.Text);
        Assert.AreEqual("Disk usage looks fine.", ai.LastReply);
        Assert.AreEqual(2, ai.Messages.Count(m => m.AuthorId == AiAssistant.ToolId));
    }

    [TestMethod]
    public async Task SendAsync_DeniedCommandIsNotSentAndModelIsTold()
    {
        var sent = new List<string>();
        var rounds = new List<IReadOnlyList<AiChatMessage>>();
        var ai = new AiAssistant(
            Configured(autoApprove: false),
            _ => Task.FromResult(""),
            sent.Add,
            (_, _) => Task.FromResult(false),
            "alice@host",
            (history, _) =>
            {
                rounds.Add(history.ToList());
                return Task.FromResult(rounds.Count == 1
                    ? ToolCalls(new AiToolCall("c1", "send_input", new JsonObject { ["text"] = "rm -rf /tmp/x", ["enter"] = true }))
                    : Reply("Okay, I won't run it."));
            });

        await ai.SendAsync("clean tmp");

        Assert.AreEqual(0, sent.Count);
        Assert.AreEqual("denied by user", rounds[1].Single(m => m.Role == "tool").Content);
    }

    [TestMethod]
    public async Task Stop_CancelsRunningRequestAndClearsBusy()
    {
        var started = new TaskCompletionSource();
        var ai = new AiAssistant(
            Configured(autoApprove: true),
            _ => Task.FromResult(""),
            _ => { },
            (_, _) => Task.FromResult(true),
            "alice@host",
            async (_, ct) =>
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return Reply("unreachable");
            });

        var run = ai.SendAsync("long question");
        await started.Task;
        Assert.IsTrue(ai.IsBusy);

        ai.Stop();
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.IsFalse(ai.IsBusy);
        Assert.AreEqual(AiAssistant.ToolId, ai.Messages[^1].AuthorId);
    }

    [TestMethod]
    public async Task Stop_DuringToolRound_AnswersEveryToolCallSoLaterRequestsStayValid()
    {
        AiAssistant ai = null!;
        var rounds = new List<IReadOnlyList<AiChatMessage>>();
        ai = new AiAssistant(
            Configured(autoApprove: true),
            _ => { ai.Stop(); return Task.FromResult("screen"); },
            _ => { },
            (_, _) => Task.FromResult(true),
            "alice@host",
            (history, _) =>
            {
                rounds.Add(history.ToList());
                return Task.FromResult(rounds.Count == 1
                    ? ToolCalls(
                        new AiToolCall("c1", "read_terminal", new JsonObject()),
                        new AiToolCall("c2", "send_input", new JsonObject { ["text"] = "ls", ["enter"] = true }))
                    : Reply("done"));
            });

        await ai.SendAsync("first");
        Assert.IsFalse(ai.IsBusy);

        await ai.SendAsync("second");

        var history = rounds[^1];
        var callIds = history.Where(m => m.ToolCalls != null).SelectMany(m => m.ToolCalls!).Select(c => c.Id).ToList();
        var answeredIds = history.Where(m => m.Role == "tool").Select(m => m.ToolCallId).ToList();
        CollectionAssert.AreEquivalent(new[] { "c1", "c2" }, callIds);
        CollectionAssert.AreEquivalent(callIds, answeredIds, "every tool call must have a result before the next user message");
        Assert.AreEqual("cancelled by user", history.Single(m => m.ToolCallId == "c2").Content);
        Assert.AreEqual("done", ai.LastReply);
    }

    [TestMethod]
    public async Task SendAsync_WithoutConfigurationNeverCallsTheModel()
    {
        var called = false;
        var ai = new AiAssistant(
            new TerminalSettings(),
            _ => Task.FromResult(""),
            _ => { },
            (_, _) => Task.FromResult(true),
            "local",
            (_, _) => { called = true; return Task.FromResult(Reply("x")); });

        await ai.SendAsync("hello");

        Assert.IsFalse(called);
        Assert.IsFalse(ai.IsBusy);
        Assert.IsFalse(ai.Messages.Any(m => m.AuthorId == AiAssistant.UserId));
    }
}
