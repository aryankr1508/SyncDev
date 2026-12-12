using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace SyncDev.Intelligence.Security;

public sealed class ApiKeyProtector
{
    private readonly IDataProtector _protector;

    public ApiKeyProtector(IDataProtectionProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        _protector = provider.CreateProtector("SyncDev.Intelligence.ProviderKeys.v1");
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
        catch (CryptographicException)
        {
            return string.Empty;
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
}
