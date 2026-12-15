using System.Text.Json;
using Ballware.Llm.App.Chat;
using Ballware.Llm.Inference;
using Microsoft.Extensions.AI;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class ToolCallPayloadTests
{
    [Test]
    public void RoundTripPreservesExchange()
    {
        var exchange = new ToolCallExchange(
            new FunctionCallContent("call-1", "origins.query", new Dictionary<string, object?> { ["query"] = "offene Posten" }),
            new FunctionResultContent("call-1", "3 offene Posten"));

        var json = JsonSerializer.Serialize(ToolCallPayload.From(exchange));
        var payload = ToolCallPayload.TryParse(json);

        Assert.That(payload, Is.Not.Null);
        Assert.That(payload!.CallId, Is.EqualTo("call-1"));
        Assert.That(payload.Name, Is.EqualTo("origins.query"));
        Assert.That(payload.Arguments!["query"], Is.EqualTo("offene Posten"));
        Assert.That(payload.Result, Is.EqualTo("3 offene Posten"));

        var restored = payload.ToExchange();

        Assert.That(restored.Request.CallId, Is.EqualTo("call-1"));
        Assert.That(restored.Request.Name, Is.EqualTo("origins.query"));
        Assert.That(restored.Request.Arguments!["query"], Is.EqualTo("offene Posten"));
        Assert.That(restored.Result.Result, Is.EqualTo("3 offene Posten"));
        Assert.That(restored.Result.Exception, Is.Null);
    }

    [Test]
    public void RoundTripPreservesException()
    {
        var exchange = new ToolCallExchange(
            new FunctionCallContent("call-1", "origins.query"),
            new FunctionResultContent("call-1", null) { Exception = new InvalidOperationException("backend down") });

        var payload = ToolCallPayload.TryParse(JsonSerializer.Serialize(ToolCallPayload.From(exchange)));

        Assert.That(payload, Is.Not.Null);
        Assert.That(payload!.Exception, Is.EqualTo("backend down"));

        var restored = payload.ToExchange();

        Assert.That(restored.Result.Exception, Is.InstanceOf<InvalidOperationException>());
        Assert.That(restored.Result.Exception!.Message, Is.EqualTo("backend down"));
    }

    [Test]
    public void TryParseReturnsNullForMalformedJson()
    {
        Assert.That(ToolCallPayload.TryParse("{not json"), Is.Null);
    }

    [Test]
    public void TryParseReturnsNullForEmptyInput()
    {
        Assert.That(ToolCallPayload.TryParse(null), Is.Null);
        Assert.That(ToolCallPayload.TryParse("   "), Is.Null);
    }
}