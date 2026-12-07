using WebhookEngine.Core.Delivery;

namespace WebhookEngine.Core.Resilience;

// in-process, per-endpoint breaker. state is not shared between worker instances.
public sealed class EndpointCircuitBreaker
{
    private enum State { Closed, Open, HalfOpen }

    private sealed class Circuit
    {
        public State State { get; set; } = State.Closed;
        public int ConsecutiveFailures { get; set; }
        public DateTimeOffset OpenUntil { get; set; }
    }

    private readonly DeliveryOptions _options;
    private readonly Dictionary<Guid, Circuit> _circuits = new();
    private readonly object _gate = new();

    public EndpointCircuitBreaker(DeliveryOptions options)
    {
        _options = options;
    }

    // false means the endpoint is cooling down; retryAt is when a call may be tried again
    public bool TryAcquire(Guid endpointId, DateTimeOffset now, out DateTimeOffset retryAt)
    {
        lock (_gate)
        {
            var circuit = GetCircuit(endpointId);
            switch (circuit.State)
            {
                case State.Closed:
                    retryAt = default;
                    return true;

                case State.Open when now >= circuit.OpenUntil:
                    // cool-down over: let exactly one trial call through.
                    // the trial holds a lease; if its outcome is never recorded, another trial is allowed when it ends
                    circuit.State = State.HalfOpen;
                    circuit.OpenUntil = now + _options.CircuitCooldown;
                    retryAt = default;
                    return true;

                case State.Open:
                    retryAt = circuit.OpenUntil;
                    return false;

                case State.HalfOpen when now >= circuit.OpenUntil:
                    // the previous trial never reported back (for example it crashed); grant a new one
                    circuit.OpenUntil = now + _options.CircuitCooldown;
                    retryAt = default;
                    return true;

                default:
                    // a trial is already in flight
                    retryAt = circuit.OpenUntil;
                    return false;
            }
        }
    }

    public void RecordSuccess(Guid endpointId)
    {
        lock (_gate)
        {
            var circuit = GetCircuit(endpointId);
            circuit.State = State.Closed;
            circuit.ConsecutiveFailures = 0;
        }
    }

    public void RecordFailure(Guid endpointId, DateTimeOffset now)
    {
        lock (_gate)
        {
            var circuit = GetCircuit(endpointId);
            circuit.ConsecutiveFailures++;

            // a failed trial re-opens at once; otherwise open when the threshold is reached
            if (circuit.State == State.HalfOpen || circuit.ConsecutiveFailures >= _options.CircuitFailureThreshold)
            {
                circuit.State = State.Open;
                circuit.OpenUntil = now + _options.CircuitCooldown;
            }
        }
    }

    private Circuit GetCircuit(Guid endpointId)
    {
        if (!_circuits.TryGetValue(endpointId, out var circuit))
        {
            circuit = new Circuit();
            _circuits[endpointId] = circuit;
        }
        return circuit;
    }
}
