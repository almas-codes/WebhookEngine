using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using WebhookEngine.Core.Delivery;
using WebhookEngine.Core.Resilience;
using WebhookEngine.Core.Signing;
using WebhookEngine.Domain;
using WebhookEngine.Infrastructure;
using System.Net.Http;
using System.Text;

namespace WebhookEngine.Worker;

public class DeliveryWorker : BackgroundService
{
    private readonly IServiceProvider _serviceProvider;
    private readonly ILogger<DeliveryWorker> _logger;
    private readonly EndpointCircuitBreaker _circuitBreaker;
    private readonly DeliveryOptions _options;

    public DeliveryWorker(
        IServiceProvider serviceProvider,
        ILogger<DeliveryWorker> logger,
        EndpointCircuitBreaker circuitBreaker,
        IOptions<DeliveryOptions> options)
    {
        _serviceProvider = serviceProvider;
        _logger = logger;
        _circuitBreaker = circuitBreaker;
        _options = options.Value;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("DeliveryWorker started.");

        // keep polling until the app shuts down
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ProcessPendingDeliveriesAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                // don't crash the worker if one cycle fails
                _logger.LogError(ex, "Error processing deliveries.");
            }

            // aggressive polling for the demo, would be higher in prod
            await Task.Delay(2000, stoppingToken);
        }
    }

    private async Task ProcessPendingDeliveriesAsync(CancellationToken cancellationToken)
    {
        using var scope = _serviceProvider.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var httpClientFactory = scope.ServiceProvider.GetRequiredService<IHttpClientFactory>();

        // grab a batch of pending webhooks that are ready to go
        var pendingDeliveries = await dbContext.Deliveries
            .Where(d => d.Status == DeliveryStatus.Pending && d.NextAttemptAt <= DateTimeOffset.UtcNow)
            .OrderBy(d => d.NextAttemptAt)
            .Take(50)
            .ToListAsync(cancellationToken);

        if (!pendingDeliveries.Any()) return;

        foreach (var delivery in pendingDeliveries)
        {
            await ProcessDeliveryAsync(delivery, dbContext, httpClientFactory, cancellationToken);
        }
    }

    private async Task ProcessDeliveryAsync(WebhookEngine.Domain.Delivery delivery, AppDbContext dbContext, IHttpClientFactory httpClientFactory, CancellationToken cancellationToken)
    {
        var endpoint = await dbContext.Endpoints.FindAsync(new object[] { delivery.EndpointId }, cancellationToken);
        var webhookEvent = await dbContext.WebhookEvents.FindAsync(new object[] { delivery.EventId }, cancellationToken);

        if (endpoint == null || webhookEvent == null)
        {
            // nothing left to send; dead-letter it so it does not stay pending forever
            DeadLetter(delivery, "endpoint or event no longer exists", dbContext);
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        var now = DateTimeOffset.UtcNow;

        // an open circuit defers the delivery without spending an attempt
        if (!_circuitBreaker.TryAcquire(endpoint.Id, now, out var retryAt))
        {
            delivery.ScheduleRetry(retryAt);
            await dbContext.SaveChangesAsync(cancellationToken);
            return;
        }

        delivery.AttemptCount++;
        // number attempts across replays too: AttemptCount restarts at 0 on replay, the attempt log must not
        var previousAttempts = await dbContext.DeliveryAttempts.CountAsync(a => a.DeliveryId == delivery.Id, cancellationToken);
        var attempt = new DeliveryAttempt { DeliveryId = delivery.Id, AttemptNumber = previousAttempts + 1 };

        try
        {
            if (string.IsNullOrEmpty(endpoint.SigningSecret))
                throw new InvalidOperationException("endpoint has no signing secret.");

            var client = httpClientFactory.CreateClient("WebhookClient");
            var request = new HttpRequestMessage(HttpMethod.Post, endpoint.Url);

            var payload = webhookEvent.PayloadJson;
            // standard webhooks headers: the id stays the same across retries so receivers can deduplicate
            var messageId = delivery.Id.ToString();
            var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds();

            request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
            request.Headers.Add("webhook-id", messageId);
            request.Headers.Add("webhook-timestamp", timestamp.ToString());
            request.Headers.Add("webhook-signature", StandardWebhookSigner.Sign(endpoint.SigningSecret, messageId, timestamp, payload));
            request.Headers.Add("Event-Id", webhookEvent.IdempotencyKey);

            var startTime = DateTimeOffset.UtcNow;
            using var response = await client.SendAsync(request, cancellationToken);
            attempt.Duration = DateTimeOffset.UtcNow - startTime;

            attempt.HttpStatusCode = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                _circuitBreaker.RecordSuccess(endpoint.Id);
                delivery.MarkDelivered(DateTimeOffset.UtcNow);
            }
            else
            {
                HandleFailure(delivery, endpoint, attempt, $"HTTP {(int)response.StatusCode}", dbContext);
            }
        }
        catch (Exception ex)
        {
            // catch network errors, timeouts and missing secrets
            HandleFailure(delivery, endpoint, attempt, ex.Message, dbContext);
        }

        dbContext.DeliveryAttempts.Add(attempt);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private void HandleFailure(WebhookEngine.Domain.Delivery delivery, Endpoint endpoint, DeliveryAttempt attempt, string error, AppDbContext dbContext)
    {
        attempt.ErrorMessage = error;

        var now = DateTimeOffset.UtcNow;
        _circuitBreaker.RecordFailure(endpoint.Id, now);

        if (delivery.AttemptCount >= _options.MaxAttempts)
        {
            DeadLetter(delivery, error, dbContext);
        }
        else
        {
            delivery.ScheduleRetry(now + RetryPolicy.ComputeDelay(delivery.AttemptCount, _options, Random.Shared));
        }
    }

    private static void DeadLetter(WebhookEngine.Domain.Delivery delivery, string reason, AppDbContext dbContext)
    {
        delivery.DeadLetter();
        dbContext.DeadLetterEntries.Add(new DeadLetterEntry { DeliveryId = delivery.Id, Reason = reason });
    }
}
