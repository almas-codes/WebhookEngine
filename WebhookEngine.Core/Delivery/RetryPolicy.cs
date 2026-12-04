namespace WebhookEngine.Core.Delivery;

public static class RetryPolicy
{
    // equal jitter: a random delay in [cap/2, cap], so retries spread out without ever being near zero
    public static TimeSpan ComputeDelay(int failedAttemptNumber, DeliveryOptions options, Random random)
    {
        var exponent = Math.Clamp(failedAttemptNumber - 1, 0, 30);
        var capMs = Math.Min(options.MaxDelay.TotalMilliseconds, options.BaseDelay.TotalMilliseconds * Math.Pow(2, exponent));
        var halfMs = capMs / 2;
        return TimeSpan.FromMilliseconds(halfMs + random.NextDouble() * halfMs);
    }
}
