using WebhookEngine.Domain;

namespace WebhookEngine.Core.Abstractions;

public interface IWebhookRepository
{
    Task<WebhookEventRecord?> FindEventByIdempotencyKeyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default);

    // returns false when another event with the same tenant + idempotency key was committed first
    Task<bool> TryAddEventWithDeliveriesAsync(WebhookEventRecord webhookEvent, IReadOnlyCollection<WebhookEngine.Domain.Delivery> deliveries, CancellationToken cancellationToken = default);

    Task AddEndpointAsync(Endpoint endpoint, CancellationToken cancellationToken = default);
    Task<List<Endpoint>> GetEndpointsForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default);
    Task<WebhookEngine.Domain.Delivery?> GetDeliveryAsync(Guid deliveryId, CancellationToken cancellationToken = default);
    Task<DeadLetterEntry?> GetOpenDeadLetterAsync(Guid deliveryId, CancellationToken cancellationToken = default);
    Task SaveChangesAsync(CancellationToken cancellationToken = default);
}
