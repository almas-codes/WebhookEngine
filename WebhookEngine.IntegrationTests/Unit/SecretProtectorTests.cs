using System.Security.Cryptography;
using FluentAssertions;
using WebhookEngine.Core.Signing;

namespace WebhookEngine.IntegrationTests.Unit;

public class SecretProtectorTests
{
    private static SecretProtector CreateProtector() => new(RandomNumberGenerator.GetBytes(32));

    [Fact]
    public void Protect_ThenUnprotect_ReturnsOriginalSecret()
    {
        var protector = CreateProtector();
        var secret = StandardWebhookSigner.GenerateSecret();

        var stored = protector.Protect(secret);

        stored.Should().StartWith(SecretProtector.Prefix);
        stored.Should().NotContain(secret["whsec_".Length..]);
        protector.Unprotect(stored).Should().Be(secret);
    }

    [Fact]
    public void Protect_SameSecretTwice_ProducesDifferentCiphertext()
    {
        // a fresh nonce per write, so equal secrets cannot be spotted in the table
        var protector = CreateProtector();
        var secret = StandardWebhookSigner.GenerateSecret();

        protector.Protect(secret).Should().NotBe(protector.Protect(secret));
    }

    [Fact]
    public void Unprotect_TamperedCiphertext_Throws()
    {
        var protector = CreateProtector();
        var stored = protector.Protect(StandardWebhookSigner.GenerateSecret());
        var bytes = Convert.FromBase64String(stored[SecretProtector.Prefix.Length..]);
        bytes[^1] ^= 0x01;
        var tampered = SecretProtector.Prefix + Convert.ToBase64String(bytes);

        var act = () => protector.Unprotect(tampered);

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Unprotect_WithDifferentKey_Throws()
    {
        var stored = CreateProtector().Protect(StandardWebhookSigner.GenerateSecret());

        var act = () => CreateProtector().Unprotect(stored);

        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Unprotect_LegacyPlaintextValue_ReturnsItUnchanged()
    {
        // rows written before encryption at rest keep working until startup re-encrypts them
        var legacy = StandardWebhookSigner.GenerateSecret();

        CreateProtector().Unprotect(legacy).Should().Be(legacy);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not base64!")]
    [InlineData("AAAA")] // 3 bytes, not 32
    public void FromBase64Key_MissingOrInvalidKey_Throws(string? key)
    {
        var act = () => SecretProtector.FromBase64Key(key);

        act.Should().Throw<Exception>().Where(e => e is InvalidOperationException || e is ArgumentException);
    }
}
