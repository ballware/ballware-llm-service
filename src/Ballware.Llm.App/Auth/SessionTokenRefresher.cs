using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Ballware.Shared.Web.Oidc.Configuration;
using Ballware.Shared.Web.Session;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Ballware.Llm.App.Auth;

public sealed class SessionTokenRefresher(
    HttpClient httpClient,
    IOptions<BrowserAuthorizationOptions> authorizationOptions,
    ILogger<SessionTokenRefresher> logger) : ISessionTokenRefresher
{
    public async Task<SessionTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var options = authorizationOptions.Value;

        if (string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            throw new TokenRequestException("invalid_client", "Authorization:ClientSecret is not configured.");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, BuildTokenEndpoint(options.Authority))
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["client_id"] = options.ClientId,
                ["refresh_token"] = refreshToken
            })
        };

        request.Headers.Authorization = new AuthenticationHeaderValue(
            "Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.ClientId}:{options.ClientSecret}")));

        using var response = await httpClient.SendAsync(request, cancellationToken);
        var payload = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            ThrowForError(payload, (int)response.StatusCode);
        }

        using var document = JsonDocument.Parse(payload);

        if (!document.RootElement.TryGetProperty("access_token", out var accessTokenElement) ||
            accessTokenElement.ValueKind != JsonValueKind.String)
        {
            throw new TokenRequestException("invalid_token_response", "The token endpoint response does not contain an access token.");
        }

        var accessToken = accessTokenElement.GetString()!;

        var issuedRefreshToken = document.RootElement.TryGetProperty("refresh_token", out var refreshTokenElement) &&
            refreshTokenElement.ValueKind == JsonValueKind.String
                ? refreshTokenElement.GetString()
                : null;

        logger.LogInformation("Refreshed the user access token for client {ClientId}.", options.ClientId);

        return new SessionTokens(accessToken, issuedRefreshToken ?? refreshToken);
    }

    private static string BuildTokenEndpoint(string authority) =>
        $"{authority.TrimEnd('/')}/protocol/openid-connect/token";

    private static void ThrowForError(string payload, int statusCode)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);

            if (document.RootElement.TryGetProperty("error", out var errorElement) &&
                errorElement.ValueKind == JsonValueKind.String)
            {
                var errorDescription = document.RootElement.TryGetProperty("error_description", out var descriptionElement) &&
                    descriptionElement.ValueKind == JsonValueKind.String
                        ? descriptionElement.GetString()
                        : null;

                throw new TokenRequestException(errorElement.GetString()!, errorDescription);
            }
        }
        catch (JsonException)
        {
        }

        throw new TokenRequestException($"http_{statusCode}", null);
    }
}