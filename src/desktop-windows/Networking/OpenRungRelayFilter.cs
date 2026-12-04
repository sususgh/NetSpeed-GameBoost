using System.Net;
using System.Net.Sockets;

namespace NetSpeed.GameBoost.Desktop.Networking;

/// <summary>
/// Rejects stale or unsafe relay descriptors before presenting them as connectable.
/// This is descriptor hygiene only; the upstream connection engine still performs
/// transport-specific reachability, handshake and session-health checks.
/// </summary>
public static class OpenRungRelayFilter
{
    public static IReadOnlyList<OpenRungRelay> Filter(
        IEnumerable<OpenRungRelay> candidates,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var instant = now ?? DateTimeOffset.UtcNow;
        return candidates
            .Where(relay => IsUsableDescriptor(relay, instant))
            .GroupBy(relay => relay.Id, StringComparer.Ordinal)
            .Select(group => group.OrderBy(relay => relay.ProbeLatencyMs ?? long.MaxValue).First())
            .OrderBy(relay => relay.ProbeLatencyMs ?? long.MaxValue)
            .ThenBy(relay => relay.Name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static bool IsUsableDescriptor(OpenRungRelay? relay, DateTimeOffset now)
    {
        if (relay is null ||
            string.IsNullOrWhiteSpace(relay.Id) ||
            string.IsNullOrWhiteSpace(relay.Name) ||
            relay.ExpiresAt <= now ||
            relay.Port is < 1 or > 65535 ||
            relay.ProbeLatencyMs is < 0 ||
            !IsPublicEndpointHost(relay.Host))
            return false;

        return true;
    }

    private static bool IsPublicEndpointHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253 ||
            host.Any(char.IsWhiteSpace) || host.Contains('/') || host.Contains('\\') ||
            host.Contains('@') || host.Contains(':') && !IPAddress.TryParse(host.Trim('[', ']'), out _))
            return false;

        var normalized = host.Trim('[', ']').TrimEnd('.');
        if (string.IsNullOrWhiteSpace(normalized) ||
            normalized.Equals("localhost", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
            normalized.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return false;

        if (IPAddress.TryParse(normalized, out var address))
            return IsPublicIp(address);

        return Uri.CheckHostName(normalized) == UriHostNameType.Dns &&
               normalized.Contains('.') &&
               normalized.Split('.').All(label =>
                   label.Length is > 0 and <= 63 &&
                   label[0] != '-' && label[^1] != '-' &&
                   label.All(character => char.IsLetterOrDigit(character) || character == '-'));
    }

    private static bool IsPublicIp(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            return IsPublicIp(address.MapToIPv4());

        if (IPAddress.IsLoopback(address) || address.IsIPv6LinkLocal ||
            address.IsIPv6Multicast || address.Equals(IPAddress.IPv6Any) ||
            address.Equals(IPAddress.Any) || address.Equals(IPAddress.IPv6None))
            return false;

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            var bytes = address.GetAddressBytes();
            // Reject IPv6 unique-local (fc00::/7), documentation (2001:db8::/32),
            // and other non-global special-use ranges.
            return (bytes[0] & 0xFE) != 0xFC &&
                   !(bytes[0] == 0x20 && bytes[1] == 0x01 &&
                     bytes[2] == 0x0D && bytes[3] == 0xB8);
        }

        if (address.AddressFamily != AddressFamily.InterNetwork)
            return false;

        var b = address.GetAddressBytes();
        // Reject private, loopback, link-local, carrier-grade NAT, multicast,
        // unspecified and reserved high ranges.
        return b[0] != 0 && b[0] != 10 && b[0] != 127 &&
               !(b[0] == 100 && b[1] is >= 64 and <= 127) &&
               !(b[0] == 169 && b[1] == 254) &&
               !(b[0] == 172 && b[1] is >= 16 and <= 31) &&
               !(b[0] == 192 && b[1] == 168) &&
               !(b[0] == 192 && b[1] == 0 && b[2] == 0) &&
               !(b[0] == 192 && b[1] == 0 && b[2] == 2) &&
               !(b[0] == 198 && b[1] is 18 or 19) &&
               !(b[0] == 198 && b[1] == 51 && b[2] == 100) &&
               !(b[0] == 203 && b[1] == 0 && b[2] == 113) &&
               b[0] < 224;
    }
}
