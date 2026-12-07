using WebhookEngine.Worker;
using WebhookEngine.Core;
using WebhookEngine.Core.Delivery;
using WebhookEngine.Core.Security;
using WebhookEngine.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<DeliveryOptions>(builder.Configuration.GetSection(DeliveryOptions.SectionName));
builder.Services.Configure<EndpointUrlOptions>(builder.Configuration.GetSection(EndpointUrlOptions.SectionName));
builder.Services.AddWebhookEngineCore();

builder.Services.AddHttpClient("WebhookClient")
    // per-attempt timeout only; retries and circuit breaking live in the delivery engine so each attempt is counted once
    .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30))
    // every connection is checked against the url policy, which blocks requests to internal services
    .ConfigurePrimaryHttpMessageHandler(sp => GuardedHttpHandler.Create(sp.GetRequiredService<IOptions<EndpointUrlOptions>>().Value));

builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddHostedService<DeliveryWorker>();

var host = builder.Build();

await DatabaseInitializer.InitializeAsync(host.Services);

await host.RunAsync();
