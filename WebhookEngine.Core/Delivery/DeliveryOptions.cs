namespace WebhookEngine.Core.Delivery;

public sealed class DeliveryOptions
{
    public const string SectionName = "Delivery";

    // total attempts before a delivery is dead-lettered
    public int MaxAttempts { get; set; } = 8;

    // retry delay grows as BaseDelay * 2^(attempt-1), capped at MaxDelay
    public TimeSpan BaseDelay { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan MaxDelay { get; set; } = TimeSpan.FromHours(1);

    // consecutive failures that open an endpoint's circuit, and how long it stays open
    public int CircuitFailureThreshold { get; set; } = 5;
    public TimeSpan CircuitCooldown { get; set; } = TimeSpan.FromMinutes(1);
}
