using System.Security.Claims;

namespace Ballware.Llm.App.Chat;

public sealed class BallwareChatScope
{
    public const string ProviderServiceKey = "ballware-chat";

    public event Action<Guid?>? SessionChanged;

    /// <summary>
    /// Raised when the identity-provider session behind the stored tokens ended and the user has
    /// to re-authenticate; the chat UI responds by navigating to the sign-in flow.
    /// </summary>
    public event Action? ReauthenticationRequired;

    public string? ContextIdentifier { get; private set; }
    public Guid TenantId { get; private set; }
    public Guid UserId { get; private set; }
    public ClaimsPrincipal? Principal { get; private set; }
    public Guid? SessionId { get; private set; }
    public string ConversationId { get; private set; } = Guid.NewGuid().ToString("N");

    public bool HasSession => SessionId.HasValue;

    public bool HasContext =>
        !string.IsNullOrWhiteSpace(ContextIdentifier) &&
        TenantId != Guid.Empty &&
        UserId != Guid.Empty &&
        Principal != null;

    public void Reset()
    {
        ContextIdentifier = null;
        TenantId = Guid.Empty;
        UserId = Guid.Empty;
        Principal = null;
        SessionId = null;
        ConversationId = Guid.NewGuid().ToString("N");
    }

    public void Initialize(ClaimsPrincipal principal, Guid tenantId, Guid userId, string contextIdentifier, Guid? sessionId = null)
    {
        Principal = principal;
        TenantId = tenantId;
        UserId = userId;
        ContextIdentifier = contextIdentifier;

        SetSession(sessionId);
    }

    public void SetSession(Guid? sessionId)
    {
        if (SessionId == sessionId)
        {
            return;
        }

        SessionId = sessionId;
        ConversationId = sessionId.HasValue ? sessionId.Value.ToString("N") : Guid.NewGuid().ToString("N");
        SessionChanged?.Invoke(sessionId);
    }

    public void NotifySessionUpdated()
    {
        SessionChanged?.Invoke(SessionId);
    }

    public void NotifyReauthenticationRequired()
    {
        ReauthenticationRequired?.Invoke();
    }
}
