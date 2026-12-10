using Ballware.Shared.Web.Session;

namespace Ballware.Llm.App.Auth;

public interface ISessionTokenRefresher
{
    Task<SessionTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default);
}