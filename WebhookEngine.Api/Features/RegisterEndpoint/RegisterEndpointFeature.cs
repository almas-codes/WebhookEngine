using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WebhookEngine.Core.Abstractions;
using WebhookEngine.Core.Signing;
using WebhookEngine.Domain;

namespace WebhookEngine.Api.Features.RegisterEndpoint;

public record RegisterEndpointRequest(Guid TenantId, string Url, List<string> SubscribedEvents);

public static class RegisterEndpointFeature
{
    public static void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/endpoints", async (RegisterEndpointRequest request, IWebhookClient client, CancellationToken ct) =>
        {
            // each endpoint gets its own Standard Webhooks secret; it is stored because signing needs the key
            var secret = StandardWebhookSigner.GenerateSecret();

            var endpoint = new WebhookEngine.Domain.Endpoint
            {
                TenantId = request.TenantId,
                Url = request.Url,
                SigningSecret = secret,
                SubscribedEventPatterns = request.SubscribedEvents
            };

            await client.RegisterEndpointAsync(endpoint, ct);

            // the secret is returned once, here; the receiver needs it to verify signatures
            return Results.Ok(new { endpoint.Id, Secret = secret });
        })
        .WithTags("Endpoints");
    }
}
