using System.Net;
using System.Net.Sockets;

namespace SyncDev.Intelligence.Security;

public sealed class SsrfValidationResult
{
    public bool Allowed { get; init; }
    public string? Error { get; init; }
    public Uri? ValidatedUri { get; init; }
}

public sealed class SsrfUrlGuard
{
    private readonly HashSet<string> _allowlistedHosts;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _dnsResolver;

    public SsrfUrlGuard(
        IConfiguration? configuration = null,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        var hosts = configuration?.GetSection("AI:AllowlistedLocalHosts").Get<string[]>() ?? [];
        _allowlistedHosts = new HashSet<string>(
            hosts.Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()),
            StringComparer.OrdinalIgnoreCase);
        _dnsResolver = dnsResolver ?? Dns.GetHostAddressesAsync;
    }

    public bool IsAllowlistedLocalHost(string? host) =>
        !string.IsNullOrWhiteSpace(host) && _allowlistedHosts.Contains(host.Trim());

    public async Task<SsrfValidationResult> ValidateAsync(
        string? rawUrl,
        bool isSelfHostedOllama = false,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return new SsrfValidationResult { Allowed = false, Error = "Provider base URL is required." };
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return new SsrfValidationResult { Allowed = false, Error = "Invalid provider base URL." };
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            return new SsrfValidationResult { Allowed = false, Error = "Userinfo credentials are not permitted in base URL." };
        }

        var host = uri.DnsSafeHost;
        // Config-only local host allowlist: setting providerType=ollama does NOT bypass private IP/localhost protections unless admin allowlists the host.
        var isExplicitlyAllowlisted = IsAllowlistedLocalHost(host);

        if (uri.Scheme != Uri.UriSchemeHttps && !(isExplicitlyAllowlisted && uri.Scheme == Uri.UriSchemeHttp))
        {
            return new SsrfValidationResult
            {
                Allowed = false,
                Error = "Provider URL must use HTTPS (HTTP is permitted only for hosts explicitly allowlisted in AI:AllowlistedLocalHosts).",
            };
        }

        if (IPAddress.TryParse(host, out var literalIp))
        {
            if (IsDisallowedIp(literalIp) && !isExplicitlyAllowlisted)
            {
                return new SsrfValidationResult
                {
                    Allowed = false,
                    Error = $"Blocked private, loopback, or link-local IP address '{literalIp}'.",
                };
            }

            return new SsrfValidationResult { Allowed = true, ValidatedUri = uri };
        }

        if (isExplicitlyAllowlisted)
        {
            return new SsrfValidationResult { Allowed = true, ValidatedUri = uri };
        }

        IPAddress[] resolved;
        try
        {
            resolved = await _dnsResolver(host, cancellationToken);
        }
        catch (SocketException)
        {
            return new SsrfValidationResult { Allowed = false, Error = $"Could not resolve host '{host}'." };
        }

        if (resolved.Length == 0 || resolved.Any(IsDisallowedIp))
        {
            return new SsrfValidationResult
            {
                Allowed = false,
                Error = $"Host '{host}' resolves to a restricted private or metadata address.",
            };
        }

        return new SsrfValidationResult { Allowed = true, ValidatedUri = uri };
    }

    public SocketsHttpHandler CreateSafeSocketsHttpHandler() => new()
    {
        AllowAutoRedirect = false,
        ConnectCallback = ConnectValidatingIpAsync,
    };

    public async ValueTask<Stream> ConnectValidatingIpAsync(
        SocketsHttpConnectionContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var host = context.DnsEndPoint.Host;
        var allowlisted = IsAllowlistedLocalHost(host);

        var addresses = IPAddress.TryParse(host, out var parsed)
            ? [parsed]
            : await _dnsResolver(host, cancellationToken);

        if (addresses.Length == 0)
        {
            throw new HttpRequestException($"DNS resolution returned no addresses for '{host}'.");
        }

        if (!allowlisted && addresses.Any(IsDisallowedIp))
        {
            throw new HttpRequestException($"Blocked outbound connection to private or metadata IP for '{host}'.");
        }

        var targetIp = addresses[0];
        var socket = new Socket(targetIp.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
        {
            NoDelay = true,
        };

        try
        {
            await socket.ConnectAsync(targetIp, context.DnsEndPoint.Port, cancellationToken);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public static bool IsDisallowedIp(IPAddress ip)
    {
        ArgumentNullException.ThrowIfNull(ip);

        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6SiteLocal || ip.IsIPv6Multicast)
            {
                return true;
            }

            var bytes = ip.GetAddressBytes();
            return (bytes[0] & 0xfe) == 0xfc;
        }

        var v4 = ip.GetAddressBytes();
        return v4[0] == 0
            || v4[0] == 10
            || v4[0] == 127
            || (v4[0] == 169 && v4[1] == 254)
            || (v4[0] == 172 && v4[1] >= 16 && v4[1] <= 31)
            || (v4[0] == 192 && v4[1] == 168)
            || (v4[0] == 100 && v4[1] >= 64 && v4[1] <= 127)
            || v4[0] >= 224;
    }
}
