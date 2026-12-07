using System.Net;
using FluentAssertions;
using WebhookEngine.Core.Security;

namespace WebhookEngine.IntegrationTests.Unit;

public class WebhookUrlPolicyTests
{
    private static readonly EndpointUrlOptions Strict = new();
    private static readonly EndpointUrlOptions Development = new() { AllowHttp = true, AllowPrivateNetworks = true };

    [Theory]
    [InlineData("https://example.com/hooks")]
    [InlineData("https://hooks.example.com:8443/in?source=engine")]
    [InlineData("https://93.184.216.34/hook")]
    public void TryValidate_PublicHttpsUrl_IsAllowed(string url)
    {
        WebhookUrlPolicy.TryValidate(url, Strict, out _).Should().BeTrue();
    }

    [Theory]
    [InlineData("http://example.com/hook")]          // plain http
    [InlineData("ftp://example.com/hook")]           // other scheme
    [InlineData("/relative/hook")]                   // not absolute
    [InlineData("")]
    [InlineData("https://user:pass@example.com/")]   // credentials in the url
    [InlineData("https://localhost/hook")]
    [InlineData("https://api.localhost/hook")]
    [InlineData("https://127.0.0.1/hook")]
    [InlineData("https://10.1.2.3/hook")]
    [InlineData("https://172.16.0.1/hook")]
    [InlineData("https://192.168.1.10/hook")]
    [InlineData("https://169.254.169.254/latest/meta-data")] // cloud metadata service
    [InlineData("https://100.64.0.1/hook")]
    [InlineData("https://0.0.0.0/hook")]
    [InlineData("https://[::1]/hook")]
    [InlineData("https://[fd00::1]/hook")]
    [InlineData("https://[fe80::1]/hook")]
    [InlineData("https://[::ffff:10.0.0.1]/hook")]   // ipv4-mapped private address
    public void TryValidate_UnsafeUrl_IsRejectedWithReason(string url)
    {
        WebhookUrlPolicy.TryValidate(url, Strict, out var error).Should().BeFalse();
        error.Should().NotBeNullOrEmpty();
    }

    [Theory]
    [InlineData("http://localhost:5099/hook")]
    [InlineData("http://192.168.1.10/hook")]
    public void TryValidate_LocalReceiverInDevelopment_IsAllowed(string url)
    {
        WebhookUrlPolicy.TryValidate(url, Development, out _).Should().BeTrue();
    }

    [Fact]
    public void TryValidate_UrlLongerThanColumn_IsRejected()
    {
        var url = "https://example.com/" + new string('a', WebhookUrlPolicy.MaxUrlLength);

        WebhookUrlPolicy.TryValidate(url, Strict, out _).Should().BeFalse();
    }

    [Theory]
    [InlineData("8.8.8.8", true)]
    [InlineData("2606:4700:4700::1111", true)]
    [InlineData("127.0.0.1", false)]
    [InlineData("10.0.0.5", false)]
    [InlineData("169.254.169.254", false)]
    [InlineData("224.0.0.1", false)]
    [InlineData("::1", false)]
    [InlineData("fc00::1", false)]
    [InlineData("::ffff:192.168.0.1", false)]
    public void IsPublic_ClassifiesAddresses(string address, bool expected)
    {
        WebhookUrlPolicy.IsPublic(IPAddress.Parse(address)).Should().Be(expected);
    }
}
