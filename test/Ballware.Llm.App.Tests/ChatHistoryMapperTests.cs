using System.Text.Json;
using Ballware.Llm.App.Chat;
using Ballware.Llm.Data.Public;
using DevExpress.AIIntegration.Blazor.Chat;
using Microsoft.Extensions.AI;
using BallwareChatRole = Ballware.Llm.Inference.ChatRole;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class ChatHistoryMapperTests
{
    [Test]
    public void ToInferenceHistoryExpandsToolRowIntoRequestAndResult()
    {
        var history = ChatHistoryMapper.ToInferenceHistory(new[]
        {
            Message("user", "Welche Posten sind offen?"),
            Message("tool", PayloadJson("call-1", "origins.query", "3 offene Posten")),
            Message("assistant", "Es gibt 3 offene Posten.")
        });

        Assert.That(history, Has.Count.EqualTo(4));

        Assert.That(history[0].Role, Is.EqualTo(BallwareChatRole.User));
        Assert.That(history[0].Content, Is.EqualTo("Welche Posten sind offen?"));

        Assert.That(history[1].Role, Is.EqualTo(BallwareChatRole.Assistant));
        Assert.That(history[1].Content, Is.Empty);
        Assert.That(history[1].Contents!.Single(), Is.InstanceOf<FunctionCallContent>());
        Assert.That(((FunctionCallContent)history[1].Contents!.Single()).CallId, Is.EqualTo("call-1"));

        Assert.That(history[2].Role, Is.EqualTo(BallwareChatRole.Tool));
        Assert.That(history[2].Contents!.Single(), Is.InstanceOf<FunctionResultContent>());
        Assert.That(((FunctionResultContent)history[2].Contents!.Single()).Result, Is.EqualTo("3 offene Posten"));

        Assert.That(history[3].Role, Is.EqualTo(BallwareChatRole.Assistant));
        Assert.That(history[3].Content, Is.EqualTo("Es gibt 3 offene Posten."));
    }

    [Test]
    public void ToInferenceHistoryPassesPlainMessagesThrough()
    {
        var history = ChatHistoryMapper.ToInferenceHistory(new[]
        {
            Message("user", "Hallo"),
            Message("assistant", "Guten Tag!")
        });

        Assert.That(history, Has.Count.EqualTo(2));
        Assert.That(history[0].Role, Is.EqualTo(BallwareChatRole.User));
        Assert.That(history[1].Role, Is.EqualTo(BallwareChatRole.Assistant));
        Assert.That(history[1].Contents, Is.Null);
    }

    [Test]
    public void ToInferenceHistorySkipsMalformedToolRow()
    {
        var history = ChatHistoryMapper.ToInferenceHistory(new[]
        {
            Message("user", "Hallo"),
            Message("tool", "{broken"),
            Message("assistant", "Hi!")
        });

        Assert.That(history, Has.Count.EqualTo(2));
    }

    [Test]
    public void ToUiMessagesMergesToolRowWithFollowingAnswer()
    {
        var uiMessages = ChatHistoryMapper.ToUiMessages(new[]
        {
            Message("user", "Welche Posten sind offen?"),
            Message("tool", PayloadJson("call-1", "origins.query", "3 offene Posten")),
            Message("assistant", "Es gibt 3 offene Posten.")
        });

        Assert.That(uiMessages, Has.Count.EqualTo(2));

        Assert.That(uiMessages[0].Role, Is.EqualTo(ChatMessageRole.User));
        Assert.That(uiMessages[0].Text, Is.EqualTo("Welche Posten sind offen?"));

        var answer = uiMessages[1];

        Assert.That(answer.Role, Is.EqualTo(ChatMessageRole.Assistant));
        Assert.That(answer.Text, Is.EqualTo("Es gibt 3 offene Posten."));
        Assert.That(answer.FunctionCalls, Has.Count.EqualTo(1));
        Assert.That(answer.FunctionCalls[0].Request!.Name, Is.EqualTo("origins.query"));
        Assert.That(answer.FunctionCalls[0].Result!.Result, Is.EqualTo("3 offene Posten"));
        Assert.That(answer.Contents, Has.Count.EqualTo(3));
        Assert.That(answer.Contents[0], Is.InstanceOf<FunctionCallContent>());
        Assert.That(answer.Contents[1], Is.InstanceOf<FunctionResultContent>());
        Assert.That(answer.Contents[2], Is.InstanceOf<TextContent>());
    }

    [Test]
    public void ToUiMessagesRendersToolRowWithoutAnswerStandalone()
    {
        var uiMessages = ChatHistoryMapper.ToUiMessages(new[]
        {
            Message("tool", PayloadJson("call-1", "origins.query", "3 offene Posten"))
        });

        Assert.That(uiMessages, Has.Count.EqualTo(1));
        Assert.That(uiMessages[0].Role, Is.EqualTo(ChatMessageRole.Assistant));
        Assert.That(uiMessages[0].Text, Is.Empty);
        Assert.That(uiMessages[0].FunctionCalls, Has.Count.EqualTo(1));
    }

    [Test]
    public void ToUiMessagesKeepsMultipleExchangesInOneMessage()
    {
        var uiMessages = ChatHistoryMapper.ToUiMessages(new[]
        {
            Message("tool", PayloadJson("call-1", "first", "result-1")),
            Message("tool", PayloadJson("call-2", "second", "result-2")),
            Message("assistant", "Beide Abfragen sind done.")
        });

        Assert.That(uiMessages, Has.Count.EqualTo(1));
        Assert.That(uiMessages[0].FunctionCalls, Has.Count.EqualTo(2));
        Assert.That(uiMessages[0].FunctionCalls.Select(call => call.Request!.CallId), Is.EqualTo(new[] { "call-1", "call-2" }));
        Assert.That(uiMessages[0].Contents, Has.Count.EqualTo(5));
    }

    [Test]
    public void ToUiMessagesPassesPlainMessagesThrough()
    {
        var uiMessages = ChatHistoryMapper.ToUiMessages(new[]
        {
            Message("user", "Hallo"),
            Message("assistant", "Guten Tag!")
        });

        Assert.That(uiMessages, Has.Count.EqualTo(2));
        Assert.That(uiMessages[0].Role, Is.EqualTo(ChatMessageRole.User));
        Assert.That(uiMessages[1].Role, Is.EqualTo(ChatMessageRole.Assistant));
        Assert.That(uiMessages[1].FunctionCalls, Is.Empty);
    }

    private static ChatSessionMessage Message(string role, string content) => new()
    {
        Role = role,
        Content = content,
        Sequence = 1
    };

    private static string PayloadJson(string callId, string name, string result) =>
        JsonSerializer.Serialize(new ToolCallPayload
        {
            CallId = callId,
            Name = name,
            Result = result
        });
}