using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.EntityFrameworkCore;
using SyncDev.Integrations.Data;

namespace SyncDev.Integrations.Services;

internal static partial class WebhookLog
{
    [LoggerMessage(EventId = 3101, Level = LogLevel.Warning, Message = "Webhook delivery {DeliveryId} failed on attempt {Attempt}")]
    public static partial void DeliveryFailed(ILogger logger, Exception ex, Guid deliveryId, int attempt);

    [LoggerMessage(EventId = 3102, Level = LogLevel.Warning, Message = "Webhook dispatch cycle failed")]
    public static partial void DispatchCycleFailed(ILogger logger, Exception ex);
}

public sealed record CreatedWebhookSubscription(
    Guid SubscriptionId,
    string TargetUrl,
    string Secret,
    string SecretPrefix,
    IReadOnlyList<string> Events);

public sealed class WebhookService
{
    public const int MaxAttempts = 5;
    private const string ProtectorPurpose = "SyncDev.Integrations.WebhookSecret.v1";

    private readonly IntegrationsDbContext _db;
    private readonly IDataProtector _protector;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly TimeProvider _time;
    private readonly ILogger<WebhookService> _logger;
    private readonly bool _allowLocalhostTargets;

    public WebhookService(
        IntegrationsDbContext db,
        IDataProtectionProvider dataProtection,
        IHttpClientFactory httpClientFactory,
        TimeProvider time,
        ILogger<WebhookService> logger,
        IHostEnvironment? env = null)
    {
        _db = db;
        _protector = dataProtection.CreateProtector(ProtectorPurpose);
        _httpClientFactory = httpClientFactory;
        _time = time;
        _logger = logger;
        _allowLocalhostTargets = env?.IsDevelopment() == true;
    }

    public static string ComputeSignatureHeader(string secret, string payloadJson)
    {
        var keyBytes = Encoding.UTF8.GetBytes(secret);
        var payloadBytes = Encoding.UTF8.GetBytes(payloadJson);
        var hash = HMACSHA256.HashData(keyBytes, payloadBytes);
        return $"sha256={Convert.ToHexStringLower(hash)}";
    }

    public static bool VerifySignatureHeader(string secret, string payloadJson, string? signatureHeader)
    {
        if (string.IsNullOrWhiteSpace(signatureHeader) || !signatureHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var expected = ComputeSignatureHeader(secret, payloadJson);
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(signatureHeader.Trim());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public async Task<CreatedWebhookSubscription> CreateSubscriptionAsync(
        string workspaceId,
        string targetUrl,
        IReadOnlyCollection<string>? events,
        bool allowLocalhost,
        CancellationToken ct)
    {
        if (!Uri.TryCreate(targetUrl?.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && !(allowLocalhost && uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
        {
            throw new ArgumentException("Webhook targetUrl must be a valid HTTPS URL.");
        }

        if (!allowLocalhost && await IsDisallowedTargetAsync(uri, ct))
        {
            throw new ArgumentException("Webhook targetUrl resolves to a disallowed private or loopback IP.");
        }

        var cleanEvents = (events is { Count: > 0 } ? events : ["*"])
            .Select(e => e.Trim())
            .Where(e => !string.IsNullOrEmpty(e))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (cleanEvents.Count == 0) cleanEvents.Add("*");

        var secret = "whsec_" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        var entity = new WebhookSubscriptionEntity
        {
            SubscriptionId = Guid.NewGuid(),
            WorkspaceId = workspaceId,
            TargetUrl = uri.ToString(),
            ProtectedSecret = _protector.Protect(secret),
            SecretPrefix = secret[..12],
            EventsJson = JsonSerializer.Serialize(cleanEvents),
            Enabled = true,
            CreatedAtUtc = _time.GetUtcNow(),
        };

        _db.WebhookSubscriptions.Add(entity);
        await _db.SaveChangesAsync(ct);

        return new CreatedWebhookSubscription(entity.SubscriptionId, entity.TargetUrl, secret, entity.SecretPrefix, cleanEvents);
    }

    public async Task<int> EnqueueEventAsync(string workspaceId, string eventType, object payload, CancellationToken ct)
    {
        var subs = await _db.WebhookSubscriptions
            .AsNoTracking()
            .Where(s => s.WorkspaceId == workspaceId && s.Enabled)
            .ToListAsync(ct);

        if (subs.Count == 0) return 0;

        var payloadJson = JsonSerializer.Serialize(new
        {
            eventType,
            workspaceId,
            timestampUtc = _time.GetUtcNow(),
            data = payload,
        });

        var queued = 0;
        var now = _time.GetUtcNow();
        foreach (var sub in subs)
        {
            var subscribedEvents = JsonSerializer.Deserialize<List<string>>(sub.EventsJson) ?? ["*"];
            if (!subscribedEvents.Contains("*", StringComparer.OrdinalIgnoreCase)
                && !subscribedEvents.Contains(eventType, StringComparer.OrdinalIgnoreCase))
            {
                continue;
            }

            _db.WebhookDeliveries.Add(new WebhookDeliveryEntity
            {
                DeliveryId = Guid.NewGuid(),
                SubscriptionId = sub.SubscriptionId,
                WorkspaceId = workspaceId,
                EventType = eventType,
                PayloadJson = payloadJson,
                Status = "pending",
                AttemptCount = 0,
                NextAttemptAtUtc = now,
                CreatedAtUtc = now,
            });
            queued++;
        }

        if (queued > 0)
        {
            await _db.SaveChangesAsync(ct);
        }

        return queued;
    }

    public async Task<int> DispatchDueDeliveriesAsync(int batchSize, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var due = await _db.WebhookDeliveries
            .Where(d => d.Status == "pending" && d.NextAttemptAtUtc <= now)
            .OrderBy(d => d.NextAttemptAtUtc)
            .Take(batchSize)
            .ToListAsync(ct);

        if (due.Count == 0) return 0;

        var subIds = due.Select(d => d.SubscriptionId).Distinct().ToList();
        var subs = await _db.WebhookSubscriptions
            .AsNoTracking()
            .Where(s => subIds.Contains(s.SubscriptionId))
            .ToDictionaryAsync(s => s.SubscriptionId, ct);

        var client = _httpClientFactory.CreateClient("webhook-outbound");
        var processed = 0;

        foreach (var delivery in due)
        {
            processed++;
            if (!subs.TryGetValue(delivery.SubscriptionId, out var sub) || !sub.Enabled)
            {
                delivery.Status = "dead_letter";
                delivery.LastError = "Subscription missing or disabled.";
                continue;
            }

            delivery.AttemptCount++;
            try
            {
                if (!Uri.TryCreate(sub.TargetUrl, UriKind.Absolute, out var targetUri)
                    || (!_allowLocalhostTargets && await IsDisallowedTargetAsync(targetUri, ct)))
                {
                    delivery.Status = "dead_letter";
                    delivery.LastError = "Webhook target blocked by SSRF policy.";
                    continue;
                }

                var secret = _protector.Unprotect(sub.ProtectedSecret);
                var sig = ComputeSignatureHeader(secret, delivery.PayloadJson);

                using var req = new HttpRequestMessage(HttpMethod.Post, sub.TargetUrl);
                req.Content = new StringContent(delivery.PayloadJson, Encoding.UTF8, "application/json");
                req.Headers.TryAddWithoutValidation("X-SyncDev-Signature-256", sig);
                req.Headers.TryAddWithoutValidation("X-SyncDev-Event", delivery.EventType);
                req.Headers.TryAddWithoutValidation("X-SyncDev-Delivery", delivery.DeliveryId.ToString());

                using var resp = await client.SendAsync(req, ct);
                delivery.LastStatusCode = (int)resp.StatusCode;
                if (resp.IsSuccessStatusCode)
                {
                    delivery.Status = "delivered";
                    delivery.DeliveredAtUtc = _time.GetUtcNow();
                    delivery.LastError = null;
                    continue;
                }

                ScheduleRetryOrDlq(delivery, $"HTTP {(int)resp.StatusCode}", _time.GetUtcNow());
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                WebhookLog.DeliveryFailed(_logger, ex, delivery.DeliveryId, delivery.AttemptCount);
                ScheduleRetryOrDlq(delivery, ex.Message[..Math.Min(ex.Message.Length, 480)], _time.GetUtcNow());
            }
        }

        await _db.SaveChangesAsync(ct);
        return processed;
    }

    private static void ScheduleRetryOrDlq(WebhookDeliveryEntity delivery, string error, DateTimeOffset now)
    {
        delivery.LastError = error;
        if (delivery.AttemptCount >= MaxAttempts)
        {
            delivery.Status = "dead_letter";
            return;
        }

        var backoffSeconds = Math.Pow(2, delivery.AttemptCount) * 15;
        delivery.NextAttemptAtUtc = now.AddSeconds(backoffSeconds);
    }

    public static bool IsDisallowedIp(IPAddress ip)
    {
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }

        if (IPAddress.IsLoopback(ip) || IPAddress.Any.Equals(ip) || IPAddress.IPv6Any.Equals(ip))
        {
            return true;
        }

        if (ip.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = ip.GetAddressBytes();
            return b[0] == 0
                || b[0] == 10
                || (b[0] == 100 && b[1] is >= 64 and <= 127)
                || b[0] == 127
                || (b[0] == 169 && b[1] == 254)
                || (b[0] == 172 && b[1] is >= 16 and <= 31)
                || (b[0] == 192 && b[1] == 168)
                || b[0] >= 224;
        }

        if (ip.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (ip.IsIPv6LinkLocal || ip.IsIPv6Multicast || ip.IsIPv6SiteLocal)
            {
                return true;
            }

            var b = ip.GetAddressBytes();
            // fc00::/7 Unique Local Addresses
            if ((b[0] & 0xfe) == 0xfc)
            {
                return true;
            }
        }

        return false;
    }

    public static SocketsHttpHandler CreateSafeSocketsHttpHandler(
        bool allowLocalhost = false,
        Func<string, CancellationToken, Task<IPAddress[]>>? dnsResolver = null)
    {
        dnsResolver ??= static (host, ct) => Dns.GetHostAddressesAsync(host, ct);
        return new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectCallback = async (context, ct) =>
            {
                var host = context.DnsEndPoint.Host;
                IPAddress[] addrs = IPAddress.TryParse(host, out var literalIp)
                    ? [literalIp]
                    : await dnsResolver(host, ct);

                IPAddress? vetted = null;
                foreach (var ip in addrs)
                {
                    if (allowLocalhost && IPAddress.IsLoopback(ip))
                    {
                        vetted ??= ip;
                        continue;
                    }

                    if (IsDisallowedIp(ip))
                    {
                        throw new HttpRequestException($"Webhook target '{host}' resolved to disallowed IP '{ip}'.");
                    }

                    vetted ??= ip;
                }

                if (vetted is null)
                {
                    throw new HttpRequestException($"Webhook target '{host}' resolved to no addresses.");
                }

                var socket = new Socket(vetted.AddressFamily, SocketType.Stream, ProtocolType.Tcp)
                {
                    NoDelay = true,
                };
                try
                {
                    await socket.ConnectAsync(new IPEndPoint(vetted, context.DnsEndPoint.Port), ct);
                    return new NetworkStream(socket, ownsSocket: true);
                }
                catch
                {
                    socket.Dispose();
                    throw;
                }
            },
        };
    }

    private static async Task<bool> IsDisallowedTargetAsync(Uri uri, CancellationToken ct)
    {
        if (uri.IsLoopback) return true;
        var addrs = IPAddress.TryParse(uri.Host, out var literalIp)
            ? [literalIp]
            : await Dns.GetHostAddressesAsync(uri.Host, ct);
        return addrs.Length == 0 || addrs.Any(IsDisallowedIp);
    }
}
