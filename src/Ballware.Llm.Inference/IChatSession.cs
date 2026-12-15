using Microsoft.Extensions.AI;

namespace Ballware.Llm.Inference;

public interface IChatSession
{
    IReadOnlyList<ChatMessage> History { get; }

    IAsyncEnumerable<string> PromptStreamingAsync(
        string message,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Streams the assistant response as structured <see cref="ChatResponseUpdate"/> items instead of
    /// plain text only. Next to text deltas the stream carries tool call requests, tool results and
    /// reasoning content (when the backend provides them), so consumers can render or persist the
    /// full interaction. Text-only consumers can keep using <see cref="PromptStreamingAsync"/>, which
    /// projects this stream onto its text deltas.
    /// </summary>
    IAsyncEnumerable<ChatResponseUpdate> PromptStreamingUpdatesAsync(
        string message,
        CancellationToken cancellationToken = default);

    Task PromptAsync(
        string message,
        Action<string> tokenHandler,
        CancellationToken cancellationToken = default);
}
