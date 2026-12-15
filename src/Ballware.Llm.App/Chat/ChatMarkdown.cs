using Ganss.Xss;
using Markdig;
using Microsoft.AspNetCore.Components;

namespace Ballware.Llm.App.Chat;

/// <summary>
/// Converts Markdown chat content (assistant responses, welcome messages) into sanitized
/// HTML for display in the chat UI.
/// </summary>
/// <remarks>
/// The Markdig pipeline is configured with <c>DisableHtml</c>, so raw HTML inside model output is
/// escaped and shown as text instead of being interpreted, plus pipe tables, auto-linked URLs and
/// soft line breaks as hard breaks for chat-style content. <see cref="HtmlSanitizer"/> additionally
/// sanitizes the generated HTML as defense in depth against XSS: it keeps a safe subset of tags and
/// attributes and rejects unsafe URI schemes (e.g. <c>javascript:</c>). A fresh sanitizer instance
/// is used per call because it is not thread-safe.
/// </remarks>
public static class ChatMarkdown
{
    private static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder()
        .DisableHtml()
        .UsePipeTables()
        .UseAutoLinks()
        .UseSoftlineBreakAsHardlineBreak()
        .Build();

    /// <summary>
    /// Converts Markdown into a sanitized HTML fragment suitable for <see cref="MarkupString"/> rendering.
    /// </summary>
    /// <param name="markdown">The Markdown source; <c>null</c> or blank input yields an empty result.</param>
    /// <returns>The sanitized HTML wrapped as a <see cref="MarkupString"/>.</returns>
    public static MarkupString ToHtml(string? markdown)
    {
        return new MarkupString(Render(markdown));
    }

    /// <summary>
    /// Converts Markdown into sanitized HTML. Exposed for testing.
    /// </summary>
    /// <param name="markdown">The Markdown source; <c>null</c> or blank input yields an empty result.</param>
    /// <returns>The sanitized HTML string.</returns>
    public static string Render(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return string.Empty;
        }

        var html = Markdown.ToHtml(markdown, Pipeline);

        return new HtmlSanitizer().Sanitize(html);
    }
}