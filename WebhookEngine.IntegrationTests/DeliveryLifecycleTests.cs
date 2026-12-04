using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WebhookEngine.Api.Features.RegisterEndpoint;
using WebhookEngine.Api.Features.SendWebhook;
using WebhookEngine.Core.Signing;
using WebhookEngine.Domain;
using WebhookEngine.Infrastructure;

namespace WebhookEngine.IntegrationTests;

[Collection("Database")]
public class DeliveryLifecycleTests
{
    private readonly HttpClient _client;
    private readonly CustomWebApplicationFactory _factory;

    public DeliveryLifecycleTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task SendWebhook_RepeatedIdempotencyKey_ReturnsOriginalEventWithoutNewDeliveries()
    {
        var tenantId = Guid.NewGuid();
        var endpointId = await RegisterEndpointAsync(tenantId, "*");
        var key = Guid.NewGuid().ToString("N");

        var first = await SendAsync(tenantId, key);
        var second = await SendAsync(tenantId, key);

        first.GetProperty("duplicate").GetBoolean().Should().BeFalse();
        second.GetProperty("duplicate").GetBoolean().Should().BeTrue();
        second.GetProperty("eventId").GetGuid().Should().Be(first.GetProperty("eventId").GetGuid());

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.WebhookEvents.Count(e => e.TenantId == tenantId && e.IdempotencyKey == key).Should().Be(1);
        db.Deliveries.Count(d => d.EndpointId == endpointId).Should().Be(1);
    }

    [Fact]
    public async Task ReplayDelivery_DeadLetteredDelivery_ResetsToPendingAndMarksEntryReplayed()
    {
        var (deliveryId, entryId) = await SeedDeadLetteredDeliveryAsync();

        var response = await _client.PostAsync($"/api/deliveries/{deliveryId}/replay", null);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var delivery = await db.Deliveries.FirstAsync(d => d.Id == deliveryId);
        delivery.Status.Should().Be(DeliveryStatus.Pending);
        delivery.AttemptCount.Should().Be(0);
        delivery.NextAttemptAt.Should().NotBeNull();

        var entry = await db.DeadLetterEntries.FirstAsync(e => e.Id == entryId);
        entry.ReplayedAt.Should().NotBeNull();
    }

    [Fact]
    public async Task ReplayDelivery_NotDeadLettered_ReturnsConflict()
    {
        var (deliveryId, _) = await SeedDeadLetteredDeliveryAsync();
        (await _client.PostAsync($"/api/deliveries/{deliveryId}/replay", null)).StatusCode.Should().Be(HttpStatusCode.Accepted);

        // the delivery is pending again, so a second replay is refused
        var second = await _client.PostAsync($"/api/deliveries/{deliveryId}/replay", null);
        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task ReplayDelivery_UnknownDelivery_ReturnsNotFound()
    {
        var response = await _client.PostAsync($"/api/deliveries/{Guid.NewGuid()}/replay", null);
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    private async Task<Guid> RegisterEndpointAsync(Guid tenantId, string pattern)
    {
        var request = new RegisterEndpointRequest(tenantId, "https://example.test/hook", new List<string> { pattern });
        var response = await _client.PostAsJsonAsync("/api/endpoints", request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        return body.GetProperty("id").GetGuid();
    }

    private async Task<JsonElement> SendAsync(Guid tenantId, string idempotencyKey)
    {
        var request = new SendWebhookRequest(tenantId, "invoice.created", "{\"amount\": 100}", idempotencyKey);
        var response = await _client.PostAsJsonAsync("/api/webhooks/send", request);
        response.StatusCode.Should().Be(HttpStatusCode.Accepted);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private async Task<(Guid DeliveryId, Guid EntryId)> SeedDeadLetteredDeliveryAsync()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var tenantId = Guid.NewGuid();
        var endpoint = new Endpoint
        {
            TenantId = tenantId,
            Url = "https://example.test/hook",
            SigningSecret = StandardWebhookSigner.GenerateSecret(),
            SubscribedEventPatterns = new List<string> { "*" }
        };
        var webhookEvent = new WebhookEventRecord
        {
            TenantId = tenantId,
            Type = "invoice.created",
            PayloadJson = "{}",
            IdempotencyKey = Guid.NewGuid().ToString("N")
        };
        var delivery = new WebhookEngine.Domain.Delivery
        {
            EventId = webhookEvent.Id,
            EndpointId = endpoint.Id,
            AttemptCount = 8
        };
        delivery.DeadLetter();
        var entry = new DeadLetterEntry { DeliveryId = delivery.Id, Reason = "HTTP 500" };

        db.Endpoints.Add(endpoint);
        db.WebhookEvents.Add(webhookEvent);
        db.Deliveries.Add(delivery);
        db.DeadLetterEntries.Add(entry);
        await db.SaveChangesAsync();

        return (delivery.Id, entry.Id);
    }
}
