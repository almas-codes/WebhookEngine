# AGENTS.md

## Purpose
WebhookEngine is a .NET 10 webhook delivery service. A Minimal API accepts endpoint registrations and events, persists them to PostgreSQL, and fans each event out into one `Delivery` row per matching endpoint. A separate Worker process polls pending deliveries, POSTs the payload with an HMAC-SHA256 signature, records each `DeliveryAttempt`, and retries with exponential backoff until success or dead-lettering. The goal is durable, retryable delivery, not fire-and-forget `HttpClient.PostAsync`.

## Tech stack
- `net10.0` for all projects, C# with `Nullable` and `ImplicitUsings` enabled. No `Directory.Build.props`, no central package management, no `global.json`.
- Solution file: `WebhookEngine.slnx` (XML solution format).
- API: ASP.NET Core Minimal APIs, Swashbuckle 10.2.3 (Swagger UI in Development only).
- Data: EF Core 10.0.12 + `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.3; PostgreSQL 16 via `docker-compose.yml`.
- Worker: Generic Host `BackgroundService`, `Microsoft.Extensions.Http.Resilience` 10.10.0 (`AddStandardResilienceHandler`).
- Core references Polly 8.8.0, but no Core code uses it yet.
- Tests: xUnit 2.9.3, FluentAssertions 8.11.0, `Microsoft.AspNetCore.Mvc.Testing`. `Testcontainers.PostgreSql` is referenced but not used.
- No CI workflows, linters, `.editorconfig`, or benchmark projects exist.

## Repo map
| Path | Responsibility |
|---|---|
| `WebhookEngine.Domain/` | Entities and enums only, no dependencies: `Endpoint`, `WebhookEventRecord`, `Delivery` (+`DeliveryStatus`), `DeliveryAttempt`, `DeadLetterEntry`. |
| `WebhookEngine.Core/` | Abstractions (`Abstractions/IWebhookClient.cs`, `Abstractions/IWebhookRepository.cs`), fan-out logic (`Delivery/WebhookClient.cs`), `Signing/HmacSigner.cs`, `AddWebhookEngineCore()`. |
| `WebhookEngine.Infrastructure/` | `AppDbContext`, `IEntityTypeConfiguration<T>` classes in `Configurations/`, `Repositories/WebhookRepository.cs`, EF migrations in `Migrations/`, `AddInfrastructure(IConfiguration)`. |
| `WebhookEngine.Api/` | Minimal API host. Endpoints live in vertical slices under `Features/<Name>/<Name>Feature.cs`. Exposes `public partial class Program` for tests. |
| `WebhookEngine.Worker/` | `DeliveryWorker.cs`, the polling `BackgroundService` that delivers webhooks. |
| `WebhookEngine.IntegrationTests/` | `WebApplicationFactory<Program>` tests against a real Postgres. |

Dependency direction: `Domain` <- `Core` <- `Infrastructure` (implements Core's `IWebhookRepository`) <- `Api` and `Worker` <- `IntegrationTests`. Domain must not reference anything. Core must not reference Infrastructure or EF.

## Commands
Run from the repo root.
- Build: `dotnet build WebhookEngine.slnx` (verified: succeeds with 2 warnings, CS0105 duplicate `using` in `WebhookEngine.Api/Program.cs` and MSB3277 EF Core Relational 10.0.4/10.0.12 conflict in the test project).
- Database: `docker-compose up -d` (unverified, no Docker on the verifying machine). This starts Postgres on `localhost:5432` with user `postgres`, password `admin`, and database `webhook_engine`, matching `ConnectionStrings:DefaultConnection` in both `appsettings.json` files.
- Run API: `dotnet run --project WebhookEngine.Api` (unverified). It listens on `http://localhost:5066`, or `https://localhost:7087` with the `https` profile. Swagger is at `/swagger`.
- Run Worker: `dotnet run --project WebhookEngine.Worker` (unverified). Run it alongside the API.
- Both hosts call `Database.Migrate()` on startup, so no separate migrate step is needed.
- Test: `dotnet test WebhookEngine.slnx` (verified to run; currently FAILS, see Guardrails). Tests need Postgres on `localhost:5432`, and they drop and recreate the `test_webhook_engine` database.
- Add migration: `dotnet ef migrations add <Name> --project WebhookEngine.Infrastructure --startup-project WebhookEngine.Api` (unverified; `dotnet-ef` 10.0.12 is required).
- Format: `dotnet format WebhookEngine.slnx` (unverified; there is no repo style config).

## Architecture and flow
1. `POST /api/endpoints` (`Features/RegisterEndpoint/RegisterEndpointFeature.cs`) generates a random secret, stores an HMAC of it as `Endpoint.SigningSecretHash`, saves the endpoint via `IWebhookClient.RegisterEndpointAsync`, and returns `{ id, secret }` once (200).
2. `POST /api/webhooks/send` (`Features/SendWebhook/SendWebhookFeature.cs`) builds a `WebhookEventRecord` and calls `IWebhookClient.SendAsync`, which returns 202.
3. `WebhookClient.SendAsync` saves the event. `IWebhookRepository.GetEndpointsForEventAsync` then finds the tenant's `Active` endpoints and matches `SubscribedEventPatterns` in memory: `*`, a prefix such as `invoice.*`, or an exact name. The client inserts one `Pending` `Delivery` per match. Each repository method calls `SaveChangesAsync` on its own, so there is no wrapping transaction.
4. `DeliveryWorker` polls every 2 s and takes up to 50 deliveries where `Status == Pending` and `NextAttemptAt <= now`. It works directly on `AppDbContext`, not through Core abstractions.
   - Each POST uses the named `HttpClient` `"WebhookClient"` and sends the headers `X-Webhook-Signature` (Base64 HMAC-SHA256 of the payload), `X-Webhook-Timestamp` (unix seconds), and `Event-Id` (the event's `IdempotencyKey`).
   - A 2xx response sets the delivery to `Delivered`. A failure sets `NextAttemptAt = now + 2^AttemptCount` seconds. After 8 attempts the status becomes `DeadLettered` and `NextAttemptAt` is cleared.
   - Every try writes a `DeliveryAttempt` row.
- Persistence: `AppDbContext.OnModelCreating` applies every configuration in the Infrastructure assembly.
  - Enums are stored as strings.
  - `PayloadJson` is `jsonb`.
  - `(TenantId, IdempotencyKey)` has a unique index. A duplicate send currently fails with a DB exception and is not deduplicated gracefully.
  - `SubscribedEventPatterns` maps to `text[]`.
  - `Deliveries` has a partial index on `NextAttemptAt` filtered to `Status = 'Pending'`.

## Conventions
- Namespaces match folders (`WebhookEngine.<Project>.<Folder>`) and are file-scoped.
- Entities are `sealed class` with `init` setters, `Guid Id = Guid.NewGuid()`, and `DateTimeOffset` UTC timestamps. Request DTOs are positional `record`s declared in the feature file.
- DI is registered through `IServiceCollection` extension methods in each project's `DependencyInjection.cs`. Services are `Scoped`, and constructor injection stores them in `_camelCase` readonly fields.
- Code is async end to end: every async method has the `Async` suffix and passes `CancellationToken` through, defaulting to `default` on interfaces.
- `Endpoint` and `Delivery` collide with ASP.NET and namespace names, so use the fully qualified `WebhookEngine.Domain.Endpoint` / `WebhookEngine.Domain.Delivery` where the code already does.
- Error handling: endpoints have no validation or try/catch. The worker catches per cycle and per delivery and logs through `ILogger<T>`.
- Comments are short, lowercase, and explain intent.
- Tests are named `Scenario_Action_ExpectedResult`, use `IClassFixture<CustomWebApplicationFactory>`, HTTP calls plus a direct `AppDbContext` check, and FluentAssertions `.Should()`.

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
- **Delivery, retry, or signing behaviour:** change `WebhookEngine.Worker/DeliveryWorker.cs` (`ProcessDeliveryAsync`, `HandleFailure`), `WebhookEngine.Worker/Program.cs` (resilience handler), or `Core/Signing/HmacSigner.cs`.
- **Event matching:** edit `MatchPattern` in `Infrastructure/Repositories/WebhookRepository.cs`.
- **New test:** add a `[Fact]` class in `WebhookEngine.IntegrationTests/` that uses `IClassFixture<CustomWebApplicationFactory>`.

## Guardrails
- Do not hand-edit `WebhookEngine.Infrastructure/Migrations/*` (generated). Change the model and add a new migration instead.
- The HTTP contract is public:
  - routes `/api/endpoints` and `/api/webhooks/send`
  - request JSON field names
  - the 200 response with `{ id, secret }` and the 202 response
  - delivery headers `X-Webhook-Signature`, `X-Webhook-Timestamp`, `Event-Id`
  - Base64 signature encoding

  Do not change any of these without explicit approval.
- Known gaps, not features. Do not document them as working:
  - Signing uses the hard-coded key `"MasterSecretKey123!"` in both the API and the Worker, not the per-endpoint secret.
  - `DeadLetterEntry` is never written.
  - Per-endpoint circuit breakers, Polly decorrelated jitter, and manual replay are described in `README.md` but not implemented.
  - The Worker has no row locking, so multiple Worker instances could double-deliver.
- Known test failure: `CustomWebApplicationFactory` calls `EnsureCreated()`, then `Program.cs` calls `Migrate()`, which fails with `42P07: relation "Deliveries" already exists`.
- `WebhookEngine.Api/WebhookEngine.Api.http` still targets the template `/weatherforecast` route.
- Never commit `bin/`, `obj/`, `.vs/`, or `*.user` (gitignored). Do not add packages without asking.
- Before finishing: `dotnet build WebhookEngine.slnx` must show no new warnings or errors. Run `dotnet test WebhookEngine.slnx` when Postgres is available.
