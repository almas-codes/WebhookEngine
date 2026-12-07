namespace WebhookEngine.Core.Security;

public sealed class EndpointUrlOptions
{
    public const string SectionName = "EndpointUrls";

    // plain http receivers. keep false outside local development.
    public bool AllowHttp { get; set; }

    // loopback, private, link-local and other non-public addresses. keep false outside local development.
    public bool AllowPrivateNetworks { get; set; }
}
