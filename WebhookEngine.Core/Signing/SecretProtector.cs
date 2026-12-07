using System.Security.Cryptography;
using System.Text;

namespace WebhookEngine.Core.Signing;

// encrypts endpoint signing secrets at rest with AES-256-GCM.
// stored form: "enc:v1:" + base64(nonce | ciphertext | tag). the key comes from configuration, never from the database.
public sealed class SecretProtector
{
    public const string Prefix = "enc:v1:";
    public const string KeyConfigPath = "SecretProtection:Key";

    private const int KeySize = 32;
    private const int NonceSize = 12;
    private const int TagSize = 16;

    // binds each ciphertext to its purpose, so it cannot be swapped into another encrypted field
    private static readonly byte[] AssociatedData = Encoding.UTF8.GetBytes("webhookengine/endpoint-signing-secret");

    private readonly byte[] _key;

    public SecretProtector(byte[] key)
    {
        if (key.Length != KeySize)
            throw new ArgumentException($"the secret protection key must be {KeySize} bytes (AES-256).", nameof(key));

        _key = key.ToArray();
    }

    public static SecretProtector FromBase64Key(string? base64Key)
    {
        if (string.IsNullOrWhiteSpace(base64Key))
            throw new InvalidOperationException(
                $"{KeyConfigPath} is not set. Generate a key with `openssl rand -base64 32` and set it in the " +
                "SecretProtection__Key environment variable. The API and the Worker must use the same key.");

        try
        {
            return new SecretProtector(Convert.FromBase64String(base64Key));
        }
        catch (FormatException)
        {
            throw new InvalidOperationException($"{KeyConfigPath} must be base64 of {KeySize} random bytes.");
        }
    }

    public static bool IsProtected(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);

    public string Protect(string plaintext)
    {
        var plain = Encoding.UTF8.GetBytes(plaintext);
        var output = new byte[NonceSize + plain.Length + TagSize];

        var nonce = output.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);

        using var aes = new AesGcm(_key, TagSize);
        aes.Encrypt(nonce, plain, output.AsSpan(NonceSize, plain.Length), output.AsSpan(NonceSize + plain.Length), AssociatedData);

        return Prefix + Convert.ToBase64String(output);
    }

    // values stored before encryption was added come back unchanged; startup re-encrypts them
    public string Unprotect(string stored)
    {
        if (!IsProtected(stored)) return stored;

        var data = Convert.FromBase64String(stored[Prefix.Length..]);
        if (data.Length < NonceSize + TagSize)
            throw new CryptographicException("protected secret is truncated.");

        var cipherLength = data.Length - NonceSize - TagSize;
        var plain = new byte[cipherLength];

        using var aes = new AesGcm(_key, TagSize);
        aes.Decrypt(
            data.AsSpan(0, NonceSize),
            data.AsSpan(NonceSize, cipherLength),
            data.AsSpan(NonceSize + cipherLength),
            plain,
            AssociatedData);

        return Encoding.UTF8.GetString(plain);
    }
}
