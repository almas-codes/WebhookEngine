using System.Security.Cryptography;
using System.Text;
using FluentAssertions;
using WebhookEngine.Core.Signing;

namespace WebhookEngine.IntegrationTests.Unit;

public class StandardWebhookSignerTests
{
    private const string MessageId = "msg_2f1c";
    private const string Payload = "{\"amount\":100}";
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Tolerance = TimeSpan.FromMinutes(5);

    [Fact]
    public void GenerateSecret_ReturnsWhsecPrefixedKeyOf32Bytes()
    {
        var secret = StandardWebhookSigner.GenerateSecret();

        secret.Should().StartWith("whsec_");
        Convert.FromBase64String(secret["whsec_".Length..]).Should().HaveCount(32);
    }

    [Fact]
    public void Sign_ComputesHmacOverIdTimestampAndPayload()
    {
        var secret = StandardWebhookSigner.GenerateSecret();
        var timestamp = Now.ToUnixTimeSeconds();

        var signature = StandardWebhookSigner.Sign(secret, MessageId, timestamp, Payload);

        // independent computation of the Standard Webhooks formula
        var key = Convert.FromBase64String(secret["whsec_".Length..]);
        using var hmac = new HMACSHA256(key);
        var expected = "v1," + Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes($"{MessageId}.{timestamp}.{Payload}")));
        signature.Should().Be(expected);
    }

    [Fact]
    public void Verify_ValidSignature_ReturnsTrue()
    {
        var secret = StandardWebhookSigner.GenerateSecret();
        var timestamp = Now.ToUnixTimeSeconds();
        var signature = StandardWebhookSigner.Sign(secret, MessageId, timestamp, Payload);

        var valid = StandardWebhookSigner.Verify(secret, MessageId, timestamp.ToString(), Payload, signature, Now, Tolerance);

        valid.Should().BeTrue();
    }

    [Fact]
    public void Verify_TamperedPayload_ReturnsFalse()
    {
        var secret = StandardWebhookSigner.GenerateSecret();
        var timestamp = Now.ToUnixTimeSeconds();
        var signature = StandardWebhookSigner.Sign(secret, MessageId, timestamp, Payload);

        var valid = StandardWebhookSigner.Verify(secret, MessageId, timestamp.ToString(), "{\"amount\":999}", signature, Now, Tolerance);

        valid.Should().BeFalse();
    }

    [Fact]
    public void Verify_WrongSecret_ReturnsFalse()
    {
        var signingSecret = StandardWebhookSigner.GenerateSecret();
        var otherSecret = StandardWebhookSigner.GenerateSecret();
        var timestamp = Now.ToUnixTimeSeconds();
        var signature = StandardWebhookSigner.Sign(signingSecret, MessageId, timestamp, Payload);

        var valid = StandardWebhookSigner.Verify(otherSecret, MessageId, timestamp.ToString(), Payload, signature, Now, Tolerance);

        valid.Should().BeFalse();
    }

    [Fact]
    public void Verify_TimestampOutsideTolerance_ReturnsFalse()
    {
        var secret = StandardWebhookSigner.GenerateSecret();
        var staleTimestamp = Now.AddMinutes(-10).ToUnixTimeSeconds();
        var signature = StandardWebhookSigner.Sign(secret, MessageId, staleTimestamp, Payload);

        var valid = StandardWebhookSigner.Verify(secret, MessageId, staleTimestamp.ToString(), Payload, signature, Now, Tolerance);

        valid.Should().BeFalse("replays outside the tolerance window must be rejected");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("whsec_")]
    [InlineData("whsec_not-base64!")]
    [InlineData("whsec_AAAAAAAAAAAAAAAA")] // 12 bytes: below the 24-byte minimum
    // a base64 hash without the prefix, like the values stored before per-endpoint secrets
    [InlineData("q5mXH0tZ0yH6c0J1m3vW2ZrVnZ0bQ2cR3nH8rL0pXxY=")]
    public void IsValidSecret_NotAStandardWebhooksSecret_ReturnsFalse(string? secret)
    {
        StandardWebhookSigner.IsValidSecret(secret).Should().BeFalse();
    }

    [Fact]
    public void Sign_SecretWithoutPrefix_Throws()
    {
        // signing with a legacy hash would send signatures no receiver can verify, so it must fail loudly
        var act = () => StandardWebhookSigner.Sign("q5mXH0tZ0yH6c0J1m3vW2ZrVnZ0bQ2cR3nH8rL0pXxY=", MessageId, 1, Payload);

        act.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void Verify_HeaderWithSeveralSignatures_AcceptsWhenOneMatches()
    {
        // during secret rotation the header carries one signature per active secret
        var secret = StandardWebhookSigner.GenerateSecret();
        var timestamp = Now.ToUnixTimeSeconds();
        var signature = StandardWebhookSigner.Sign(secret, MessageId, timestamp, Payload);
        var header = "v1,AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA= " + signature;

        var valid = StandardWebhookSigner.Verify(secret, MessageId, timestamp.ToString(), Payload, header, Now, Tolerance);

        valid.Should().BeTrue();
    }
}
