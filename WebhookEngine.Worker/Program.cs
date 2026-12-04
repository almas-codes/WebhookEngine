using WebhookEngine.Worker;
using WebhookEngine.Core;
using WebhookEngine.Core.Delivery;
using WebhookEngine.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Configuration;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.Configure<DeliveryOptions>(builder.Configuration.GetSection(DeliveryOptions.SectionName));
builder.Services.AddWebhookEngineCore();

builder.Services.AddHttpClient("WebhookClient")
    // per-attempt timeout only; retries and circuit breaking live in the delivery engine so each attempt is counted once
    .ConfigureHttpClient(client => client.Timeout = TimeSpan.FromSeconds(30));

builder.Services.AddInfrastructure(builder.Configuration);

builder.Services.AddHostedService<DeliveryWorker>();

var host = builder.Build();

using (var scope = host.Services.CreateScope())
{
    var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    dbContext.Database.Migrate();
}

host.Run();
