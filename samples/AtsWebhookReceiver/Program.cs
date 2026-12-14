using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

var received = new ConcurrentQueue<JsonElement>();

app.MapGet("/health", () => Results.Ok(new { status = "ok", receivedCount = received.Count }));

app.MapGet("/webhooks/events", () => Results.Ok(received.ToArray()));

app.MapPost("/webhooks/syncdev", async (HttpContext ctx, IConfiguration cfg, CancellationToken ct) =>
{
    using var reader = new StreamReader(ctx.Request.Body);
    var body = await reader.ReadToEndAsync(ct);

    var secret = cfg["SYNCDEV_WEBHOOK_SECRET"] ?? Environment.GetEnvironmentVariable("SYNCDEV_WEBHOOK_SECRET") ?? string.Empty;
    if (!string.IsNullOrEmpty(secret))
    {
        var sigHeader = ctx.Request.Headers["X-SyncDev-Signature-256"].FirstOrDefault();
        if (string.IsNullOrWhiteSpace(sigHeader) || !sigHeader.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase))
        {
            return Results.Unauthorized();
        }

        var expected = $"sha256={Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(body)))}";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(sigHeader.Trim())))
        {
            return Results.Unauthorized();
        }
    }

    using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
    received.Enqueue(doc.RootElement.Clone());
    while (received.Count > 100 && received.TryDequeue(out _))
    {
    }

    return Results.Accepted();
});

app.Run();
