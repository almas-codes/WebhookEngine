using WebhookEngine.Core;
using WebhookEngine.Core.Security;
using WebhookEngine.Infrastructure;
using WebhookEngine.Api.Features.RegisterEndpoint;
using WebhookEngine.Api.Features.ReplayDelivery;
using WebhookEngine.Api.Features.SendWebhook;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

builder.Services.Configure<EndpointUrlOptions>(builder.Configuration.GetSection(EndpointUrlOptions.SectionName));
builder.Services.AddInfrastructure(builder.Configuration);
builder.Services.AddWebhookEngineCore();

var app = builder.Build();

await DatabaseInitializer.InitializeAsync(app.Services);

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

RegisterEndpointFeature.MapEndpoint(app);
SendWebhookFeature.MapEndpoint(app);
ReplayDeliveryFeature.MapEndpoint(app);

await app.RunAsync();

public partial class Program { }
