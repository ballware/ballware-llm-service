using Ballware.Llm.Data.Public;
using DevExpress.AIIntegration.Blazor.Chat;
using Microsoft.Extensions.AI;
using BallwareChatMessage = Ballware.Llm.Inference.ChatMessage;
using BallwareChatRole = Ballware.Llm.Inference.ChatRole;
using PersistableChatMessage = Ballware.Llm.Data.Persistables.ChatMessage;

namespace Ballware.Llm.App.Chat;

/// <summary>
/// Maps persisted chat messages — including <c>tool</c> rows with serialized
/// <see cref="ToolCallPayload"/> content — to the representations consumed by the chat UI
/// and by the inference history replay.
/// </summary>
public static class ChatHistoryMapper
{
    /// <summary>
    /// Maps persisted messages to inference history entries. Tool rows expand into an
    /// assistant request entry plus a tool result entry (the Microsoft.Extensions.AI wire
    /// format for tool calling); unparseable rows are skipped.
    /// </summary>
    public static List<BallwareChatMessage> ToInferenceHistory(IEnumerable<ChatSessionMessage> messages)
    {
        var history = new List<BallwareChatMessage>();

        foreach (var message in messages)
        {
            if (IsToolRow(message.Role))
            {
                var exchange = ToolCallPayload.TryParse(message.Content)?.ToExchange();

                if (exchange == null)
                {
                    continue;
                }

                history.Add(new BallwareChatMessage(BallwareChatRole.Assistant, string.Empty, [exchange.Request]));
                history.Add(new BallwareChatMessage(BallwareChatRole.Tool, string.Empty, [exchange.Result]));

                continue;
            }

            history.Add(new BallwareChatMessage(MapInferenceRole(message.Role), message.Content));
        }

        return history;
    }

    /// <summary>
    /// Maps persisted messages to UI messages. Consecutive tool rows are paired with the
    /// following assistant answer into a single message (function-call section plus text),
    /// mirroring the live streaming layout; tool rows without a following answer (e.g. from
    /// a failed turn) render as a standalone function-call message.
    /// </summary>
    public static List<BlazorChatMessage> ToUiMessages(IEnumerable<ChatSessionMessage> messages)
    {
        var uiMessages = new List<BlazorChatMessage>();
        List<AIContent>? pendingContents = null;
        List<AIChatFunctionCall>? pendingFunctionCalls = null;

        void Flush()
        {
            if (pendingContents == null)
            {
                return;
            }

            var message = new BlazorChatMessage(ChatRole.Assistant, pendingContents);

            if (pendingFunctionCalls != null)
            {
                message.FunctionCalls.AddRange(pendingFunctionCalls);
            }

            uiMessages.Add(message);

            pendingContents = null;
            pendingFunctionCalls = null;
        }

        foreach (var message in messages)
        {
            if (IsToolRow(message.Role))
            {
                var exchange = ToolCallPayload.TryParse(message.Content)?.ToExchange();

                if (exchange == null)
                {
                    continue;
                }

                pendingContents ??= [];
                pendingFunctionCalls ??= [];
                pendingContents.Add(exchange.Request);
                pendingContents.Add(exchange.Result);
                pendingFunctionCalls.Add(new AIChatFunctionCall
                {
                    Request = exchange.Request,
                    Result = exchange.Result
                });

                continue;
            }

            var role = MapUiRole(message.Role);

            if (role == ChatRole.Assistant && pendingContents != null)
            {
                if (!string.IsNullOrEmpty(message.Content))
                {
                    pendingContents.Add(new TextContent(message.Content));
                }

                Flush();

                continue;
            }

            Flush();

            uiMessages.Add(new BlazorChatMessage(role, message.Content));
        }

        Flush();

        return uiMessages;
    }

    private static bool IsToolRow(string? role) =>
        string.Equals(role, PersistableChatMessage.RoleTool, StringComparison.OrdinalIgnoreCase);

    private static BallwareChatRole MapInferenceRole(string? role) =>
        role switch
        {
            PersistableChatMessage.RoleAssistant => BallwareChatRole.Assistant,
            PersistableChatMessage.RoleSystem => BallwareChatRole.System,
            _ => BallwareChatRole.User
        };

    private static ChatRole MapUiRole(string? role) =>
        string.Equals(role, PersistableChatMessage.RoleAssistant, StringComparison.OrdinalIgnoreCase)
            ? ChatRole.Assistant
            : ChatRole.User;
}