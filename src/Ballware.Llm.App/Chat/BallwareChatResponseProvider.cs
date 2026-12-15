using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Ballware.Llm.App.Auth;
using Ballware.Llm.Context;
using Ballware.Llm.Data.Public;
using Ballware.Llm.Data.Repository;
using Ballware.Shared.Authorization;
using Ballware.Shared.Web.Session;
using Ballware.Shared.Web.Session.Configuration;
using DevExpress.AIIntegration.Chat;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using AiChatFinishReason = Microsoft.Extensions.AI.ChatFinishReason;
using AiChatMessage = Microsoft.Extensions.AI.ChatMessage;
using AiChatResponseUpdate = Microsoft.Extensions.AI.ChatResponseUpdate;
using AiChatRole = Microsoft.Extensions.AI.ChatRole;
using AiTextContent = Microsoft.Extensions.AI.TextContent;
using BallwareChatContextOptions = Ballware.Llm.Inference.ChatContextOptions;
using BallwareChatMessage = Ballware.Llm.Inference.ChatMessage;
using BallwareChatRole = Ballware.Llm.Inference.ChatRole;
using IChatSession = Ballware.Llm.Inference.IChatSession;
using IInferenceEngine = Ballware.Llm.Inference.IInferenceEngine;
using ToolCallExchangeTracker = Ballware.Llm.Inference.ToolCallExchangeTracker;

namespace Ballware.Llm.App.Chat;

public sealed class BallwareChatResponseProvider(
    IServiceProvider serviceProvider,
    BallwareChatScope chatScope,
    IInferenceEngine inferenceEngine,
    IModelContextProvider modelContextProvider,
    IPrincipalUtils principalUtils,
    AuthenticationStateProvider authenticationStateProvider,
    IHttpContextAccessor httpContextAccessor,
    ISessionTokenStore sessionTokenStore,
    TerminatedSessionRegistry terminatedSessionRegistry,
    ISessionTokenRefresher sessionTokenRefresher,
    WebSessionOptions sessionOptions,
    IChatSessionRepository chatSessionRepository,
    IOptions<ChatSessionOptions> chatSessionOptions,
    ILogger<BallwareChatResponseProvider> logger) : IChatResponseProvider
{
    private const string DefaultTitle = "Unterhaltung";

    private static readonly int MaxAutoTitleLength = 100;

    private static readonly TimeSpan AccessTokenRefreshThreshold = TimeSpan.FromSeconds(60);

    private IChatSession? chatSession;

    public async IAsyncEnumerable<AiChatResponseUpdate> GetResponseAsync(
        IEnumerable<AiChatMessage> messages,
        bool stream,
        string? conversationId,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!chatScope.HasContext)
        {
            yield return CreateAssistantUpdate("Unbekannter oder fehlender Chat-Kontext.", conversationId);
            yield break;
        }

        var prompt = ExtractLastUserPrompt(messages);

        if (string.IsNullOrWhiteSpace(prompt))
        {
            yield break;
        }

        var effectiveConversationId = string.IsNullOrWhiteSpace(conversationId)
            ? chatScope.ConversationId
            : conversationId;

        IChatSession? chat = null;
        string? initializationError = null;
        bool cancelledDuringInitialization = false;

        try
        {
            chat = await EnsureChatSessionAsync(prompt, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            cancelledDuringInitialization = true;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to initialize chat session for context {ContextIdentifier}.", chatScope.ContextIdentifier);
            initializationError = $"Fehler beim Verarbeiten der Anfrage: {ex.Message}";
        }

        if (cancelledDuringInitialization)
        {
            yield break;
        }

        if (initializationError != null)
        {
            yield return CreateAssistantUpdate(initializationError, effectiveConversationId);
            yield break;
        }

        if (chat == null)
        {
            yield return CreateAssistantUpdate("Chat-Session konnte nicht erstellt werden.", effectiveConversationId);
            yield break;
        }

        var turnSessionId = await EnsurePersistedSessionAsync(prompt);

        var turn = new TurnState();

        await foreach (var update in StreamTurnAsync(chat, prompt, effectiveConversationId, turn, cancellationToken))
        {
            yield return update;
        }

        await PersistTurnAsync(turnSessionId, prompt, turn);

        if (turnSessionId.HasValue)
        {
            chatScope.NotifySessionUpdated();
        }
    }

    private async IAsyncEnumerable<AiChatResponseUpdate> StreamTurnAsync(
        IChatSession chat,
        string prompt,
        string? conversationId,
        TurnState turn,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var enumerator = chat.PromptStreamingUpdatesAsync(prompt, cancellationToken).GetAsyncEnumerator();

        try
        {
            while (true)
            {
                bool hasNext = false;
                AiChatResponseUpdate? update = null;
                string? error = null;
                bool cancelled = false;

                try
                {
                    hasNext = await enumerator.MoveNextAsync();

                    if (hasNext)
                    {
                        update = ChatUpdateNormalizer.Normalize(enumerator.Current, conversationId);
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    cancelled = true;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Failed to stream chat response for context {ContextIdentifier}.", chatScope.ContextIdentifier);
                    error = $"Fehler beim Verarbeiten der Anfrage: {ex.Message}";
                }

                if (cancelled)
                {
                    turn.Cancelled = true;

                    break;
                }

                if (hasNext && update != null)
                {
                    // Text deltas feed the persisted assistant text; reasoning stays ephemeral.
                    // Completed tool-call exchanges are tracked here and persisted as 'tool'
                    // rows so resumed sessions show them and follow-up turns can replay them
                    // (see issue #10).
                    turn.ToolCalls.Track(update);

                    var delta = update.Text;

                    if (!string.IsNullOrEmpty(delta))
                    {
                        turn.AssistantText.Append(delta);
                    }

                    yield return update;
                }

                if (!hasNext)
                {
                    if (error != null)
                    {
                        turn.Failed = true;

                        yield return CreateAssistantUpdate(error, conversationId);
                    }

                    break;
                }
            }
        }
        finally
        {
            await enumerator.DisposeAsync();
        }
    }

    private async Task<IChatSession> EnsureChatSessionAsync(string initialPrompt, CancellationToken cancellationToken)
    {
        if (chatSession != null)
        {
            return chatSession;
        }

        var principal = chatScope.Principal ?? (await authenticationStateProvider.GetAuthenticationStateAsync()).User;
        var tenantId = chatScope.TenantId != Guid.Empty ? chatScope.TenantId : principalUtils.GetUserTenandId(principal);
        var userId = chatScope.UserId != Guid.Empty ? chatScope.UserId : principalUtils.GetUserId(principal);
        var contextIdentifier = chatScope.ContextIdentifier!;
        var userClaims = principalUtils.GetUserClaims(principal);
        var userAccessToken = await GetUserAccessTokenAsync(httpContextAccessor.HttpContext);

        var options = await modelContextProvider.ProvideOptionsAsync(tenantId, contextIdentifier);
        var systemPrompt = await modelContextProvider.ProvideSystemPromptAsync(tenantId, contextIdentifier, initialPrompt);

        var initialHistory = new List<BallwareChatMessage>();
        var resumedSessionId = chatScope.SessionId;

        if (resumedSessionId.HasValue)
        {
            var history = await chatSessionRepository.GetMessagesAsync(
                tenantId,
                userId,
                resumedSessionId.Value,
                chatSessionOptions.Value.MaxHistoryMessages);

            // Persisted tool exchanges replay into the history as structured contents so
            // follow-up turns see what the model already looked up (see issue #10).
            initialHistory.AddRange(ChatHistoryMapper.ToInferenceHistory(history));
        }
        else
        {
            var welcomeMessage = await modelContextProvider.ProvideWelcomeMessageAsync(tenantId, contextIdentifier);

            if (!string.IsNullOrWhiteSpace(welcomeMessage))
            {
                initialHistory.Add(new BallwareChatMessage(BallwareChatRole.Assistant, welcomeMessage));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        chatSession = await inferenceEngine.StartChatAsync(
            serviceProvider,
            new BallwareChatContextOptions
            {
                Model = options.Model,
                NumCtx = options.NumCtx,
                SystemPrompt = systemPrompt,
                InitialHistory = initialHistory.Count > 0 ? initialHistory : null
            },
            tenantId,
            userId,
            userClaims,
            userAccessToken);

        return chatSession;
    }

    private async Task<Guid?> EnsurePersistedSessionAsync(string prompt)
    {
        if (chatScope.HasSession)
        {
            return chatScope.SessionId;
        }

        try
        {
            var session = await chatSessionRepository.CreateAsync(
                chatScope.TenantId,
                chatScope.UserId,
                chatScope.ContextIdentifier!,
                AutoTitle(prompt));

            chatScope.SetSession(session.Id);

            return session.Id;
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to create chat session for context {ContextIdentifier}; continuing without persistence.",
                chatScope.ContextIdentifier);

            return null;
        }
    }

    private async Task PersistTurnAsync(Guid? sessionId, string prompt, TurnState turn)
    {
        if (!sessionId.HasValue)
        {
            return;
        }

        var messages = new List<ChatSessionMessage>
        {
            new()
            {
                Role = Ballware.Llm.Data.Persistables.ChatMessage.RoleUser,
                Content = prompt
            }
        };

        // Completed tool-call exchanges persist as 'tool' rows (serialized payloads) so a
        // resumed session shows them and follow-up turns can replay them (see issue #10).
        foreach (var exchange in turn.ToolCalls.Exchanges)
        {
            messages.Add(new ChatSessionMessage
            {
                Role = Ballware.Llm.Data.Persistables.ChatMessage.RoleTool,
                Content = JsonSerializer.Serialize(ToolCallPayload.From(exchange))
            });
        }

        var assistantText = turn.AssistantText.ToString();

        if (!turn.Failed && !string.IsNullOrEmpty(assistantText))
        {
            messages.Add(new ChatSessionMessage
            {
                Role = Ballware.Llm.Data.Persistables.ChatMessage.RoleAssistant,
                Content = assistantText
            });
        }

        try
        {
            await chatSessionRepository.AppendMessagesAsync(chatScope.TenantId, chatScope.UserId, sessionId.Value, messages);
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Failed to persist chat turn for session {SessionId}; chat continues without persistence for this turn.",
                sessionId);
        }
    }

    private static string AutoTitle(string prompt)
    {
        var title = new string(prompt.Trim().Select(character => character == '\r' || character == '\n' || character == '\t' ? ' ' : character).ToArray());

        while (title.Contains("  "))
        {
            title = title.Replace("  ", " ");
        }

        title = title.Trim();

        if (string.IsNullOrEmpty(title))
        {
            return DefaultTitle;
        }

        return title.Length > MaxAutoTitleLength ? title[..MaxAutoTitleLength].Trim() : title;
    }

    private static AiChatResponseUpdate CreateAssistantUpdate(string text, string? conversationId)
    {
        return new AiChatResponseUpdate(AiChatRole.Assistant, text)
        {
            ConversationId = conversationId,
            FinishReason = AiChatFinishReason.Stop
        };
    }

    private static string ExtractLastUserPrompt(IEnumerable<AiChatMessage> messages)
    {
        AiChatMessage? lastUserMessage = null;

        foreach (var message in messages)
        {
            if (message.Role == AiChatRole.User)
            {
                lastUserMessage = message;
            }
        }

        if (lastUserMessage == null)
        {
            return string.Empty;
        }

        if (!string.IsNullOrWhiteSpace(lastUserMessage.Text))
        {
            return lastUserMessage.Text;
        }

        foreach (var content in lastUserMessage.Contents ?? [])
        {
            if (content is AiTextContent textContent && !string.IsNullOrWhiteSpace(textContent.Text))
            {
                return textContent.Text;
            }
        }

        return string.Empty;
    }

    private async Task<string?> GetUserAccessTokenAsync(HttpContext? httpContext)
    {
        if (httpContext == null)
        {
            logger.LogWarning("Cannot resolve the user access token because no HTTP context is available.");

            return null;
        }

        if (httpContext.Request.Cookies.TryGetValue(sessionOptions.SessionCookieName, out var sessionId) && !string.IsNullOrWhiteSpace(sessionId))
        {
            if (terminatedSessionRegistry.IsTerminated(sessionId))
            {
                // The session's tokens already failed with a terminal error and were logged once;
                // re-trigger the sign-in flow so the user is not left in a silently degraded chat.
                chatScope.NotifyReauthenticationRequired();

                return null;
            }

            var tokens = await sessionTokenStore.GetAsync(sessionId);

            if (tokens != null)
            {
                if (tokens.RefreshToken != null && IsAccessTokenExpiring(tokens.AccessToken))
                {
                    try
                    {
                        tokens = await sessionTokenRefresher.RefreshAsync(tokens.RefreshToken);
                        await sessionTokenStore.SaveAsync(sessionId, tokens);
                    }
                    catch (TokenRequestException ex) when (TerminatedSessionRegistry.IsTerminalRefreshFailure(ex))
                    {
                        // The identity-provider session behind the refresh token is gone (e.g. "Session not
                        // active" after logout or SSO expiry). The stored pair is dead for good: remember the
                        // session so subsequent requests skip the retry, and log once at information level —
                        // this is an expected user-state transition, not a failure.
                        terminatedSessionRegistry.MarkTerminated(sessionId);

                        logger.LogInformation(ex,
                            "The user session {SessionId} is no longer active at the identity provider; triggering re-authentication.",
                            sessionId);

                        chatScope.NotifyReauthenticationRequired();

                        return null;
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Failed to refresh the user access token for session {SessionId}.", sessionId);

                        return null;
                    }
                }

                return tokens.AccessToken;
            }
        }

        return await httpContext.GetTokenAsync("access_token");
    }

    private static bool IsAccessTokenExpiring(string accessToken)
    {
        try
        {
            var jsonWebToken = new JsonWebTokenHandler().ReadJsonWebToken(accessToken);

            if (jsonWebToken.ValidTo == default)
            {
                return false;
            }

            return jsonWebToken.ValidTo <= DateTimeOffset.UtcNow.Add(AccessTokenRefreshThreshold);
        }
        catch (ArgumentException)
        {
            return true;
        }
    }

    private sealed class TurnState
    {
        public StringBuilder AssistantText { get; } = new();
        public ToolCallExchangeTracker ToolCalls { get; } = new();
        public bool Cancelled { get; set; }
        public bool Failed { get; set; }
    }
}
