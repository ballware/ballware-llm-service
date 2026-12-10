namespace Ballware.Llm.App.Auth;

public sealed class TokenRequestException(string errorCode, string? errorDescription)
    : Exception(BuildMessage(errorCode, errorDescription))
{
    public string ErrorCode { get; } = errorCode;

    public string? ErrorDescription { get; } = errorDescription;

    private static string BuildMessage(string errorCode, string? errorDescription) =>
        string.IsNullOrWhiteSpace(errorDescription)
            ? errorCode
            : $"{errorCode}: {errorDescription}";
}