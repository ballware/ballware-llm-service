using Ballware.Llm.App.Chat;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class ChatMarkdownTests
{
    [Test]
    public void RendersHeadingsAndLists()
    {
        var html = ChatMarkdown.Render("# Überschrift\n\n- Alpha\n- Beta");

        Assert.That(html, Does.Contain("<h1>Überschrift</h1>"));
        Assert.That(html, Does.Contain("<li>Alpha</li>"));
        Assert.That(html, Does.Contain("<li>Beta</li>"));
    }

    [Test]
    public void RendersTables()
    {
        var html = ChatMarkdown.Render("| A | B |\n| --- | --- |\n| 1 | 2 |");

        Assert.That(html, Does.Contain("<table>"));
        Assert.That(html, Does.Contain("<th>A</th>"));
        Assert.That(html, Does.Contain("<td>1</td>"));
    }

    [Test]
    public void RendersFencedCodeBlocks()
    {
        var html = ChatMarkdown.Render("```csharp\nvar x = 1;\n```");

        Assert.That(html, Does.Contain("<pre>"));
        Assert.That(html, Does.Contain("<code"));
        Assert.That(html, Does.Contain("var x = 1;"));
    }

    [Test]
    public void KeepsSafeLinks()
    {
        var html = ChatMarkdown.Render("[ballware](https://ballware.de)");

        Assert.That(html, Does.Contain("href=\"https://ballware.de\""));
    }

    [Test]
    public void AutoLinksBareUrls()
    {
        var html = ChatMarkdown.Render("siehe https://ballware.de ok");

        Assert.That(html, Does.Contain("href=\"https://ballware.de\""));
    }

    [Test]
    public void EscapesRawHtmlInsteadOfRenderingIt()
    {
        var html = ChatMarkdown.Render("<script>alert('xss')</script>");

        Assert.That(html, Does.Not.Contain("<script"));
        Assert.That(html, Does.Contain("&lt;script&gt;"));
    }

    [Test]
    public void DoesNotRenderInlineHtmlElements()
    {
        var html = ChatMarkdown.Render("<img src=x onerror=alert(1)>");

        Assert.That(html, Does.Not.Contain("<img"));
    }

    [Test]
    public void DoesNotEmitAnchorsWithJavaScriptHrefs()
    {
        var html = ChatMarkdown.Render("[klick](javascript:alert(1))");

        Assert.That(html, Does.Not.Contain("javascript:"));
    }

    [TestCase(null)]
    [TestCase("")]
    [TestCase("   ")]
    public void ReturnsEmptyForBlankInput(string? markdown)
    {
        Assert.That(ChatMarkdown.Render(markdown), Is.Empty);
        Assert.That(ChatMarkdown.ToHtml(markdown).Value, Is.Empty);
    }
}