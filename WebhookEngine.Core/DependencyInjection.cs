using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WebhookEngine.Core.Abstractions;
using WebhookEngine.Core.Delivery;
using WebhookEngine.Core.Resilience;

namespace WebhookEngine.Core;

public static class DependencyInjection
{
    public static IServiceCollection AddWebhookEngineCore(this IServiceCollection services)
    {
        services.AddOptions<DeliveryOptions>();
        services.AddScoped<IWebhookClient, WebhookClient>();

        // singleton: breaker state has to outlive a single worker cycle
        services.AddSingleton(sp => new EndpointCircuitBreaker(sp.GetRequiredService<IOptions<DeliveryOptions>>().Value));
        return services;
    }
}
