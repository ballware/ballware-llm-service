using System.Collections.Concurrent;

namespace Ballware.Llm.App.Auth;

/// <summary>
/// Tracks browser sessions whose stored tokens can no longer be refreshed.
/// </summary>
/// <remarks>
/// A terminal <c>invalid_grant</c> from the token endpoint (e.g. "Session not active" after the
/// user's identity-provider session ended) means the stored token pair is dead for good. Without
/// this registry, every subsequent chat request would retry the doomed refresh and log the failure
/// again. Marked entries only suppress retries for the affected session; a new sign-in issues a
/// new session id, so re-authentication is unaffected.
/// </remarks>
public sealed class TerminatedSessionRegistry
{
    private readonly ConcurrentDictionary<string, byte> terminatedSessionIds = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns whether the session's tokens already failed with a terminal error.
    /// </summary>
    public bool IsTerminated(string sessionId) => terminatedSessionIds.ContainsKey(sessionId);

    /// <summary>
    /// Marks the session's tokens as terminally failed.
    /// </summary>
    public void MarkTerminated(string sessionId) => terminatedSessionIds.TryAdd(sessionId, 0);

    /// <summary>
    /// Determines whether a token-endpoint failure is terminal for the refresh-token grant.
    /// </summary>
    /// <remarks>
    /// Per RFC 6749 section 5.2, <c>invalid_grant</c> means the provided refresh token is no longer
    /// valid (expired, revoked, or its session ended) — retrying will not help. Other errors (e.g.
    /// <c>invalid_client</c> or transport/server failures) may be transient.
    /// </remarks>
    public static bool IsTerminalRefreshFailure(TokenRequestException exception) =>
        string.Equals(exception.ErrorCode, "invalid_grant", StringComparison.OrdinalIgnoreCase);
}