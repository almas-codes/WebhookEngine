using WebhookEngine.Domain;

namespace WebhookEngine.Core.Abstractions;

public interface IWebhookClient
{
    Task<SendResult> SendAsync(WebhookEventRecord webhookEvent, CancellationToken cancellationToken = default);
    Task RegisterEndpointAsync(Endpoint endpoint, CancellationToken cancellationToken = default);
    Task<ReplayResult> ReplayDeliveryAsync(Guid deliveryId, CancellationToken cancellationToken = default);
}

// EventId is the id of the event already stored under this idempotency key when Duplicate is true.
public sealed record SendResult(Guid EventId, bool Duplicate);

public enum ReplayResult
{
    Replayed,
    NotFound,
    NotDeadLettered
}
