using Microsoft.Extensions.AI;

namespace Ballware.Llm.Inference;

/// <summary>
/// A completed tool-call exchange: the model's request paired with the executed result.
/// </summary>
/// <param name="Request">The <see cref="FunctionCallContent"/> emitted by the model.</param>
/// <param name="Result">The <see cref="FunctionResultContent"/> produced by the tool execution.</param>
public sealed record ToolCallExchange(FunctionCallContent Request, FunctionResultContent Result);

/// <summary>
/// Collects completed tool-call exchanges from a stream of <see cref="ChatResponseUpdate"/>s.
/// </summary>
/// <remarks>
/// Requests are paired with results by call id. Requests without a result (e.g. from a cancelled
/// or failed turn) never complete and are not reported — replaying an unpaired call into the LLM
/// context would produce a malformed tool-calling conversation.
/// </remarks>
public sealed class ToolCallExchangeTracker
{
    private readonly Dictionary<string, FunctionCallContent> pendingRequests = new(StringComparer.Ordinal);
    private readonly List<ToolCallExchange> exchanges = [];

    /// <summary>
    /// The completed exchanges in stream order.
    /// </summary>
    public IReadOnlyList<ToolCallExchange> Exchanges => exchanges;

    /// <summary>
    /// Tracks the contents of a response update; call and result contents are paired by call id.
    /// </summary>
    public void Track(ChatResponseUpdate? update)
    {
        if (update?.Contents == null)
        {
            return;
        }

        foreach (var content in update.Contents)
        {
            switch (content)
            {
                case FunctionCallContent request when !string.IsNullOrEmpty(request.CallId):
                    pendingRequests[request.CallId] = request;
                    break;
                case FunctionResultContent result when result.CallId != null && pendingRequests.Remove(result.CallId, out var request):
                    exchanges.Add(new ToolCallExchange(request, result));
                    break;
            }
        }
    }
}