using System.Text;
using NetSpeed.GameBoost.Desktop.Networking;
using Xunit;

namespace NetSpeed.GameBoost.Tests;

public sealed class SubscriptionFormatDetectorTests
{
    [Fact]
    public void DetectsSingBoxJson()
    {
        var result = SubscriptionFormatDetector.Detect(Encoding.UTF8.GetBytes(
            """{"outbounds":[{"type":"direct","tag":"direct"}]}"""));
        Assert.Equal(SubscriptionFormat.SingBoxJson, result.Format);
        Assert.Equal(1, result.EntryCount);
    }

    [Fact]
    public void DetectsMihomoYaml()
    {
        var result = SubscriptionFormatDetector.Detect(Encoding.UTF8.GetBytes(
            "mixed-port: 7890\nproxies:\n  - name: node-a\n    type: ss\n"));
        Assert.Equal(SubscriptionFormat.MihomoYaml, result.Format);
        Assert.Equal(1, result.EntryCount);
    }

    [Fact]
    public void DetectsDirectShareLinksAndProtocolSchemes()
    {
        var result = SubscriptionFormatDetector.Detect(Encoding.UTF8.GetBytes(
            "vless://example\ntrojan://example\nss://example"));
        Assert.Equal(SubscriptionFormat.ShareLinks, result.Format);
        Assert.Contains("vless", result.Protocols);
        Assert.Contains("trojan", result.Protocols);
        Assert.Contains("ss", result.Protocols);
    }

    [Fact]
    public void DetectsBase64EncodedShareLinks()
    {
        var source = Convert.ToBase64String(Encoding.UTF8.GetBytes("vless://example\nss://example"));
        var result = SubscriptionFormatDetector.Detect(Encoding.UTF8.GetBytes(source));
        Assert.Equal(SubscriptionFormat.ShareLinks, result.Format);
        Assert.True(result.WasBase64Decoded);
    }

    [Fact]
    public void DoesNotGuessUnknownPayload()
    {
        var result = SubscriptionFormatDetector.Detect(Encoding.UTF8.GetBytes("hello world"));
        Assert.Equal(SubscriptionFormat.Unknown, result.Format);
    }

    [Fact]
    public void RejectsOversizedPayload()
    {
        var payload = new byte[SubscriptionFormatDetector.MaximumPayloadBytes + 1];
        Assert.Throws<InvalidOperationException>(() => SubscriptionFormatDetector.Detect(payload));
    }
}
