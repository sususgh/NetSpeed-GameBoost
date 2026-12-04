using System.Text;
using System.Text.Json;

namespace NetSpeed.GameBoost.Desktop.Networking;

public enum SubscriptionFormat
{
    MihomoYaml,
    SingBoxJson,
    ShareLinks,
    Unknown
}

public sealed record SubscriptionDetectionResult(
    SubscriptionFormat Format,
    IReadOnlyList<string> Protocols,
    int EntryCount,
    bool WasBase64Decoded,
    string Description);

/// <summary>
/// Conservative, offline format detector. It never treats a detected share-link format
/// as a converted or validated runtime profile.
/// </summary>
public static class SubscriptionFormatDetector
{
    public const int MaximumPayloadBytes = 10 * 1024 * 1024;

    private static readonly string[] KnownSchemes =
    [
        "vless", "vmess", "trojan", "ss", "ssr", "hysteria", "hysteria2",
        "tuic", "socks", "socks5", "http", "https", "wireguard", "wg", "openvpn"
    ];

    public static SubscriptionDetectionResult Detect(ReadOnlySpan<byte> payload)
    {
        if (payload.IsEmpty)
            throw new InvalidOperationException("订阅内容为空。");
        if (payload.Length > MaximumPayloadBytes)
            throw new InvalidOperationException("订阅内容超过 10 MB，已拒绝解析。");

        var text = Encoding.UTF8.GetString(payload).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
        if (string.IsNullOrWhiteSpace(text))
            throw new InvalidOperationException("订阅内容为空。");

        if (TryDetectJson(text, out var jsonResult))
            return jsonResult;

        if (LooksLikeMihomoYaml(text))
            return new(SubscriptionFormat.MihomoYaml, Array.Empty<string>(), CountYamlProxyEntries(text), false,
                "检测到 Clash/Mihomo YAML；应交由 Mihomo 内核校验，不可直接交给 sing-box。");

        var decoded = TryDecodeBase64(text);
        if (decoded is not null)
        {
            var decodedText = Encoding.UTF8.GetString(decoded).TrimStart('\uFEFF', ' ', '\r', '\n', '\t');
            if (TryDetectJson(decodedText, out jsonResult))
                return jsonResult with { WasBase64Decoded = true };
            if (LooksLikeMihomoYaml(decodedText))
                return new(SubscriptionFormat.MihomoYaml, Array.Empty<string>(), CountYamlProxyEntries(decodedText), true,
                    "检测到 Base64 编码的 Clash/Mihomo YAML；应交由 Mihomo 内核校验。");

            var links = ParseShareLinks(decodedText);
            if (links.Count > 0)
                return new(SubscriptionFormat.ShareLinks, links, CountShareLinks(decodedText), true,
                    "检测到 Base64 编码的代理分享链接；仅完成格式识别，尚未转换为内核配置。");
        }

        var directLinks = ParseShareLinks(text);
        if (directLinks.Count > 0)
            return new(SubscriptionFormat.ShareLinks, directLinks, CountShareLinks(text), false,
                "检测到代理分享链接；仅完成格式识别，尚未转换为内核配置。");

        return new(SubscriptionFormat.Unknown, Array.Empty<string>(), 0, false,
            "无法识别订阅格式；未将未知内容交给 VPN 内核执行。");
    }

    private static bool TryDetectJson(string text, out SubscriptionDetectionResult result)
    {
        result = new(SubscriptionFormat.Unknown, Array.Empty<string>(), 0, false, "未知 JSON。");
        try
        {
            using var document = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 64 });
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return false;

            if (root.TryGetProperty("outbounds", out var outbounds) &&
                outbounds.ValueKind == JsonValueKind.Array && outbounds.GetArrayLength() > 0)
            {
                result = new(SubscriptionFormat.SingBoxJson, Array.Empty<string>(), outbounds.GetArrayLength(), false,
                    "检测到 sing-box JSON；仍需使用当前安装的 sing-box 核心执行配置检查。");
                return true;
            }

            if (root.TryGetProperty("proxies", out var proxies) && proxies.ValueKind == JsonValueKind.Array)
            {
                result = new(SubscriptionFormat.Unknown, Array.Empty<string>(), proxies.GetArrayLength(), false,
                    "检测到包含 proxies 数组的 JSON，但它不是标准 sing-box 配置；需要进一步识别提供商格式。");
                return true;
            }
        }
        catch (JsonException) { }
        return false;
    }

    private static bool LooksLikeMihomoYaml(string text) =>
        text.Contains("proxies:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("proxy-providers:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("proxy-groups:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("mixed-port:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("socks-port:", StringComparison.OrdinalIgnoreCase) ||
        text.Contains("rules:", StringComparison.OrdinalIgnoreCase);

    private static int CountYamlProxyEntries(string text)
    {
        var count = 0;
        var inProxies = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.Trim() == "proxies:") { inProxies = true; continue; }
            if (inProxies && line.Length > 0 && !char.IsWhiteSpace(line[0]) && !line.TrimStart().StartsWith("#"))
                inProxies = false;
            if (inProxies && line.TrimStart().StartsWith("- ", StringComparison.Ordinal))
                count++;
        }
        return count;
    }

    private static byte[]? TryDecodeBase64(string text)
    {
        var compact = new string(text.Where(c => !char.IsWhiteSpace(c)).ToArray())
            .Replace('-', '+').Replace('_', '/');
        if (compact.Length < 16 || compact.Any(c => !(char.IsLetterOrDigit(c) || c is '+' or '/' or '=')))
            return null;
        compact = compact.TrimEnd('=');
        compact += new string('=', (4 - compact.Length % 4) % 4);
        try { return Convert.FromBase64String(compact); }
        catch (FormatException) { return null; }
    }

    private static List<string> ParseShareLinks(string text)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var token in text.Split(['\r', '\n', ' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = token.IndexOf("://", StringComparison.Ordinal);
            if (separator <= 0) continue;
            var scheme = token[..separator].Trim().ToLowerInvariant();
            if (KnownSchemes.Contains(scheme, StringComparer.OrdinalIgnoreCase))
                found.Add(scheme);
        }
        return found.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static int CountShareLinks(string text) =>
        text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .Count(line => line.Contains("://", StringComparison.Ordinal));
}
