using Ballware.Llm.Inference;
using Microsoft.Extensions.AI;
using ChatRole = Microsoft.Extensions.AI.ChatRole;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class ToolCallExchangeTrackerTests
{
    [Test]
    public void TrackPairsRequestWithResult()
    {
        var tracker = new ToolCallExchangeTracker();

        tracker.Track(new ChatResponseUpdate(
            ChatRole.Assistant,
            new AIContent[] { new FunctionCallContent("call-1", "origins.query", new Dictionary<string, object?> { ["query"] = "offen" }) }));
        tracker.Track(new ChatResponseUpdate(
            ChatRole.Tool,
            new AIContent[] { new FunctionResultContent("call-1", "3 offene Posten") }));

        Assert.That(tracker.Exchanges, Has.Count.EqualTo(1));

        var exchange = tracker.Exchanges[0];

        Assert.That(exchange.Request.CallId, Is.EqualTo("call-1"));
        Assert.That(exchange.Request.Name, Is.EqualTo("origins.query"));
        Assert.That(exchange.Request.Arguments!["query"], Is.EqualTo("offen"));
        Assert.That(exchange.Result.CallId, Is.EqualTo("call-1"));
        Assert.That(exchange.Result.Result, Is.EqualTo("3 offene Posten"));
    }

    [Test]
    public void TrackLeavesUnpairedRequestIncomplete()
    {
        var tracker = new ToolCallExchangeTracker();

        tracker.Track(new ChatResponseUpdate(
            ChatRole.Assistant,
            new AIContent[] { new FunctionCallContent("call-1", "origins.query") }));

        Assert.That(tracker.Exchanges, Is.Empty);
    }

    [Test]
    public void TrackSkipsResultWithoutRequest()
    {
        var tracker = new ToolCallExchangeTracker();

        tracker.Track(new ChatResponseUpdate(
            ChatRole.Tool,
            new AIContent[] { new FunctionResultContent("call-unknown", "result") }));

        Assert.That(tracker.Exchanges, Is.Empty);
    }

    [Test]
    public void TrackPreservesExchangeOrder()
    {
        var tracker = new ToolCallExchangeTracker();

        tracker.Track(new ChatResponseUpdate(
            ChatRole.Assistant,
            new AIContent[] { new FunctionCallContent("call-1", "first") }));
        tracker.Track(new ChatResponseUpdate(
            ChatRole.Assistant,
            new AIContent[] { new FunctionCallContent("call-2", "second") }));
        tracker.Track(new ChatResponseUpdate(
            ChatRole.Tool,
            new AIContent[] { new FunctionResultContent("call-2", "result-2") }));
        tracker.Track(new ChatResponseUpdate(
            ChatRole.Tool,
            new AIContent[] { new FunctionResultContent("call-1", "result-1") }));

        Assert.That(tracker.Exchanges.Select(exchange => exchange.Request.CallId), Is.EqualTo(new[] { "call-2", "call-1" }));
    }

    [Test]
    public void TrackIgnoresTextAndNullUpdates()
    {
        var tracker = new ToolCallExchangeTracker();

        tracker.Track(null);
        tracker.Track(new ChatResponseUpdate(ChatRole.Assistant, "text delta"));

        Assert.That(tracker.Exchanges, Is.Empty);
    }
}