using Ballware.Llm.App.Auth;

namespace Ballware.Llm.App.Tests;

[TestFixture]
public class TerminatedSessionRegistryTests
{
    [Test]
    public void UnknownSessionIsNotTerminated()
    {
        var registry = new TerminatedSessionRegistry();

        Assert.That(registry.IsTerminated("81bb2c10-b032-409c-9ff8-ef5b9257d90f"), Is.False);
    }

    [Test]
    public void MarkedSessionIsTerminated()
    {
        var registry = new TerminatedSessionRegistry();

        registry.MarkTerminated("session-1");

        Assert.That(registry.IsTerminated("session-1"), Is.True);
        Assert.That(registry.IsTerminated("session-2"), Is.False);
    }

    [Test]
    public void InvalidGrantCountsAsTerminalFailure()
    {
        var exception = new TokenRequestException("invalid_grant", "Session not active");

        Assert.That(TerminatedSessionRegistry.IsTerminalRefreshFailure(exception), Is.True);
    }

    [Test]
    public void OtherErrorsDoNotCountAsTerminalFailure()
    {
        Assert.That(TerminatedSessionRegistry.IsTerminalRefreshFailure(
            new TokenRequestException("invalid_client", null)), Is.False);

        Assert.That(TerminatedSessionRegistry.IsTerminalRefreshFailure(
            new TokenRequestException("http_503", "upstream unavailable")), Is.False);
    }
}