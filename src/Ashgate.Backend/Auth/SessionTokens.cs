using System.Buffers.Text;
using System.Security.Cryptography;

namespace Ashgate.Backend.Auth;

// Session tokens are 32 random bytes, base64url-encoded. Only their SHA-256 is stored.
public static class SessionTokens
{
    private const int TokenBytes = 32;

    public static (string Token, byte[] Hash) Create()
    {
        var bytes = RandomNumberGenerator.GetBytes(TokenBytes);
        return (Base64Url.EncodeToString(bytes), SHA256.HashData(bytes));
    }

    public static bool TryHash(string token, out byte[] hash)
    {
        hash = [];
        // TryDecodeFromChars throws on characters outside base64url, so check first.
        if (!Base64Url.IsValid(token, out var length) || length != TokenBytes)
        {
            return false;
        }
        Span<byte> bytes = stackalloc byte[TokenBytes];
        if (!Base64Url.TryDecodeFromChars(token, bytes, out var written) || written != TokenBytes)
        {
            return false;
        }
        hash = SHA256.HashData(bytes);
        return true;
    }
}
