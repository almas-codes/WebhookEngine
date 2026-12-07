using System.Security.Cryptography;
using System.Text;

namespace WebhookEngine.Core.Signing;

// Standard Webhooks signing: https://www.standardwebhooks.com
// signed content is "{webhook-id}.{webhook-timestamp}.{body}", HMAC-SHA256 keyed with the base64-decoded secret.
public static class StandardWebhookSigner
{
    public const string SecretPrefix = "whsec_";
    public const string SignatureVersion = "v1";

    public static string GenerateSecret() =>
        SecretPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

    // returns the value for the webhook-signature header, e.g. "v1,<base64>"
    public static string Sign(string secret, string messageId, long timestamp, string payload)
    {
        var content = Encoding.UTF8.GetBytes($"{messageId}.{timestamp}.{payload}");
        using var hmac = new HMACSHA256(DecodeSecret(secret));
        return $"{SignatureVersion},{Convert.ToBase64String(hmac.ComputeHash(content))}";
    }

    // checks the timestamp is within tolerance (replay protection) and that a listed signature matches
    public static bool Verify(
        string secret,
        string messageId,
        string timestampHeader,
        string payload,
        string signatureHeader,
        DateTimeOffset now,
        TimeSpan tolerance)
    {
        if (!long.TryParse(timestampHeader, out var timestamp)) return false;
        if (Math.Abs(now.ToUnixTimeSeconds() - timestamp) > tolerance.TotalSeconds) return false;

        var expected = Encoding.UTF8.GetBytes(Sign(secret, messageId, timestamp, payload));

        // the header can carry several space-separated signatures while a secret is rotated
        foreach (var candidate in signatureHeader.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(candidate), expected))
                return true;
        }
        return false;
    }

    // a usable secret is "whsec_" followed by base64 of 24 to 64 bytes, as the spec requires.
    // anything else (for example an old hash from before per-endpoint secrets) must never be used as a key.
    public static bool IsValidSecret(string? secret)
    {
        if (string.IsNullOrEmpty(secret) || !secret.StartsWith(SecretPrefix, StringComparison.Ordinal)) return false;

        Span<byte> key = stackalloc byte[64];
        return Convert.TryFromBase64String(secret[SecretPrefix.Length..], key, out var length) && length >= 24;
    }

    private static byte[] DecodeSecret(string secret)
    {
        if (!IsValidSecret(secret))
            throw new ArgumentException("signing secret must be whsec_ followed by base64 of 24 to 64 bytes.", nameof(secret));

        return Convert.FromBase64String(secret[SecretPrefix.Length..]);
    }
}
