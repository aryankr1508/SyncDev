using System.Security.Cryptography;
using System.Text;

namespace SyncDev.Domain.Primitives;

public static class SecretHasher
{
    public static string Hash(string? value)
    {
        var bytes = Encoding.UTF8.GetBytes(value ?? string.Empty);
        var digest = SHA256.HashData(bytes);
        return Convert.ToHexStringLower(digest);
    }

    public static bool FixedTimeEquals(string? plaintext, string? expectedHexHash)
    {
        if (string.IsNullOrEmpty(plaintext) || string.IsNullOrEmpty(expectedHexHash))
        {
            return false;
        }

        var actualBytes = Encoding.UTF8.GetBytes(Hash(plaintext));
        var expectedBytes = Encoding.UTF8.GetBytes(expectedHexHash);
        return actualBytes.Length == expectedBytes.Length
            && CryptographicOperations.FixedTimeEquals(actualBytes, expectedBytes);
    }
}
