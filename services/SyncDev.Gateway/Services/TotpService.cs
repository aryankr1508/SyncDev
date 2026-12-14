using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using SyncDev.Domain.Primitives;

namespace SyncDev.Gateway.Services;

/// <summary>
/// RFC 6238 TOTP generator/verifier and hashed recovery-code manager.
/// </summary>
public sealed class TotpService
{
    public const string MfaPendingCookieName = "SyncDev.MfaPending";
    private const string MfaPendingPurpose = "SyncDev.Gateway.MfaPending.v1";
    private const string Base32Alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZ234567";
    private readonly TimeProvider _time;

    public TotpService(TimeProvider time)
    {
        _time = time;
    }

    public static void IssuePendingMfaCookie(
        HttpResponse response,
        IDataProtectionProvider dataProtection,
        TimeProvider time,
        Guid userId,
        bool isHttps)
    {
        var protector = dataProtection.CreateProtector(MfaPendingPurpose);
        var exp = time.GetUtcNow().AddMinutes(5).ToUnixTimeSeconds();
        var payload = protector.Protect($"{userId:N}|{exp}");
        response.Cookies.Append(MfaPendingCookieName, payload, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Secure = isHttps,
            Expires = time.GetUtcNow().AddMinutes(5),
        });
    }

    public static bool TryReadPendingMfaUserId(
        HttpRequest request,
        IDataProtectionProvider dataProtection,
        TimeProvider time,
        out Guid userId)
    {
        userId = Guid.Empty;
        if (!request.Cookies.TryGetValue(MfaPendingCookieName, out var raw) || string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        try
        {
            var protector = dataProtection.CreateProtector(MfaPendingPurpose);
            var text = protector.Unprotect(raw);
            var parts = text.Split('|');
            if (parts.Length != 2
                || !Guid.TryParse(parts[0], out var parsedId)
                || !long.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var exp)
                || exp <= time.GetUtcNow().ToUnixTimeSeconds())
            {
                return false;
            }

            userId = parsedId;
            return true;
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            return false;
        }
    }

    public static void ClearPendingMfaCookie(HttpResponse response) =>
        response.Cookies.Delete(MfaPendingCookieName);

    public static string GenerateBase32Secret(int bytes = 20) =>
        ToBase32(RandomNumberGenerator.GetBytes(bytes));

    public static (IReadOnlyList<string> PlaintextCodes, string HashedJson) GenerateRecoveryCodes(int count = 6)
    {
        var codes = new List<string>(count);
        var hashes = new List<string>(count);
        for (var i = 0; i < count; i++)
        {
            var code = $"{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2))}-{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(2))}";
            codes.Add(code);
            hashes.Add(SecretHasher.Hash(code));
        }

        return (codes, JsonSerializer.Serialize(hashes));
    }

    public bool VerifyCode(string base32Secret, string? code, int windowSteps = 1)
    {
        if (string.IsNullOrWhiteSpace(base32Secret) || string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var clean = code.Trim();
        if (clean.Length != 6 || !int.TryParse(clean, NumberStyles.None, CultureInfo.InvariantCulture, out _))
        {
            return false;
        }

        var key = FromBase32(base32Secret);
        var step = _time.GetUtcNow().ToUnixTimeSeconds() / 30;
        for (var offset = -windowSteps; offset <= windowSteps; offset++)
        {
            var expected = ComputeTotp(key, step + offset);
            if (CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected),
                Encoding.UTF8.GetBytes(clean)))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryConsumeRecoveryCode(string? hashedJson, string? candidate, out string updatedHashedJson)
    {
        updatedHashedJson = hashedJson ?? "[]";
        if (string.IsNullOrWhiteSpace(hashedJson) || string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        var hashes = JsonSerializer.Deserialize<List<string>>(hashedJson) ?? [];
        var cleanHash = Encoding.UTF8.GetBytes(SecretHasher.Hash(candidate.Trim().ToLowerInvariant()));
        var matchIndex = hashes.FindIndex(h =>
        {
            var hb = Encoding.UTF8.GetBytes(h);
            return hb.Length == cleanHash.Length && CryptographicOperations.FixedTimeEquals(cleanHash, hb);
        });
        if (matchIndex < 0)
        {
            return false;
        }

        hashes.RemoveAt(matchIndex);
        updatedHashedJson = JsonSerializer.Serialize(hashes);
        return true;
    }

    public static string ComputeTotp(byte[] key, long timestep)
    {
        Span<byte> counter = stackalloc byte[8];
        for (var i = 7; i >= 0; i--)
        {
            counter[i] = (byte)(timestep & 0xff);
            timestep >>= 8;
        }

#pragma warning disable CA5350 // RFC 6238 TOTP standard mandates HMAC-SHA1
        var hash = HMACSHA1.HashData(key, counter);
#pragma warning restore CA5350
        var offset = hash[^1] & 0x0f;
        var binary = ((hash[offset] & 0x7f) << 24)
            | ((hash[offset + 1] & 0xff) << 16)
            | ((hash[offset + 2] & 0xff) << 8)
            | (hash[offset + 3] & 0xff);
        var otp = binary % 1_000_000;
        return otp.ToString("D6", CultureInfo.InvariantCulture);
    }

    private static string ToBase32(byte[] data)
    {
        var sb = new StringBuilder();
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var b in data)
        {
            buffer = (buffer << 8) | b;
            bitsLeft += 8;
            while (bitsLeft >= 5)
            {
                sb.Append(Base32Alphabet[(buffer >> (bitsLeft - 5)) & 31]);
                bitsLeft -= 5;
            }
        }

        if (bitsLeft > 0)
        {
            sb.Append(Base32Alphabet[(buffer << (5 - bitsLeft)) & 31]);
        }

        return sb.ToString();
    }

    private static byte[] FromBase32(string base32)
    {
        var clean = base32.Trim().TrimEnd('=').ToUpperInvariant();
        var result = new List<byte>();
        var buffer = 0;
        var bitsLeft = 0;
        foreach (var c in clean)
        {
            var idx = Base32Alphabet.IndexOf(c);
            if (idx < 0) continue;
            buffer = (buffer << 5) | idx;
            bitsLeft += 5;
            if (bitsLeft >= 8)
            {
                result.Add((byte)((buffer >> (bitsLeft - 8)) & 0xff));
                bitsLeft -= 8;
            }
        }

        return [.. result];
    }
}
