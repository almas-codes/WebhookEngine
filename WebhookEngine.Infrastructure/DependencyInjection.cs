using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using WebhookEngine.Core.Signing;

namespace WebhookEngine.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        // fails at startup when the key is missing, rather than on the first endpoint read
        services.AddSingleton(SecretProtector.FromBase64Key(configuration[SecretProtector.KeyConfigPath]));

        services.AddDbContext<AppDbContext>(options =>
            options.UseNpgsql(configuration.GetConnectionString("DefaultConnection")));

        services.AddScoped<WebhookEngine.Core.Abstractions.IWebhookRepository, WebhookEngine.Infrastructure.Repositories.WebhookRepository>();
        return services;
    }
}
