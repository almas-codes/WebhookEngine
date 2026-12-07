using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WebhookEngine.Api.Features.RegisterEndpoint;
using WebhookEngine.Api.Features.SendWebhook;
using WebhookEngine.Core.Signing;
using WebhookEngine.Infrastructure;

namespace WebhookEngine.IntegrationTests;

[Collection("Database")]
public class SecurityTests
{
    private readonly HttpClient _client;
    private readonly CustomWebApplicationFactory _factory;

    public SecurityTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task RegisterEndpoint_StoresSecretEncryptedAndReadsItBack()
    {
        var request = new RegisterEndpointRequest(Guid.NewGuid(), "https://example.test/hook", new List<string> { "*" });
        var response = await _client.PostAsJsonAsync("/api/endpoints", request);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var id = body.GetProperty("id").GetGuid();
        var secret = body.GetProperty("secret").GetString();

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var stored = await ReadRawSecretAsync(db, id);
        stored.Should().StartWith(SecretProtector.Prefix, "the column must never hold the plaintext secret");
        stored.Should().NotContain(secret!["whsec_".Length..]);

        var endpoint = await db.Endpoints.AsNoTracking().FirstAsync(e => e.Id == id);
        endpoint.SigningSecret.Should().Be(secret);
    }

    [Fact]
    public async Task InitializeAsync_PlaintextSecretFromBeforeEncryption_IsEncryptedInPlace()
    {
        var secret = StandardWebhookSigner.GenerateSecret();
        var endpointId = await SeedEndpointAsync(secret);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // simulate a row written before encryption at rest existed
            await db.Database.ExecuteSqlAsync($"""UPDATE "Endpoints" SET "SigningSecret" = {secret} WHERE "Id" = {endpointId}""");
        }

        await DatabaseInitializer.InitializeAsync(_factory.Services);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            (await ReadRawSecretAsync(db, endpointId)).Should().StartWith(SecretProtector.Prefix);
            (await db.Endpoints.AsNoTracking().FirstAsync(e => e.Id == endpointId)).SigningSecret.Should().Be(secret);
        }
    }

    [Theory]
    [InlineData("https://169.254.169.254/latest/meta-data")] // cloud metadata service
    [InlineData("https://127.0.0.1:5432/")]                  // the database on the same host
    [InlineData("http://example.test/hook")]                 // plain http
    [InlineData("ftp://example.test/hook")]
    [InlineData("not a url")]
    public async Task RegisterEndpoint_UnsafeUrl_ReturnsBadRequest(string url)
    {
        var request = new RegisterEndpointRequest(Guid.NewGuid(), url, new List<string> { "*" });

        var response = await _client.PostAsJsonAsync("/api/endpoints", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("url");
    }

    [Fact]
    public async Task RegisterEndpoint_NoEventPatterns_ReturnsBadRequest()
    {
        var request = new RegisterEndpointRequest(Guid.NewGuid(), "https://example.test/hook", new List<string>());

        var response = await _client.PostAsJsonAsync("/api/endpoints", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData("{not json", "key-1", "payloadJson")]
    [InlineData("", "key-2", "payloadJson")]
    [InlineData("{\"ok\":true}", "", "idempotencyKey")]
    public async Task SendWebhook_InvalidInput_ReturnsBadRequestNamingTheField(string payload, string key, string field)
    {
        var request = new SendWebhookRequest(Guid.NewGuid(), "invoice.created", payload, key);

        var response = await _client.PostAsJsonAsync("/api/webhooks/send", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(field);
    }

    [Fact]
    public async Task SendWebhook_IdempotencyKeyLongerThanColumn_ReturnsBadRequest()
    {
        // used to reach the database and fail with a 500
        var request = new SendWebhookRequest(Guid.NewGuid(), "invoice.created", "{}", new string('k', 101));

        var response = await _client.PostAsJsonAsync("/api/webhooks/send", request);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private async Task<Guid> SeedEndpointAsync(string secret)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var endpoint = new WebhookEngine.Domain.Endpoint
        {
            TenantId = Guid.NewGuid(),
            Url = "https://example.test/hook",
            SigningSecret = secret,
            SubscribedEventPatterns = new List<string> { "*" }
        };
        db.Endpoints.Add(endpoint);
        await db.SaveChangesAsync();
        return endpoint.Id;
    }

    private static Task<string> ReadRawSecretAsync(AppDbContext db, Guid endpointId) =>
        db.Database
            .SqlQuery<string>($"""SELECT "SigningSecret" AS "Value" FROM "Endpoints" WHERE "Id" = {endpointId}""")
            .SingleAsync();
}
