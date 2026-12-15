using Ballware.Llm.App.Chat;
using Microsoft.Extensions.AI;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class ChatUpdateNormalizerTests
{
    [Test]
    public void NormalizeSkipsNullUpdate()
    {
        Assert.That(ChatUpdateNormalizer.Normalize(null, "conv-1"), Is.Null);
    }

    [Test]
    public void NormalizeSkipsUpdateWithoutContent()
    {
        var update = new ChatResponseUpdate();

        Assert.That(ChatUpdateNormalizer.Normalize(update, "conv-1"), Is.Null);
    }

    [Test]
    public void NormalizeForcesAssistantRole()
    {
        var update = new ChatResponseUpdate(
            ChatRole.Tool,
            new AIContent[] { new FunctionResultContent("call-1", "result") });

        var normalized = ChatUpdateNormalizer.Normalize(update, "conv-1");

        Assert.That(normalized, Is.Not.Null);
        Assert.That(normalized!.Role, Is.EqualTo(ChatRole.Assistant));
        Assert.That(normalized.Contents.Count, Is.EqualTo(1));
    }

    [Test]
    public void NormalizeKeepsFunctionCallContent()
    {
        var call = new FunctionCallContent("call-1", "origins.query", new Dictionary<string, object?> { ["query"] = "offene Posten" });

        var update = new ChatResponseUpdate(ChatRole.Assistant, new AIContent[] { call });

        var normalized = ChatUpdateNormalizer.Normalize(update, null);

        Assert.That(normalized, Is.Not.Null);
        Assert.That(normalized!.Contents[0], Is.SameAs(call));
    }

    [Test]
    public void NormalizeAppliesConversationId()
    {
        var update = new ChatResponseUpdate(ChatRole.Assistant, "Hello");

        var normalized = ChatUpdateNormalizer.Normalize(update, "conv-1");

        Assert.That(normalized!.ConversationId, Is.EqualTo("conv-1"));
        Assert.That(normalized.Text, Is.EqualTo("Hello"));
    }

    [Test]
    public void ExtractReasoningConcatenatesDeltas()
    {
        AIContent[] contents =
        [
            new TextReasoningContent("I should "),
            new TextContent("visible "),
            new TextReasoningContent("call the tool.")
        ];

        Assert.That(ChatUpdateNormalizer.ExtractReasoning(contents), Is.EqualTo("I should call the tool."));
    }

    [Test]
    public void ExtractReasoningHandlesNullContents()
    {
        Assert.That(ChatUpdateNormalizer.ExtractReasoning(null), Is.Empty);
    }
}