using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using WebhookEngine.Core.Abstractions;
using WebhookEngine.Core.Security;
using WebhookEngine.Core.Signing;
using WebhookEngine.Domain;

namespace WebhookEngine.Api.Features.RegisterEndpoint;

public record RegisterEndpointRequest(Guid TenantId, string Url, List<string> SubscribedEvents);

public static class RegisterEndpointFeature
{
    public static void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/endpoints", async (
            RegisterEndpointRequest request,
            IWebhookClient client,
            IOptions<EndpointUrlOptions> urlOptions,
            CancellationToken ct) =>
        {
            var errors = Validate(request, urlOptions.Value);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            // each endpoint gets its own Standard Webhooks secret; it is stored encrypted because signing needs the key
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

    private static Dictionary<string, string[]> Validate(RegisterEndpointRequest request, EndpointUrlOptions urlOptions)
    {
        var errors = new Dictionary<string, string[]>();

        if (request.TenantId == Guid.Empty)
            errors["tenantId"] = ["tenantId is required."];

        if (!WebhookUrlPolicy.TryValidate(request.Url, urlOptions, out var urlError))
            errors["url"] = [urlError];

        if (request.SubscribedEvents is not { Count: > 0 } || request.SubscribedEvents.Any(string.IsNullOrWhiteSpace))
            errors["subscribedEvents"] = ["at least one non-empty event pattern is required."];

        return errors;
    }
}
