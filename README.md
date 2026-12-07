# WebhookEngine: reliable webhook delivery for .NET

WebhookEngine is an open-source .NET 10 webhook delivery service: it stores events in PostgreSQL, delivers them with a background worker signed per [Standard Webhooks](https://www.standardwebhooks.com), retries failures with exponential backoff and jitter, trips a per-endpoint circuit breaker, and dead-letters deliveries that can be replayed.

No build or license badge yet: the repository has no CI workflow and no LICENSE file.

## Features

- **Signed deliveries** using Standard Webhooks headers (`webhook-id`, `webhook-timestamp`, `webhook-signature`: `v1,` + base64 HMAC-SHA256). Each endpoint has its own `whsec_…` secret.
- **Secrets encrypted at rest** with AES-256-GCM. The key comes from configuration, never from the database, and only `enc:v1:…` ciphertext is stored.
- **SSRF protection.** Endpoint URLs must be `https` and must not point to loopback, private, link-local or cloud-metadata addresses. The worker re-checks every resolved IP address when it connects, so a host name that resolves to an internal address is refused too. Redirects are not followed.
- **Input validation.** Bad URLs, missing fields, non-JSON payloads and over-long keys get a `400` with the field name, not a `500` from the database.
- **Signature verification** helper, `StandardWebhookSigner.Verify`, with a replay window on the timestamp.
- **Retries with exponential backoff and equal jitter.** The delay is random in `[cap/2, cap]`, where `cap = BaseDelay × 2^(attempt−1)`, limited by `MaxDelay`.
- **Per-endpoint circuit breaker.** After `CircuitFailureThreshold` consecutive failures, calls to that endpoint pause for `CircuitCooldown`, then one trial call goes through. Other endpoints keep sending.
- **Dead-letter queue and replay.** Deliveries that exhaust `MaxAttempts` are dead-lettered with the last error. `POST /api/deliveries/{id}/replay` restarts them.
- **Idempotent event ingestion.** A repeated `idempotencyKey` for a tenant returns the original event id with `duplicate: true`. It does not fan out again.
- **Atomic fan-out.** The event and one delivery per matching endpoint are saved in a single transaction.
- **Attempt log.** Every try is stored as a `DeliveryAttempt` with HTTP status, duration and error.
- **EF Core migrations** applied on startup for both the API and the worker.

Not yet: authentication, multiple worker instances. See [Roadmap](#roadmap).

## Why WebhookEngine

Most webhook examples call `HttpClient.PostAsync` once and move on. A receiver that is down or slow then loses the event. WebhookEngine keeps each delivery as a row in PostgreSQL, so a restart does not drop it, and it records every attempt. It also stops hammering a dead endpoint while other endpoints continue to receive events.

It is a small, readable reference implementation. Use it to learn the delivery semantics, or as a starting point. It is not a hosted service.

## Why it's the right choice

- **Each endpoint has its own signing secret.** Deliveries carry Standard Webhooks headers, so any Standard Webhooks library can verify them. A leaked secret affects one endpoint, not the whole tenant.
- **Secrets are encrypted at rest with AES-256-GCM.** The key comes from configuration, not the database. A database dump alone does not reveal signing secrets.
- **Outbound calls are checked twice against SSRF.** Registration rejects internal addresses, and the worker re-checks the resolved IP at connect time and does not follow redirects. A public hostname that points at an internal address is refused.
- **Repeated sends are ignored.** A unique index on `(TenantId, IdempotencyKey)` means a producer can retry a send safely. The repeat returns the original event id and creates no new deliveries.
- **Failed deliveries can be replayed.** Deliveries that exhaust `MaxAttempts` are dead-lettered with the last error. `POST /api/deliveries/{id}/replay` restarts them, and every attempt stays in the attempt log.

## How it compares

| Option | What it is | Pick it instead when |
|---|---|---|
| **Svix** | A webhook sending service with a hosted offering and a customer-facing portal. | You want a hosted service with a dashboard and do not want to run a worker. |
| **Hookdeck** | A hosted event gateway that queues, retries and shows webhooks in a dashboard. It is strongest for receiving webhooks from third parties. | You need inbound buffering and a managed dashboard, or you want retries without running your own worker. |
| **Homemade `HttpClient` loop** | A `PostAsync` call, often with a `for` loop or a timer. | Sends are best-effort, there are only a few receivers, or you are prototyping. Nothing is stored, so a crash loses the event. |
| **Queue with a worker** (Azure Service Bus, RabbitMQ) | A message broker plus your own consumer that calls receivers. | You already run a broker and need several competing consumers. You would then write the signing, SSRF guard and retry logic yourself. |

This project is the wrong choice when:

- You need a hosted service or a web dashboard for your customers. There is no UI.
- You need more than one worker in production. Deliveries have no row locking yet.
- You need API authentication or tenant authorization. There is none yet, and `TenantId` comes from the caller.
- You need exactly-once delivery. Delivery is at-least-once.

## Key facts

| Item | Value |
|---|---|
| .NET version | 10 (`net10.0`) |
| Tests | 84 passing (`dotnet test WebhookEngine.slnx`, against local PostgreSQL) |
| License | MIT |
| Storage | PostgreSQL (EF Core with Npgsql; payloads stored as `jsonb`) |
| Signing standard | [Standard Webhooks](https://www.standardwebhooks.com) (HMAC-SHA256, `v1,` signatures) |

## Who it is for

- **Developers learning webhook delivery.** The retry, circuit breaker and dead-letter code is short enough to read in one sitting.
- **Teams building an internal or early-stage webhook sender.** You get a working base you can change, instead of starting from a bare `HttpClient` call.
- **.NET developers who need Standard Webhooks signing or SSRF-safe outbound HTTP.** Treat it as a reference. Add authentication and a second worker design before running it in production.

## Quick start

Requirements: .NET 10 SDK and PostgreSQL on `localhost:5432` (user `postgres`, password `admin`, database `webhook_engine`). I verified with PostgreSQL 17.2. `docker-compose up -d` should start a matching database, but I have not verified that file.

```bash
dotnet build WebhookEngine.slnx
dotnet run --project WebhookEngine.Api      # http://localhost:5066, Swagger at /swagger in Development
dotnet run --project WebhookEngine.Worker   # in a second terminal
dotnet test WebhookEngine.slnx              # drops and recreates test_webhook_engine
```

In Development, both apps use a development-only encryption key from `appsettings.Development.json` and allow `http://localhost` receivers. Anywhere else, set a real key first (see [Configuration](#configuration)).

Register an endpoint. The response contains the secret, which is shown once:

```bash
curl -X POST http://localhost:5066/api/endpoints \
  -H "Content-Type: application/json" \
  -d '{"tenantId":"c0a80121-0000-0000-0000-000000000000","url":"https://example.com/webhooks","subscribedEvents":["invoice.*"]}'
# {"id":"…","secret":"whsec_…"}
```

Send an event. Sending the same `idempotencyKey` again is safe:

```bash
curl -X POST http://localhost:5066/api/webhooks/send \
  -H "Content-Type: application/json" \
  -d '{"tenantId":"c0a80121-0000-0000-0000-000000000000","eventType":"invoice.created","payloadJson":"{\"amount\":250}","idempotencyKey":"evt_998877"}'
# {"eventId":"…","duplicate":false}
```

Replay a dead-lettered delivery (`202` replayed, `404` unknown, `409` not dead-lettered):

```bash
curl -X POST http://localhost:5066/api/deliveries/{deliveryId}/replay
```

## Architecture

```
 producer ──POST /api/webhooks/send──▶ API ──▶ PostgreSQL: WebhookEvents + Deliveries (one transaction)
                                                    │
 worker ◀──poll Pending deliveries (every 2 s)──────┘
   │
   ├─ circuit breaker open?  ──yes──▶ reschedule at the circuit's retry time (no attempt spent)
   │
   ├─ POST signed payload ──▶ receiver endpoint
   │      2xx ─────────────▶ Delivered
   │      failure ─────────▶ retry after jittered backoff
   │                        └─ attempts ≥ MaxAttempts ─▶ DeadLettered ◀── POST /api/deliveries/{id}/replay
   └─ every attempt is written to DeliveryAttempts
```

Projects: `Domain` (entities, no dependencies), `Core` (fan-out, retry policy, circuit breaker, signing), `Infrastructure` (EF Core, PostgreSQL), `Api` (Minimal API, one folder per feature), `Worker` (background delivery loop). Details are in [AGENTS.md](AGENTS.md).

## Signature verification example

Each delivery carries three headers. Recompute the signature from the raw body and the endpoint secret:

```csharp
using WebhookEngine.Core.Signing;

bool valid = StandardWebhookSigner.Verify(
    secret: "whsec_…",                // from POST /api/endpoints
    messageId: webhookId,             // header: webhook-id
    timestampHeader: webhookTimestamp, // header: webhook-timestamp
    payload: rawBody,                 // the exact bytes received, not re-serialised JSON
    signatureHeader: webhookSignature, // header: webhook-signature
    now: DateTimeOffset.UtcNow,
    tolerance: TimeSpan.FromMinutes(5));
```

Reject the request when `valid` is `false`. Any Standard Webhooks library can verify the same headers.

## Configuration

Set in `WebhookEngine.Worker/appsettings.json` under `Delivery`, or with environment variables such as `Delivery__MaxAttempts`:

| Setting | Default | Meaning |
|---|---|---|
| `MaxAttempts` | `8` | Attempts before a delivery is dead-lettered |
| `BaseDelay` | `00:00:02` | Backoff base: the retry cap is `BaseDelay × 2^(attempt−1)` |
| `MaxDelay` | `01:00:00` | Upper limit on the retry cap |
| `CircuitFailureThreshold` | `5` | Consecutive failures that open an endpoint's circuit |
| `CircuitCooldown` | `00:01:00` | How long an open circuit waits before a trial call |

The worker's HTTP client times out each attempt after 30 seconds.

Security settings, for both the API and the worker:

| Setting | Default | Meaning |
|---|---|---|
| `SecretProtection:Key` | none, required | Base64 of 32 random bytes (`openssl rand -base64 32`). Encrypts endpoint secrets. Use the same key in the API and the worker, and set it as the `SecretProtection__Key` environment variable outside Development. Startup fails without it. |
| `EndpointUrls:AllowHttp` | `false` | Accept plain `http` receiver URLs. Development only. |
| `EndpointUrls:AllowPrivateNetworks` | `false` | Accept loopback and private-network receivers. Development only. |

A delivery whose endpoint has an unusable secret or a disallowed URL is dead-lettered at once, with the reason. It does not spend attempts or count against the receiver's circuit.

## FAQ

**How do I retry webhooks in .NET?**
Persist each delivery and let a background worker retry it. WebhookEngine's worker retries with jittered exponential backoff, up to `MaxAttempts`, then dead-letters. See [Configuration](#configuration).

**How do I verify webhook signatures with Standard Webhooks?**
Check the `webhook-signature` header with the endpoint's `whsec_` secret over `{webhook-id}.{webhook-timestamp}.{raw body}`, and reject timestamps outside a tolerance window. See [Signature verification example](#signature-verification-example).

**Does WebhookEngine guarantee exactly-once delivery?**
No. Delivery is at-least-once: a receiver can get the same event more than once after a timeout or a replay. Deduplicate on `webhook-id`, which stays the same across retries of one delivery.

**What happens when an endpoint keeps failing?**
After `CircuitFailureThreshold` consecutive failures its circuit opens for `CircuitCooldown`, and its deliveries wait. Other endpoints keep receiving. After `MaxAttempts` the delivery is dead-lettered.

**How do I replay failed webhooks?**
Call `POST /api/deliveries/{id}/replay` for a dead-lettered delivery. It restarts with a fresh retry count. Earlier attempts stay in the attempt log.

**How are duplicate webhook events ignored?**
The `idempotencyKey` is unique per tenant. A repeat returns the original `eventId` with `duplicate: true` and creates no new deliveries. In a local run, two sends of the same key created one event and one delivery per matching endpoint.

**Can I run several workers?**
Not safely yet. Deliveries have no row locking, so two workers can send the same delivery. Run one worker. Circuit state is also per process.

**Where are endpoint secrets stored?**
Encrypted in the `Endpoints` table with AES-256-GCM, as `enc:v1:` plus base64 of nonce, ciphertext and tag. The key lives in configuration, so a database dump alone does not reveal secrets. Rows written before encryption existed are re-encrypted at startup.

**Can a caller make the worker call internal services (SSRF)?**
Not by default. Registration rejects non-`https` URLs and loopback, private, link-local and metadata addresses. The worker resolves the host itself and connects only to public addresses, so DNS tricks are refused at connect time too. It does not follow redirects.

## Roadmap

Planned, not built:

- Row locking or leases so several workers can share the queue safely.
- Rotation of the secret encryption key, and per-endpoint signing-secret rotation.
- API authentication and tenant authorization.
- Structured JSON logs and OpenTelemetry metrics.
- Automated tests for the worker's HTTP path.
- Endpoint and dead-letter listing APIs.
- CI workflow, and a LICENSE file.

## License

No license file has been added yet, so the project has no open-source license. Ask the maintainer before reusing the code.
