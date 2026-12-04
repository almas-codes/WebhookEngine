using Microsoft.EntityFrameworkCore;
using Npgsql;
using WebhookEngine.Core.Abstractions;
using WebhookEngine.Domain;

namespace WebhookEngine.Infrastructure.Repositories;

public sealed class WebhookRepository : IWebhookRepository
{
    private const string UniqueViolationSqlState = "23505";

    private readonly AppDbContext _dbContext;

    public WebhookRepository(AppDbContext dbContext)
    {
        _dbContext = dbContext;
    }

    public async Task<WebhookEventRecord?> FindEventByIdempotencyKeyAsync(Guid tenantId, string idempotencyKey, CancellationToken cancellationToken = default)
    {
        return await _dbContext.WebhookEvents
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.TenantId == tenantId && e.IdempotencyKey == idempotencyKey, cancellationToken);
    }

    public async Task<bool> TryAddEventWithDeliveriesAsync(WebhookEventRecord webhookEvent, IReadOnlyCollection<WebhookEngine.Domain.Delivery> deliveries, CancellationToken cancellationToken = default)
    {
        _dbContext.WebhookEvents.Add(webhookEvent);
        _dbContext.Deliveries.AddRange(deliveries);

        try
        {
            await _dbContext.SaveChangesAsync(cancellationToken);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: UniqueViolationSqlState })
        {
            // the transaction rolled back; detach so this scope can be read again
            foreach (var entry in _dbContext.ChangeTracker.Entries().ToList())
            {
                entry.State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            }
            return false;
        }
    }

    public async Task AddEndpointAsync(Endpoint endpoint, CancellationToken cancellationToken = default)
    {
        _dbContext.Endpoints.Add(endpoint);
        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<List<Endpoint>> GetEndpointsForEventAsync(Guid tenantId, string eventType, CancellationToken cancellationToken = default)
    {
        // grab all active endpoints for this tenant first
        var endpoints = await _dbContext.Endpoints
            .Where(e => e.TenantId == tenantId && e.Status == EndpointStatus.Active)
            .ToListAsync(cancellationToken);

        // check which ones actually subscribed to this specific event (e.g. "invoice.created")
        return endpoints.Where(e => e.SubscribedEventPatterns.Any(p => MatchPattern(p, eventType))).ToList();
    }

    public async Task<WebhookEngine.Domain.Delivery?> GetDeliveryAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.Deliveries.FirstOrDefaultAsync(d => d.Id == deliveryId, cancellationToken);
    }

    public async Task<DeadLetterEntry?> GetOpenDeadLetterAsync(Guid deliveryId, CancellationToken cancellationToken = default)
    {
        return await _dbContext.DeadLetterEntries
            .FirstOrDefaultAsync(e => e.DeliveryId == deliveryId && e.ReplayedAt == null, cancellationToken);
    }

    public Task SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        return _dbContext.SaveChangesAsync(cancellationToken);
    }

    private static bool MatchPattern(string pattern, string eventType)
    {
        // catch-all wildcard
        if (pattern == "*") return true;

        // prefix wildcard (e.g., "invoice.*")
        if (pattern.EndsWith(".*"))
        {
            var prefix = pattern.Substring(0, pattern.Length - 2);
            return eventType.StartsWith(prefix);
        }

        // exact match
        return pattern == eventType;
    }
}
