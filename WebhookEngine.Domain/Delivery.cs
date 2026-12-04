namespace WebhookEngine.Domain;

public enum DeliveryStatus
{
    Pending,
    Delivered,
    Failed,
    DeadLettered
}

public sealed class Delivery
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public Guid EventId { get; init; }
    public Guid EndpointId { get; init; }
    public DeliveryStatus Status { get; set; } = DeliveryStatus.Pending;
    public int AttemptCount { get; set; } = 0;
    public DateTimeOffset? NextAttemptAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DeliveredAt { get; set; }

    // state transitions live here so the worker and the replay path cannot drift apart
    public void MarkDelivered(DateTimeOffset now)
    {
        Status = DeliveryStatus.Delivered;
        DeliveredAt = now;
        NextAttemptAt = null;
    }

    public void ScheduleRetry(DateTimeOffset at)
    {
        Status = DeliveryStatus.Pending;
        NextAttemptAt = at;
    }

    public void DeadLetter()
    {
        Status = DeliveryStatus.DeadLettered;
        NextAttemptAt = null;
    }

    // a replay starts a fresh retry cycle; old attempts stay in DeliveryAttempts
    public void Replay(DateTimeOffset now)
    {
        Status = DeliveryStatus.Pending;
        AttemptCount = 0;
        NextAttemptAt = now;
    }
}
