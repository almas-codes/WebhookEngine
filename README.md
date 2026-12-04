# WebhookEngine

A .NET 10 webhook delivery service. It accepts events over HTTP, stores them in PostgreSQL, and delivers them with a background worker. Each delivery is signed with a per-endpoint secret using the [Standard Webhooks](https://www.standardwebhooks.com) scheme. Failed deliveries are retried with exponential backoff and jitter, endpoints that keep failing are cut off by a circuit breaker, and exhausted deliveries are dead-lettered and can be replayed.

The goal is durable, retryable delivery rather than a fire-and-forget `HttpClient.PostAsync`.

## What it does

- **Idempotent sends.** The `idempotencyKey` identifies an event per tenant. A repeat returns the original event id with `duplicate: true` and fans nothing out again. The event and its deliveries are written in one transaction.
- **Retries with backoff and jitter.** A failed attempt is retried after a random delay in `[cap/2, cap]`, where `cap = BaseDelay × 2^(attempt−1)` capped at `MaxDelay`. Attempt limit and timings are configurable.
- **Per-endpoint circuit breaker.** After `CircuitFailureThreshold` consecutive failures, deliveries to that endpoint pause for `CircuitCooldown`. Then one trial call goes through (half-open). A success closes the circuit, and a failure reopens it. Other endpoints are not affected. State is in-process, per worker.
- **Dead-letter and replay.** After `MaxAttempts` (default 8) a delivery is dead-lettered with its reason recorded. `POST /api/deliveries/{id}/replay` resets it and starts a new retry cycle.
- **Signed payloads.** Each request carries `webhook-id`, `webhook-timestamp`, and `webhook-signature` (`v1,` + base64 HMAC-SHA256 of `{id}.{timestamp}.{body}`), keyed with the endpoint's own `whsec_…` secret. The receiver checks the timestamp to reject replays.

## Architecture

```
WebhookEngine.Domain          entities and state transitions (no dependencies)
WebhookEngine.Core            fan-out, idempotency, replay, retry policy, circuit breaker, signing
WebhookEngine.Infrastructure  EF Core + PostgreSQL, repositories, migrations
WebhookEngine.Api             Minimal API, one vertical slice per feature
WebhookEngine.Worker          BackgroundService that delivers pending deliveries
```

## Getting started

Needs .NET 10 and PostgreSQL on `localhost:5432` (user `postgres`, password `admin`, database `webhook_engine`). `docker-compose up -d` starts one; I have not verified that file on a machine with Docker.

```bash
dotnet run --project WebhookEngine.Api      # runs migrations on startup
dotnet run --project WebhookEngine.Worker   # run alongside the API
dotnet test WebhookEngine.slnx              # needs Postgres; drops test_webhook_engine
```

Swagger UI is at `/swagger` in Development.

### 1. Registering an endpoint

```bash
POST /api/endpoints
{
  "tenantId": "c0a80121-0000-0000-0000-000000000000",
  "url": "https://example.com/webhooks",
  "subscribedEvents": ["invoice.*"]
}
```

The response is `{ "id": "…", "secret": "whsec_…" }`. The secret is returned once. Give it to the receiver so it can verify signatures.

### 2. Sending an event

```bash
POST /api/webhooks/send
{
  "tenantId": "c0a80121-0000-0000-0000-000000000000",
  "eventType": "invoice.created",
  "payloadJson": "{\"invoice_id\": 1001, \"amount\": 250.00}",
  "idempotencyKey": "evt_998877"
}
```

Returns `202` with `{ "eventId": "…", "duplicate": false }`. Sending the same `idempotencyKey` again returns `duplicate: true` with the same `eventId`.

### 3. Replaying a dead-lettered delivery

```bash
POST /api/deliveries/{deliveryId}/replay
```

Returns `202` when replayed, `404` for an unknown id, and `409` if the delivery is not dead-lettered.

### Verifying a signature

Receivers recompute the signature with `StandardWebhookSigner.Verify`, using the raw request body and the secret from step 1. The helper is in `WebhookEngine.Core`, and any Standard Webhooks library works as well.

```csharp
using WebhookEngine.Core.Signing;

var valid = StandardWebhookSigner.Verify(
    secret: "whsec_…",                                  // from POST /api/endpoints
    messageId: request.Headers["webhook-id"]!,
    timestampHeader: request.Headers["webhook-timestamp"]!,
    payload: rawBody,                                   // the exact request body, not re-serialised
    signatureHeader: request.Headers["webhook-signature"]!,
    now: DateTimeOffset.UtcNow,
    tolerance: TimeSpan.FromMinutes(5));

if (!valid) return Results.Unauthorized();
```

## Configuration

`WebhookEngine.Worker/appsettings.json`:

```json
"Delivery": {
  "MaxAttempts": 8,
  "BaseDelay": "00:00:02",
  "MaxDelay": "01:00:00",
  "CircuitFailureThreshold": 5,
  "CircuitCooldown": "00:01:00"
}
```

## Known limitations

These are not implemented yet:

- **Multiple workers.** Deliveries have no row locking, so two worker instances can send the same delivery. Run one worker for now.
- **Circuit state is per process.** Each worker has its own breakers.
- **Secrets are plaintext in the database.** Signing needs the key, so the secret is stored as-is. Encryption at rest is planned.
- **Endpoints created before the signing-secret migration** must be registered again, because their stored value was a hash.
- **No API authentication.** The caller supplies `tenantId`. Authentication is planned.
- **Observability** is `ILogger` output only. Structured JSON and OpenTelemetry are planned.
- **Worker HTTP path** (headers, real HTTP failures, dead-lettering from a live endpoint) is not covered by automated tests. The retry, circuit breaker, signing and replay logic is.
- **Header change.** Older `X-Webhook-Signature` and `X-Webhook-Timestamp` headers were replaced by the Standard Webhooks headers. Receivers must update their verification.

## Project layout for new features

Features are vertical slices. To add an endpoint such as `GetDeliveryHistory`:

1. Create `WebhookEngine.Api/Features/GetDeliveryHistory/GetDeliveryHistoryFeature.cs` with a `MapEndpoint()` method.
2. Call `GetDeliveryHistoryFeature.MapEndpoint(app);` in `Program.cs`.
3. Put the logic behind `IWebhookClient` in Core, and the data access behind `IWebhookRepository`.
