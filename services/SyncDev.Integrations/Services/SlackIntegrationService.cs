using System.Security.Cryptography;
using System.Text;

namespace SyncDev.Integrations.Services;

public sealed class SlackIntegrationService
{
    private readonly TimeProvider _time;

    public SlackIntegrationService(TimeProvider time)
    {
        _time = time;
    }

    public bool VerifySlackSignature(string signingSecret, string? timestampHeader, string? signatureHeader, string rawBody)
    {
        if (string.IsNullOrWhiteSpace(signingSecret)
            || !long.TryParse(timestampHeader, out var ts)
            || string.IsNullOrWhiteSpace(signatureHeader))
        {
            return false;
        }

        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        if (Math.Abs(now - ts) > 300)
        {
            return false;
        }

        var basestring = $"v0:{ts}:{rawBody}";
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(signingSecret), Encoding.UTF8.GetBytes(basestring));
        var expected = $"v0={Convert.ToHexStringLower(hash)}";
        var a = Encoding.UTF8.GetBytes(expected);
        var b = Encoding.UTF8.GetBytes(signatureHeader.Trim());
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }

    public object HandleSlashCommand(string? commandText, string? userName)
    {
        var parts = (commandText ?? string.Empty).Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var sub = parts.Length > 0 ? parts[0].ToLowerInvariant() : "help";
        var actor = string.IsNullOrWhiteSpace(userName) ? "slack-user" : userName;

        return sub switch
        {
            "create" => new
            {
                response_type = "ephemeral",
                text = $"SyncDev room requested by {actor}. Open your workspace hub to launch an interview, training, or debugging room.",
            },
            "status" => new
            {
                response_type = "ephemeral",
                text = "SyncDev Integrations service is online and delivering signed webhooks.",
            },
            _ => new
            {
                response_type = "ephemeral",
                text = "SyncDev Slack commands: `/syncdev create` | `/syncdev status`",
            },
        };
    }
}
