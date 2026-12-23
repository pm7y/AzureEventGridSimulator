using System.Collections.Concurrent;
using System.Text;
using Azure;
using Azure.Storage.Queues;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

namespace AzureEventGridSimulator.Domain.Services.Delivery;

/// <summary>
///     Delivers events to Azure Storage Queues.
/// </summary>
public class StorageQueueEventDeliveryService(
    ILogger<StorageQueueEventDeliveryService> logger,
    EventSchemaFormatterFactory formatterFactory
) : IEventDeliveryService, IAsyncDisposable
{
    // Lazy task values guarantee the client (and its CreateIfNotExistsAsync round-trip) is
    // created once per queue even when concurrent deliveries race on the same key.
    private readonly ConcurrentDictionary<string, Lazy<Task<QueueClient>>> _clients = new();

    public ValueTask DisposeAsync()
    {
        // QueueClient doesn't require explicit disposal, but we clear the cache for cleanup
        _clients.Clear();
        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public async Task<DeliveryResult> DeliverAsync(
        PendingDelivery delivery,
        CancellationToken cancellationToken
    )
    {
        if (delivery.Subscriber is not StorageQueueSubscriberSettings subscription)
        {
            return new DeliveryResult(
                false,
                DeliveryOutcome.StorageQueueError,
                ErrorMessage: "Invalid subscriber type for Storage Queue delivery"
            );
        }

        try
        {
            if (subscription.Disabled)
            {
                return new DeliveryResult(
                    false,
                    DeliveryOutcome.StorageQueueError,
                    ErrorMessage: "Subscription is disabled"
                );
            }

            var formatter = formatterFactory.GetFormatter(delivery.DeliverySchema);

            // Serialize the event
            var json = formatter.Serialize(delivery.Event);

            // Get or create the queue client (creates queue if it doesn't exist)
            var client = await GetOrCreateClientAsync(subscription, cancellationToken);

            // Base64 encode the JSON (matches Azure Event Grid behavior)
            var messageText = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));

            // Send the message
            await client.SendMessageAsync(messageText, cancellationToken);

            logger.LogDebug(
                "Event {EventId} sent to Storage Queue '{QueueName}' via subscription '{SubscriberName}'",
                delivery.Event.Id,
                subscription.QueueName,
                subscription.Name
            );

            return new DeliveryResult(true, DeliveryOutcome.Success);
        }
        catch (RequestFailedException ex)
        {
            logger.LogWarning(
                ex,
                "Storage Queue error sending event {EventId} to queue '{QueueName}'",
                delivery.Event.Id,
                subscription.QueueName
            );

            return new DeliveryResult(
                false,
                DeliveryOutcome.StorageQueueError,
                ex.Status,
                ex.Message
            );
        }
        catch (OperationCanceledException)
        {
            return new DeliveryResult(
                false,
                DeliveryOutcome.Cancelled,
                ErrorMessage: "Delivery cancelled"
            );
        }
        catch (Exception ex)
        {
            logger.LogError(
                ex,
                "Unexpected error sending event {EventId} to Storage Queue",
                delivery.Event.Id
            );

            return new DeliveryResult(
                false,
                DeliveryOutcome.StorageQueueError,
                ErrorMessage: ex.Message
            );
        }
    }

    private async Task<QueueClient> GetOrCreateClientAsync(
        StorageQueueSubscriberSettings subscription,
        CancellationToken cancellationToken
    )
    {
        var key = $"{subscription.EffectiveConnectionString}:{subscription.QueueName}";

        var lazyClient = _clients.GetOrAdd(key, _ => new Lazy<Task<QueueClient>>(() =>
            CreateClientAsync(subscription)
        ));

        try
        {
            // Deliveries share the creation, so cancelling one only stops it waiting. Without this,
            // the client's retries hold up shutdown when Azurite isn't running
            return await lazyClient.Value.WaitAsync(cancellationToken);
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            // Don't cache a failed creation (e.g. Azurite not yet running) - evict so the
            // next delivery attempt retries. Remove only our own entry to avoid evicting a
            // newer replacement added by another thread.
            _clients.TryRemove(new KeyValuePair<string, Lazy<Task<QueueClient>>>(key, lazyClient));
            throw;
        }
    }

    private async Task<QueueClient> CreateClientAsync(StorageQueueSubscriberSettings subscription)
    {
        logger.LogDebug(
            "Creating Storage Queue client for subscription '{SubscriberName}' (Queue: '{QueueName}')",
            subscription.Name,
            subscription.QueueName
        );

        var client = new QueueClient(
            subscription.EffectiveConnectionString,
            subscription.QueueName
        );

        // Create the queue if it doesn't exist (useful for local development with Azurite)
        await client.CreateIfNotExistsAsync();

        return client;
    }
}
