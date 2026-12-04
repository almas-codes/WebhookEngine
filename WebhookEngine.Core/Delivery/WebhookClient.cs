using WebhookEngine.Core.Abstractions;
using WebhookEngine.Domain;

namespace WebhookEngine.Core.Delivery;

public class WebhookClient : IWebhookClient
{
    private readonly IWebhookRepository _repository;

    public WebhookClient(IWebhookRepository repository)
    {
        _repository = repository;
    }

    public async Task RegisterEndpointAsync(Endpoint endpoint, CancellationToken cancellationToken = default)
    {
        await _repository.AddEndpointAsync(endpoint, cancellationToken);
    }

    public async Task<SendResult> SendAsync(WebhookEventRecord webhookEvent, CancellationToken cancellationToken = default)
    {
        // the client-supplied idempotency key identifies the event; a repeat is acknowledged, not fanned out again
        var existing = await _repository.FindEventByIdempotencyKeyAsync(webhookEvent.TenantId, webhookEvent.IdempotencyKey, cancellationToken);
        if (existing != null) return new SendResult(existing.Id, Duplicate: true);

        // find all active endpoints that actually want to hear about this event
        var endpoints = await _repository.GetEndpointsForEventAsync(webhookEvent.TenantId, webhookEvent.Type, cancellationToken);

        var deliveries = endpoints.Select(endpoint => new WebhookEngine.Domain.Delivery
        {
            EventId = webhookEvent.Id,
            EndpointId = endpoint.Id,
            Status = DeliveryStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow
        }).ToList();

        // event and deliveries commit together, so a crash never leaves an event without its fan-out
        var accepted = await _repository.TryAddEventWithDeliveriesAsync(webhookEvent, deliveries, cancellationToken);
        if (accepted) return new SendResult(webhookEvent.Id, Duplicate: false);

        // lost a race with a concurrent request that used the same key
        var winner = await _repository.FindEventByIdempotencyKeyAsync(webhookEvent.TenantId, webhookEvent.IdempotencyKey, cancellationToken)
            ?? throw new InvalidOperationException("duplicate idempotency key reported but no event found.");
        return new SendResult(winner.Id, Duplicate: true);
    }

    public async Task<ReplayResult> ReplayDeliveryAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        var delivery = await _repository.GetDeliveryAsync(deliveryId, cancellationToken);
        if (delivery == null) return ReplayResult.NotFound;
        if (delivery.Status != DeliveryStatus.DeadLettered) return ReplayResult.NotDeadLettered;

        var now = DateTimeOffset.UtcNow;
        delivery.Replay(now);

        var entry = await _repository.GetOpenDeadLetterAsync(deliveryId, cancellationToken);
        entry?.MarkReplayed(now);

        await _repository.SaveChangesAsync(cancellationToken);
        return ReplayResult.Replayed;
    }
}
