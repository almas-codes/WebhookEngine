using FluentAssertions;
using WebhookEngine.Core.Delivery;
using WebhookEngine.Core.Resilience;

namespace WebhookEngine.IntegrationTests.Unit;

public class EndpointCircuitBreakerTests
{
    private static readonly DateTimeOffset Start = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(1);

    private static EndpointCircuitBreaker CreateBreaker() => new(new DeliveryOptions
    {
        CircuitFailureThreshold = 3,
        CircuitCooldown = Cooldown
    });

    [Fact]
    public void TryAcquire_BelowFailureThreshold_AllowsCalls()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();

        breaker.RecordFailure(endpointId, Start);
        breaker.RecordFailure(endpointId, Start);

        breaker.TryAcquire(endpointId, Start, out _).Should().BeTrue();
    }

    [Fact]
    public void TryAcquire_ThresholdReached_BlocksUntilCooldownEnds()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();
        TripCircuit(breaker, endpointId);

        var allowed = breaker.TryAcquire(endpointId, Start.AddSeconds(10), out var retryAt);

        allowed.Should().BeFalse();
        retryAt.Should().Be(Start.Add(Cooldown));
    }

    [Fact]
    public void TryAcquire_AfterCooldown_AllowsOnlyOneTrialCall()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();
        TripCircuit(breaker, endpointId);
        var afterCooldown = Start.Add(Cooldown);

        breaker.TryAcquire(endpointId, afterCooldown, out _).Should().BeTrue("the half-open trial is allowed");
        breaker.TryAcquire(endpointId, afterCooldown, out _).Should().BeFalse("only one trial may be in flight");
    }

    [Fact]
    public void TryAcquire_TrialNeverReportsBack_AllowsNewTrialAfterCooldown()
    {
        // a trial whose outcome is never recorded (for example the worker crashed) must not block the endpoint forever
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();
        TripCircuit(breaker, endpointId);
        var trialTime = Start.Add(Cooldown);
        breaker.TryAcquire(endpointId, trialTime, out _).Should().BeTrue();

        breaker.TryAcquire(endpointId, trialTime.AddSeconds(30), out var retryAt).Should().BeFalse("the trial still holds its lease");
        retryAt.Should().Be(trialTime.Add(Cooldown));

        breaker.TryAcquire(endpointId, trialTime.Add(Cooldown), out _).Should().BeTrue("the abandoned trial's lease has expired");
    }

    [Fact]
    public void RecordFailure_TrialFails_ReopensCircuit()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();
        TripCircuit(breaker, endpointId);
        var trialTime = Start.Add(Cooldown);
        breaker.TryAcquire(endpointId, trialTime, out _);

        breaker.RecordFailure(endpointId, trialTime);

        breaker.TryAcquire(endpointId, trialTime.AddSeconds(10), out var retryAt).Should().BeFalse();
        retryAt.Should().Be(trialTime.Add(Cooldown));
    }

    [Fact]
    public void RecordSuccess_TrialSucceeds_ClosesCircuit()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();
        TripCircuit(breaker, endpointId);
        var trialTime = Start.Add(Cooldown);
        breaker.TryAcquire(endpointId, trialTime, out _);

        breaker.RecordSuccess(endpointId);

        breaker.TryAcquire(endpointId, trialTime, out _).Should().BeTrue();
        breaker.TryAcquire(endpointId, trialTime, out _).Should().BeTrue("a closed circuit lets every call through");
    }

    [Fact]
    public void RecordSuccess_BetweenFailures_ResetsConsecutiveFailureCount()
    {
        var breaker = CreateBreaker();
        var endpointId = Guid.NewGuid();

        breaker.RecordFailure(endpointId, Start);
        breaker.RecordFailure(endpointId, Start);
        breaker.RecordSuccess(endpointId);
        breaker.RecordFailure(endpointId, Start);
        breaker.RecordFailure(endpointId, Start);

        breaker.TryAcquire(endpointId, Start, out _).Should().BeTrue("failures were not consecutive");
    }

    [Fact]
    public void RecordFailure_OtherEndpoint_DoesNotAffectCircuitOfHealthyEndpoint()
    {
        var breaker = CreateBreaker();
        var failingEndpoint = Guid.NewGuid();
        var healthyEndpoint = Guid.NewGuid();
        TripCircuit(breaker, failingEndpoint);

        breaker.TryAcquire(healthyEndpoint, Start, out _).Should().BeTrue();
    }

    private static void TripCircuit(EndpointCircuitBreaker breaker, Guid endpointId)
    {
        for (var i = 0; i < 3; i++)
        {
            breaker.RecordFailure(endpointId, Start);
        }
    }
}
