using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace SyncDev.Intelligence.Security;

public sealed partial class ApiKeyProtector
{
    private readonly IDataProtector _protector;
    private readonly ILogger<ApiKeyProtector> _logger;

    public ApiKeyProtector(
        IDataProtectionProvider provider,
        ILogger<ApiKeyProtector>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector("SyncDev.Intelligence.ProviderKeys.v1");
        _logger = logger ?? NullLogger<ApiKeyProtector>.Instance;
    }

    public string Protect(string? rawApiKey)
    {
        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            return string.Empty;
        }

        return _protector.Protect(rawApiKey.Trim());
    }

    public string Unprotect(string? protectedApiKey)
    {
        if (string.IsNullOrWhiteSpace(protectedApiKey))
        {
            return string.Empty;
        }

        try
        {
            return _protector.Unprotect(protectedApiKey);
        }
        catch (CryptographicException ex)
        {
            LogDecryptFailed(_logger, ex);
            throw new InvalidOperationException(
                "Stored provider API key could not be decrypted. Check DataProtection key persistence or re-save the key.",
                ex);
        }
    }

    public static string MaskKey(string? rawApiKey)
    {
        if (string.IsNullOrWhiteSpace(rawApiKey))
        {
            return string.Empty;
        }

        var trimmed = rawApiKey.Trim();
        if (trimmed.Length <= 4)
        {
            return "****";
        }

        var prefix = trimmed.Length >= 7 && trimmed[..3].Contains('-', StringComparison.Ordinal)
            ? trimmed[..3].TrimEnd('-')
            : "key";
        return $"{prefix}-…{trimmed[^4..]}";
    }

    [LoggerMessage(
        EventId = 5001,
        Level = LogLevel.Error,
        Message = "Failed to decrypt stored provider API key using DataProtection key ring.")]
    private static partial void LogDecryptFailed(ILogger logger, Exception exception);
}
