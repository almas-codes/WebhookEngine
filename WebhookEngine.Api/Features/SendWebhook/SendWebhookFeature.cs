using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using WebhookEngine.Core.Abstractions;
using WebhookEngine.Domain;

namespace WebhookEngine.Api.Features.SendWebhook;

public record SendWebhookRequest(Guid TenantId, string EventType, string PayloadJson, string IdempotencyKey);

public static class SendWebhookFeature
{
    // column limits from WebhookEventRecordConfiguration
    private const int MaxEventTypeLength = 200;
    private const int MaxIdempotencyKeyLength = 100;

    public static void MapEndpoint(IEndpointRouteBuilder app)
    {
        app.MapPost("/api/webhooks/send", async (SendWebhookRequest request, IWebhookClient client, CancellationToken ct) =>
        {
            var errors = Validate(request);
            if (errors.Count > 0) return Results.ValidationProblem(errors);

            // construct the event record that will be pushed to the DB
            var webhookEvent = new WebhookEventRecord
            {
                TenantId = request.TenantId,
                Type = request.EventType,
                PayloadJson = request.PayloadJson,
                IdempotencyKey = request.IdempotencyKey
            };

            // delegates the routing and queueing to the core engine
            var result = await client.SendAsync(webhookEvent, ct);

            // always 202: delivery is async. a repeated idempotency key returns the original event id with duplicate = true
            return Results.Accepted(value: new { result.EventId, result.Duplicate });
        })
        .WithTags("Webhooks");
    }

    // bad input gets a 400 here instead of a 500 from the database
    private static Dictionary<string, string[]> Validate(SendWebhookRequest request)
    {
        var errors = new Dictionary<string, string[]>();

        if (request.TenantId == Guid.Empty)
            errors["tenantId"] = ["tenantId is required."];

        if (string.IsNullOrWhiteSpace(request.EventType) || request.EventType.Length > MaxEventTypeLength)
            errors["eventType"] = [$"eventType is required and must be at most {MaxEventTypeLength} characters."];

        if (string.IsNullOrWhiteSpace(request.IdempotencyKey) || request.IdempotencyKey.Length > MaxIdempotencyKeyLength)
            errors["idempotencyKey"] = [$"idempotencyKey is required and must be at most {MaxIdempotencyKeyLength} characters."];

        if (!IsJsonDocument(request.PayloadJson))
            errors["payloadJson"] = ["payloadJson must be a valid JSON document."];

        return errors;
    }

    private static bool IsJsonDocument(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return false;

        try
        {
            using var _ = JsonDocument.Parse(json);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
