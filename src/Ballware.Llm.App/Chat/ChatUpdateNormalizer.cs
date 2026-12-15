using System.Text;
using Microsoft.Extensions.AI;

namespace Ballware.Llm.App.Chat;

/// <summary>
/// Bridges inference streaming updates and the DevExpress chat UI (<c>DxAIChat</c>).
/// </summary>
/// <remarks>
/// The inference stream carries structured content next to text deltas: tool call requests
/// (<see cref="FunctionCallContent"/>), tool results (<see cref="FunctionResultContent"/>) and
/// reasoning (<see cref="TextReasoningContent"/>). <c>DxAIChat</c> collects the contents of every
/// update into the current message and renders invoked functions as a collapsible section when
/// <c>IncludeFunctionCallInfo</c> is enabled.
/// </remarks>
public static class ChatUpdateNormalizer
{
    /// <summary>
    /// Normalizes an inference stream update for <c>DxAIChat</c> rendering.
    /// </summary>
    /// <param name="update">The update from the inference stream; may be <c>null</c>.</param>
    /// <param name="conversationId">The conversation id to apply to the update.</param>
    /// <returns>
    /// The normalized update, or <c>null</c> when the update carries no renderable content.
    /// </returns>
    /// <remarks>
    /// The role is forced to <see cref="ChatRole.Assistant"/>: the chat component starts a new
    /// message bubble whenever the role changes between updates, which would split tool calls and
    /// tool results out of the assistant message and detach them from the rendered function-call
    /// section. Updates without any content are skipped because the component ignores them anyway.
    /// </remarks>
    public static ChatResponseUpdate? Normalize(ChatResponseUpdate? update, string? conversationId)
    {
        if (update == null)
        {
            return null;
        }

        var hasContents = update.Contents != null && update.Contents.Count > 0;

        if (!hasContents && string.IsNullOrEmpty(update.Text))
        {
            return null;
        }

        update.Role = ChatRole.Assistant;

        if (!string.IsNullOrEmpty(conversationId))
        {
            update.ConversationId = conversationId;
        }

        return update;
    }

    /// <summary>
    /// Concatenates the reasoning text of a message's contents.
    /// </summary>
    /// <param name="contents">The content items of a chat message; may be <c>null</c>.</param>
    /// <returns>The concatenated <see cref="TextReasoningContent"/> text, empty when absent.</returns>
    /// <remarks>
    /// Reasoning arrives as per-token deltas, so every <see cref="TextReasoningContent"/> item of
    /// the message contributes its text in stream order.
    /// </remarks>
    public static string ExtractReasoning(IReadOnlyList<AIContent>? contents)
    {
        if (contents == null)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();

        foreach (var content in contents)
        {
            if (content is TextReasoningContent reasoning && !string.IsNullOrEmpty(reasoning.Text))
            {
                builder.Append(reasoning.Text);
            }
        }

        return builder.ToString();
    }
}