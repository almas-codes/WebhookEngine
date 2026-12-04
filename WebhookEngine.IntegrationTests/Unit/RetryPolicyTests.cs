using FluentAssertions;
using WebhookEngine.Core.Delivery;

namespace WebhookEngine.IntegrationTests.Unit;

public class RetryPolicyTests
{
    private static readonly DeliveryOptions Options = new()
    {
        BaseDelay = TimeSpan.FromSeconds(2),
        MaxDelay = TimeSpan.FromMinutes(10)
    };

    [Fact]
    public void ComputeDelay_FirstFailure_ReturnsJitteredDelayWithinBaseDelay()
    {
        var delays = SampleDelays(failedAttempt: 1);

        delays.Should().OnlyContain(d => d >= TimeSpan.FromSeconds(1) && d <= TimeSpan.FromSeconds(2));
        delays.Distinct().Count().Should().BeGreaterThan(1, "jitter should spread the delays");
    }

    [Fact]
    public void ComputeDelay_ThirdFailure_GrowsExponentially()
    {
        // cap is 2s * 2^2 = 8s, so the jittered delay lands in [4s, 8s]
        var delays = SampleDelays(failedAttempt: 3);

        delays.Should().OnlyContain(d => d >= TimeSpan.FromSeconds(4) && d <= TimeSpan.FromSeconds(8));
    }

    [Fact]
    public void ComputeDelay_LateFailure_IsCappedAtMaxDelay()
    {
        var delays = SampleDelays(failedAttempt: 30);

        delays.Should().OnlyContain(d => d >= TimeSpan.FromMinutes(5) && d <= TimeSpan.FromMinutes(10));
    }

    private static List<TimeSpan> SampleDelays(int failedAttempt) =>
        Enumerable.Range(0, 200)
            .Select(seed => RetryPolicy.ComputeDelay(failedAttempt, Options, new Random(seed)))
            .ToList();
}
