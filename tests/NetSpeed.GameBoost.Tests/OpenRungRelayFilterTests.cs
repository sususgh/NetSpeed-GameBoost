using NetSpeed.GameBoost.Desktop.Networking;
using Xunit;

namespace NetSpeed.GameBoost.Tests;

public sealed class OpenRungRelayFilterTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);

    private static OpenRungRelay Relay(
        string id = "relay-1",
        string host = "1.1.1.1",
        int port = 443,
        DateTimeOffset? expiresAt = null,
        long? latency = 25) =>
        new(id, id, "Test region", host, port, "Foundation", latency, false,
            expiresAt ?? Now.AddMinutes(10));

    [Fact]
    public void FiltersExpiredAndMalformedDescriptors()
    {
        var rows = new[]
        {
            Relay(id: "expired", expiresAt: Now.AddSeconds(-1)),
            Relay(id: "bad-port", port: 0),
            Relay(id: "private-ip", host: "192.168.1.10"),
            Relay(id: "missing-host", host: ""),
            Relay(id: "live")
        };

        var result = OpenRungRelayFilter.Filter(rows, Now);

        Assert.Single(result);
        Assert.Equal("live", result[0].Id);
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("10.0.0.2")]
    [InlineData("172.16.0.2")]
    [InlineData("192.168.0.2")]
    [InlineData("169.254.1.2")]
    [InlineData("100.64.0.2")]
    [InlineData("203.0.113.10")]
    [InlineData("198.51.100.10")]
    [InlineData("::ffff:192.168.1.1")]
    [InlineData("2001:db8::1")]
    [InlineData("localhost")]
    [InlineData("relay.local")]
    public void RejectsNonPublicRelayHosts(string host)
    {
        Assert.False(OpenRungRelayFilter.IsUsableDescriptor(Relay(host: host), Now));
    }

    [Theory]
    [InlineData("1.1.1.1")]
    [InlineData("8.8.8.8")]
    [InlineData("relay.example.org")]
    public void AcceptsSyntacticallyPublicHosts(string host)
    {
        Assert.True(OpenRungRelayFilter.IsUsableDescriptor(Relay(host: host), Now));
    }

    [Fact]
    public void DeduplicatesAndRanksByMeasuredLatency()
    {
        var rows = new[]
        {
            Relay(id: "slow", latency: 120),
            Relay(id: "fast", latency: 20),
            Relay(id: "fast", latency: 25),
            Relay(id: "unknown", latency: null)
        };

        var result = OpenRungRelayFilter.Filter(rows, Now);

        Assert.Equal(new[] { "fast", "slow", "unknown" }, result.Select(item => item.Id));
    }
}
