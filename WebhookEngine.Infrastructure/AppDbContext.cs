using Microsoft.EntityFrameworkCore;
using WebhookEngine.Core.Signing;
using WebhookEngine.Domain;

namespace WebhookEngine.Infrastructure;

public sealed class AppDbContext : DbContext
{
    private readonly SecretProtector _secretProtector;

    public AppDbContext(DbContextOptions<AppDbContext> options, SecretProtector secretProtector) : base(options)
    {
        _secretProtector = secretProtector;
    }

    public DbSet<Endpoint> Endpoints => Set<Endpoint>();
    public DbSet<WebhookEventRecord> WebhookEvents => Set<WebhookEventRecord>();
    public DbSet<Delivery> Deliveries => Set<Delivery>();
    public DbSet<DeliveryAttempt> DeliveryAttempts => Set<DeliveryAttempt>();
    public DbSet<DeadLetterEntry> DeadLetterEntries => Set<DeadLetterEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);

        // signing secrets are encrypted on write and decrypted on read; code above this layer only sees whsec_ values.
        // the protector is a singleton, so capturing it in the cached model is safe
        var protector = _secretProtector;
        modelBuilder.Entity<Endpoint>()
            .Property(e => e.SigningSecret)
            .HasConversion(v => protector.Protect(v), v => protector.Unprotect(v));

        base.OnModelCreating(modelBuilder);
    }
}
