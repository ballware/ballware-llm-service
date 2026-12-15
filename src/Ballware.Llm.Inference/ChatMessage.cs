using Microsoft.Extensions.AI;

namespace Ballware.Llm.Inference;

/// <summary>
/// A chat history entry.
/// </summary>
/// <param name="Role">The message role.</param>
/// <param name="Content">The message text (may be empty for structured-only entries).</param>
/// <param name="Contents">
/// Structured content items (e.g. <see cref="FunctionCallContent"/> / <see cref="FunctionResultContent"/>
/// for replayed tool exchanges); null or empty for plain text entries.
/// </param>
public sealed record ChatMessage(ChatRole Role, string Content, IList<AIContent>? Contents = null);
