using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.Extensions.DependencyInjection;
using WebhookEngine.Api.Features.RegisterEndpoint;
using WebhookEngine.Api.Features.SendWebhook;
using WebhookEngine.Domain;
using WebhookEngine.Infrastructure;

namespace WebhookEngine.IntegrationTests;

[Collection("Database")]
public class WebhookDeliveryTests
{
    private readonly HttpClient _client;
    private readonly CustomWebApplicationFactory _factory;

    public WebhookDeliveryTests(CustomWebApplicationFactory factory)
    {
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task CompleteFlow_RegisterEndpoint_SendWebhook_CreatesDelivery()
    {
        // 1. Register Endpoint
        var tenantId = Guid.NewGuid();
        var endpointId = await RegisterEndpointAsync(tenantId, "invoice.*");

        // 2. Send Webhook
        var sendReq = new SendWebhookRequest(tenantId, "invoice.created", "{\"amount\": 100}", Guid.NewGuid().ToString("N"));
        var sendRes = await _client.PostAsJsonAsync("/api/webhooks/send", sendReq);
        sendRes.StatusCode.Should().Be(HttpStatusCode.Accepted);

        // 3. Verify Database State (scoped to this test's endpoint; the database is shared across tests)
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var deliveries = db.Deliveries.Where(d => d.EndpointId == endpointId).ToList();
        deliveries.Should().HaveCount(1);
        deliveries[0].Status.Should().Be(DeliveryStatus.Pending);
    }

    private async Task<Guid> RegisterEndpointAsync(Guid tenantId, string pattern)
    {
        var request = new RegisterEndpointRequest(tenantId, "https://example.test/hook", new List<string> { pattern });
        var response = await _client.PostAsJsonAsync("/api/endpoints", request);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("secret").GetString().Should().StartWith("whsec_");
        return body.GetProperty("id").GetGuid();
    }
}
