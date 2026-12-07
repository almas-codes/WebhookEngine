# AGENTS.md

## Purpose
WebhookEngine is a .NET 10 webhook delivery service. A Minimal API accepts endpoint registrations and events, persists them to PostgreSQL, and fans each event out into one `Delivery` row per matching endpoint. A separate Worker process polls pending deliveries, POSTs the payload with a Standard Webhooks signature (HMAC-SHA256, per-endpoint secret), records each `DeliveryAttempt`, and retries with exponential backoff and jitter until success or dead-lettering. Dead-lettered deliveries can be replayed through the API. The goal is durable, retryable delivery, not fire-and-forget `HttpClient.PostAsync`.

## Tech stack
- `net10.0` for all projects, C# with `Nullable` and `ImplicitUsings` enabled. No `Directory.Build.props`, no central package management, no `global.json`.
- Solution file: `WebhookEngine.slnx` (XML solution format).
- API: ASP.NET Core Minimal APIs, Swashbuckle 10.2.3 (Swagger UI in Development only).
- Data: EF Core 10.0.15 (Relational comes in transitively, no explicit pin) + `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4; the `docker-compose.yml` file names PostgreSQL 16, and the verification runs used PostgreSQL 17.2 on localhost.
- Worker: Generic Host `BackgroundService`. Its `"WebhookClient"` HttpClient only sets a 30 s timeout. `Microsoft.Extensions.Http.Resilience` was removed: its standard handler always retries (minimum 1), which would double-count attempts, so the delivery engine owns retries and breaking.
- Core references Polly 8.8.0, but no Core code uses it. Backoff and jitter are hand-written in `Core/Delivery/RetryPolicy.cs`.
- Tests: xUnit 2.9.3, FluentAssertions 8.11.0, `Microsoft.AspNetCore.Mvc.Testing`. `Testcontainers.PostgreSql` is referenced but not used.
- No CI workflows, linters, `.editorconfig`, or benchmark projects exist.

## Repo map
| Path | Responsibility |
|---|---|
| `WebhookEngine.Domain/` | Entities and enums only, no dependencies: `Endpoint`, `WebhookEventRecord`, `Delivery` (+`DeliveryStatus`, state transitions `MarkDelivered`/`ScheduleRetry`/`DeadLetter`/`Replay`), `DeliveryAttempt`, `DeadLetterEntry` (+`ReplayedAt`). |
| `WebhookEngine.Core/` | Abstractions (`Abstractions/IWebhookClient.cs`, `Abstractions/IWebhookRepository.cs`), fan-out, duplicate handling and replay (`Delivery/WebhookClient.cs`), `Delivery/DeliveryOptions.cs` (config), `Delivery/RetryPolicy.cs` (backoff + jitter), `Resilience/EndpointCircuitBreaker.cs` (in-process, per endpoint, half-open trial holds a lease), `Signing/StandardWebhookSigner.cs` (sign + verify + `IsValidSecret`), `Signing/SecretProtector.cs` (AES-256-GCM encryption of secrets at rest), `Security/WebhookUrlPolicy.cs` + `Security/EndpointUrlOptions.cs` (SSRF rules), `AddWebhookEngineCore()`. |
| `WebhookEngine.Infrastructure/` | `AppDbContext` (encrypts `Endpoint.SigningSecret` through a value converter), `IEntityTypeConfiguration<T>` classes in `Configurations/`, `Repositories/WebhookRepository.cs`, EF migrations in `Migrations/`, `DatabaseInitializer.cs` (migrate, then re-encrypt plaintext secrets), `AddInfrastructure(IConfiguration)` (loads `SecretProtection:Key`, fails fast without it). |
| `WebhookEngine.Api/` | Minimal API host. Endpoints live in vertical slices under `Features/<Name>/<Name>Feature.cs`. Exposes `public partial class Program` for tests. |
| `WebhookEngine.Worker/` | `DeliveryWorker.cs`, the polling `BackgroundService` that delivers webhooks, applies the circuit breaker and dead-letters. `GuardedHttpHandler.cs`, the `SocketsHttpHandler` that resolves hosts itself and connects only to addresses the URL policy allows (no redirects). `appsettings.json` has the `Delivery` and `EndpointUrls` sections. |
| `WebhookEngine.IntegrationTests/` | `WebApplicationFactory<Program>` tests against a real Postgres (`DeliveryLifecycleTests`, `WebhookDeliveryTests`, `SecurityTests`, in the `"Database"` collection; the factory forces the strict production URL rules) and pure unit tests in `Unit/` (retry policy, circuit breaker, signer, secret protector, URL policy). |

Dependency direction: `Domain` <- `Core` <- `Infrastructure` (implements Core's `IWebhookRepository`) <- `Api` and `Worker` <- `IntegrationTests`. Domain must not reference anything. Core must not reference Infrastructure or EF.

## Commands
Run from the repo root.
- Build: `dotnet build WebhookEngine.slnx` (verified: 0 warnings, 0 errors).
- Database: `docker-compose up -d` (unverified, no Docker on the verifying machine). This starts Postgres on `localhost:5432` with user `postgres`, password `admin`, and database `webhook_engine`, matching `ConnectionStrings:DefaultConnection` in both `appsettings.json` files.
- Run API: `dotnet run --project WebhookEngine.Api` (unverified). It listens on `http://localhost:5066`, or `https://localhost:7087` with the `https` profile. Swagger is at `/swagger`.
- Run Worker: `dotnet run --project WebhookEngine.Worker` (unverified). Run it alongside the API.
- Both hosts call `DatabaseInitializer.InitializeAsync` on startup (migrations, then re-encryption of any plaintext secret), so no separate migrate step is needed.
- Both hosts need `SecretProtection:Key` (base64 of 32 bytes, the same in both). Development uses the key in `appsettings.Development.json`; elsewhere set `SecretProtection__Key`. Development also sets `EndpointUrls:AllowHttp` and `AllowPrivateNetworks` to `true` for local receivers; production defaults are `false`.
- Test: `dotnet test WebhookEngine.slnx` (verified: 84 passing against local Postgres). Tests need Postgres on `localhost:5432`, and they drop and recreate the `test_webhook_engine` database.
- Add migration: `dotnet ef migrations add <Name> --project WebhookEngine.Infrastructure --startup-project WebhookEngine.Api` (verified with the `dotnet-ef` 10.0.12 tool, which warns that it is older than the 10.0.15 runtime; both work).
- Format: `dotnet format WebhookEngine.slnx` (unverified; there is no repo style config).

## Architecture and flow
1. `POST /api/endpoints` (`Features/RegisterEndpoint/RegisterEndpointFeature.cs`) validates the request (tenant, URL policy, at least one event pattern; `400` with field names otherwise), generates a Standard Webhooks secret (`whsec_` + 32 random bytes, base64), stores it encrypted as `Endpoint.SigningSecret`, saves the endpoint via `IWebhookClient.RegisterEndpointAsync`, and returns `{ id, secret }` once (200).
2. `POST /api/webhooks/send` (`Features/SendWebhook/SendWebhookFeature.cs`) builds a `WebhookEventRecord` and calls `IWebhookClient.SendAsync`, which returns 202 with `{ eventId, duplicate }`.
3. `WebhookClient.SendAsync` treats `IdempotencyKey` (per tenant) as the client event id:
   - If an event with that key exists, it returns the original `EventId` with `duplicate: true` and writes nothing.
   - Otherwise `GetEndpointsForEventAsync` finds the tenant's `Active` endpoints and matches `SubscribedEventPatterns` in memory: `*`, a prefix such as `invoice.*`, or an exact name.
   - The event and one `Pending` `Delivery` per match are saved in one `SaveChanges`. A concurrent duplicate fails the unique index, which is caught and reported as `duplicate: true`.
4. `DeliveryWorker` polls every 2 s and takes up to 50 deliveries where `Status == Pending` and `NextAttemptAt <= now`. It works directly on `AppDbContext`, not through Core abstractions.
   - Circuit breaker: `EndpointCircuitBreaker` (singleton, in-process) is asked first. While the endpoint's circuit is open, the delivery is pushed to the circuit's retry time without spending an attempt. After the cooldown, one trial call goes through (half-open).
   - Each POST uses the named `HttpClient` `"WebhookClient"` and sends `webhook-id` (the `Delivery.Id`, stable across retries), `webhook-timestamp` (unix seconds), `webhook-signature` (`v1,` + base64 HMAC-SHA256 of `{id}.{timestamp}.{body}`, keyed with the endpoint secret), and `Event-Id` (the event's `IdempotencyKey`).
   - A 2xx response calls `Delivery.MarkDelivered` and records success on the breaker.
   - A failure records a failure on the breaker. If `AttemptCount >= DeliveryOptions.MaxAttempts` (default 8), the delivery is dead-lettered and a `DeadLetterEntry` is written. Otherwise `ScheduleRetry` sets `NextAttemptAt` to now plus `RetryPolicy.ComputeDelay` (equal jitter: a random delay in `[cap/2, cap]`, `cap = BaseDelay * 2^(attempt-1)`, capped at `MaxDelay`).
   - A delivery whose endpoint or event no longer exists is dead-lettered rather than left pending.
   - Every try writes a `DeliveryAttempt` row.
5. `POST /api/deliveries/{id}/replay` (`Features/ReplayDelivery/ReplayDeliveryFeature.cs`) returns 202 if the delivery is dead-lettered. It resets the delivery to `Pending` with `AttemptCount = 0`, and sets `ReplayedAt` on the open `DeadLetterEntry`. It returns 404 for unknown ids and 409 for deliveries that are not dead-lettered.
- Persistence: `AppDbContext.OnModelCreating` applies every configuration in the Infrastructure assembly.
  - Enums are stored as strings.
  - `PayloadJson` is `jsonb`.
  - `(TenantId, IdempotencyKey)` has a unique index.
  - `SubscribedEventPatterns` maps to `text[]`.
  - `Deliveries` has a partial index on `NextAttemptAt` filtered to `Status = 'Pending'`.

## Conventions
- Namespaces match folders (`WebhookEngine.<Project>.<Folder>`) and are file-scoped.
- Entities are `sealed class` with `init` setters, `Guid Id = Guid.NewGuid()`, and `DateTimeOffset` UTC timestamps. Request DTOs are positional `record`s declared in the feature file.
- Delivery state changes go through methods on `Delivery` (`MarkDelivered`, `ScheduleRetry`, `DeadLetter`, `Replay`), not by setting fields in several places.
- DI is registered through `IServiceCollection` extension methods in each project's `DependencyInjection.cs`. Services are `Scoped`, except the circuit breaker, which is a singleton. Constructor injection stores them in `_camelCase` readonly fields.
- Code is async end to end: every async method has the `Async` suffix and passes `CancellationToken` through, defaulting to `default` on interfaces.
- `Endpoint` and `Delivery` collide with ASP.NET and namespace names, so use the fully qualified `WebhookEngine.Domain.Endpoint` / `WebhookEngine.Domain.Delivery` where the code already does.
- Error handling: endpoints validate input in a private `Validate` method and return `Results.ValidationProblem`; there is no try/catch. The worker catches per cycle and per delivery and logs through `ILogger<T>`. Our own configuration errors (invalid secret, disallowed URL) dead-letter at once without spending attempts or touching the breaker; a shutdown cancellation is not counted as a failure.
- Comments are short, lowercase, and explain intent.
- Tests are named `Scenario_Action_ExpectedResult`. Database tests join the `"Database"` collection (`[Collection("Database")]`, shared `CustomWebApplicationFactory`) because each factory drops the test database. Use HTTP calls plus a direct `AppDbContext` check, and FluentAssertions `.Should()`. Pure logic gets unit tests in `Unit/`.

## Where to change X
- **New API endpoint:**
  1. Create `WebhookEngine.Api/Features/<Name>/<Name>Feature.cs` with a `static class` and a `MapEndpoint(IEndpointRouteBuilder app)` method, using `.WithTags(...)`.
  2. Call it in `WebhookEngine.Api/Program.cs`.
  3. Put business logic behind `IWebhookClient` in Core.
- **New persistence operation:**
  1. Add the method to `Core/Abstractions/IWebhookRepository.cs`.
  2. Implement it in `Infrastructure/Repositories/WebhookRepository.cs`.
- **New entity or column:**
  1. Edit `WebhookEngine.Domain/`.
  2. Add or adjust `Infrastructure/Configurations/<Entity>Configuration.cs`, and add a `DbSet` to `AppDbContext` for a new entity.
  3. Generate a migration with `dotnet ef` (see Commands).
- **Retry timing:** `Core/Delivery/RetryPolicy.cs` and the `Delivery` section (`DeliveryOptions`) in `WebhookEngine.Worker/appsettings.json`.
- **Circuit breaker:** `Core/Resilience/EndpointCircuitBreaker.cs`, wired in `DeliveryWorker.ProcessDeliveryAsync`.
- **Delivery, dead-letter or signing behaviour:** change `WebhookEngine.Worker/DeliveryWorker.cs` (`ProcessDeliveryAsync`, `HandleFailure`), `WebhookEngine.Worker/Program.cs` (HTTP client setup), `WebhookEngine.Worker/GuardedHttpHandler.cs` (connect-time address check), `Core/Security/WebhookUrlPolicy.cs` (URL and address rules), or `Core/Signing/StandardWebhookSigner.cs`.
- **Event matching:** edit `MatchPattern` in `Infrastructure/Repositories/WebhookRepository.cs`.
- **New test:** add a `[Fact]` class in `WebhookEngine.IntegrationTests/` with `[Collection("Database")]` and the shared factory, or a pure class in `Unit/`.

## Guardrails
- Do not hand-edit `WebhookEngine.Infrastructure/Migrations/*` (generated). Change the model and add a new migration instead.
- The HTTP contract is public:
  - routes `/api/endpoints`, `/api/webhooks/send`, `/api/deliveries/{id}/replay`
  - request JSON field names
  - the 200 response with `{ id, secret }`, and the 202 responses (send returns `{ eventId, duplicate }`)
  - delivery headers `webhook-id`, `webhook-timestamp`, `webhook-signature` (Standard Webhooks), plus `Event-Id`
  - the `v1,<base64>` signature encoding

  Changed with owner approval: the signing headers moved from `X-Webhook-Signature` / `X-Webhook-Timestamp` to the Standard Webhooks headers, and the signing key is now the per-endpoint secret. Do not change any of these further without explicit approval.
- Known gaps, not features. Do not document them as working:
  - The secret encryption key cannot be rotated yet (there is one key, no key id in the ciphertext beyond `v1`).
  - Endpoints registered before migration `AddEndpointSigningSecretAndDeadLetterReplay` hold an old hash, not a key. Migration `DisableEndpointsWithLegacySecretHash` disables them, and the worker dead-letters any pending delivery for them. They must be registered again.
  - Replay is check-then-update: two concurrent replays of one delivery both return `202` (same end state).
  - The Worker has no row locking, so multiple Worker instances could double-deliver. Circuit breaker state is per process and is not shared between instances.
  - The API has no authentication, and `TenantId` is supplied by the caller.
  - The Worker's HTTP path (signing headers, connect-time SSRF guard, dead-letter on real HTTP failures) has no automated test; it was verified with a live run. The retry, breaker, signer, URL policy, encryption and replay logic have tests.
  - Observability is plain `ILogger` output. Structured JSON and OpenTelemetry are planned.
- Never commit `bin/`, `obj/`, `.vs/`, or `*.user` (gitignored). Do not add packages without asking.
- Before finishing: `dotnet build WebhookEngine.slnx` must show no new warnings or errors. Run `dotnet test WebhookEngine.slnx` when Postgres is available.
