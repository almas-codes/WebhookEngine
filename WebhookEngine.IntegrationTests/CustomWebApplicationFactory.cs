using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using WebhookEngine.Infrastructure;

namespace WebhookEngine.IntegrationTests;

public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString = "Host=localhost;Port=5432;Database=test_webhook_engine;Username=postgres;Password=admin;";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // test with the production url rules, not the relaxed development ones
        builder.UseSetting("EndpointUrls:AllowHttp", "false");
        builder.UseSetting("EndpointUrls:AllowPrivateNetworks", "false");

        builder.ConfigureTestServices(services =>
        {
            var descriptor = services.SingleOrDefault(d => d.ServiceType == typeof(DbContextOptions<AppDbContext>));
            if (descriptor != null) services.Remove(descriptor);

            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseNpgsql(_connectionString);
            });
            
            var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            // start clean; Program.cs creates the schema via Migrate()
            db.Database.EnsureDeleted();
        });
    }
}
