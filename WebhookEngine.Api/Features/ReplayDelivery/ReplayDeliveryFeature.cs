using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WebhookEngine.Core.Abstractions;

namespace WebhookEngine.Api.Features.ReplayDelivery;

public static class ReplayDeliveryFeature
{
    public static void MapEndpoint(IEndpointRouteBuilder app)
    {
        // only dead-lettered deliveries can be replayed; a replay starts a fresh retry cycle
        app.MapPost("/api/deliveries/{deliveryId:guid}/replay", async (Guid deliveryId, IWebhookClient client, CancellationToken ct) =>
        {
            var result = await client.ReplayDeliveryAsync(deliveryId, ct);

            return result switch
            {
                ReplayResult.Replayed => Results.Accepted(),
                ReplayResult.NotFound => Results.NotFound(),
                _ => Results.Conflict("delivery is not dead-lettered")
            };
        })
        .WithTags("Deliveries");
    }
}
