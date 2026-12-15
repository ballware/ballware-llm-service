using System.Text.Json;
using System.Text.Json.Serialization;
using Ballware.Llm.Inference;
using Microsoft.Extensions.AI;

namespace Ballware.Llm.App.Chat;

/// <summary>
/// Serializable form of a completed tool-call exchange, stored as the content of a
/// <c>tool</c> <c>chat_message</c> row (role constant
/// <see cref="Ballware.Llm.Data.Persistables.ChatMessage.RoleTool"/>).
/// </summary>
/// <remarks>
/// One row per exchange keeps call and result atomic (they belong together for both UI
/// rendering and LLM replay). <see cref="Result"/> round-trips as a JSON element when the
/// tool returned a structured payload; the OpenAI adapter serializes it unchanged.
/// </remarks>
public sealed class ToolCallPayload
{
    [JsonPropertyName("callId")]
    public string CallId { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("arguments")]
    public Dictionary<string, object?>? Arguments { get; set; }

    [JsonPropertyName("result")]
    public object? Result { get; set; }

    [JsonPropertyName("exception")]
    public string? Exception { get; set; }

    /// <summary>
    /// Creates the persistable form of a tracked exchange.
    /// </summary>
    public static ToolCallPayload From(ToolCallExchange exchange) => new()
    {
        CallId = exchange.Request.CallId,
        Name = exchange.Request.Name,
        Arguments = exchange.Request.Arguments is null
            ? null
            : new Dictionary<string, object?>(exchange.Request.Arguments),
        Result = exchange.Result.Result,
        Exception = exchange.Result.Exception?.Message
    };

    /// <summary>
    /// Reconstructs the M.E.AI content items for LLM replay or UI rendering.
    /// </summary>
    public ToolCallExchange ToExchange()
    {
        var request = new FunctionCallContent(CallId, Name, Arguments);
        var result = new FunctionResultContent(CallId, Result);

        if (!string.IsNullOrEmpty(Exception))
        {
            result.Exception = new InvalidOperationException(Exception);
        }

        return new ToolCallExchange(request, result);
    }

    /// <summary>
    /// Parses a persisted payload; returns null for absent or malformed JSON (the caller
    /// skips the row — a broken exchange must not break history loading).
    /// </summary>
    public static ToolCallPayload? TryParse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            var payload = JsonSerializer.Deserialize<ToolCallPayload>(json);
            payload?.Normalize();

            return payload;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces string-typed JSON elements with .NET strings so reconstructed content
    /// behaves like freshly built content (structured values stay elements — the OpenAI
    /// adapter serializes them unchanged).
    /// </summary>
    private void Normalize()
    {
        Result = NormalizeValue(Result);

        if (Arguments != null)
        {
            foreach (var key in Arguments.Keys.ToList())
            {
                Arguments[key] = NormalizeValue(Arguments[key]);
            }
        }
    }

    private static object? NormalizeValue(object? value) =>
        value is JsonElement element && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : value;
}