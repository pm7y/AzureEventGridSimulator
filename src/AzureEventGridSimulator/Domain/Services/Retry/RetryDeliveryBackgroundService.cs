using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Entities.Dashboard;
using AzureEventGridSimulator.Domain.Services.Dashboard;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

namespace AzureEventGridSimulator.Domain.Services.Retry;

/// <summary>
///     Background service that processes the delivery queue and handles retries.
/// </summary>
public class RetryDeliveryBackgroundService(
    IDeliveryQueue queue,
    HttpEventDeliveryService httpDeliveryService,
    ServiceBusEventDeliveryService serviceBusDeliveryService,
    StorageQueueEventDeliveryService storageQueueDeliveryService,
    EventHubEventDeliveryService eventHubDeliveryService,
    DeadLetterService deadLetterService,
    IEventHistoryService eventHistoryService,
    RetryScheduler retryScheduler,
    TimeProvider timeProvider,
    ILogger<RetryDeliveryBackgroundService> logger
) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    /// <summary>
    ///     The subscribers being delivered to, each with the task doing it. Only the poll loop uses
    ///     this, so it needs no lock.
    /// </summary>
    private readonly Dictionary<(string Topic, string Subscriber), Task> _workers = [];

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Retry delivery background service started");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await StartDueDeliveriesAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown
                break;
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error processing delivery queue");
            }

            try
            {
                await Task.Delay(PollInterval, timeProvider, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Normal shutdown
                break;
            }
        }

        // The delivery services are disposed once the host has stopped, so don't leave one in use
        await WaitForWorkersAsync();

        logger.LogInformation("Retry delivery background service stopped");
    }

    /// <summary>
    ///     Starts processing the deliveries that are due, without waiting for them to finish. Each
    ///     subscriber with something due gets its own worker, so a slow or unreachable subscriber
    ///     never holds up another. A subscriber that still has a worker from an earlier poll is
    ///     skipped: its deliveries stay in the queue until a poll finds that worker finished.
    /// </summary>
    internal async Task StartDueDeliveriesAsync(CancellationToken cancellationToken)
    {
        // Settle which subscribers are busy before reading the queue. If a worker finishing
        // part-way through the read counted as free, the subscriber's earlier deliveries would
        // already have been skipped and its later ones would go out ahead of them
        foreach (var (subscriber, worker) in _workers)
        {
            if (worker.IsCompleted)
            {
                _workers.Remove(subscriber);
            }
        }

        var dueDeliveries = new List<PendingDelivery>();
        await foreach (var delivery in queue.GetDueDeliveriesAsync(cancellationToken))
        {
            if (!_workers.ContainsKey(GetWorkerKey(delivery)))
            {
                dueDeliveries.Add(delivery);
            }
        }

        // GroupBy keeps the due order within each group
        foreach (var group in dueDeliveries.GroupBy(GetWorkerKey))
        {
            // A copy, because a group keeps every other group from the same poll in memory
            var subscriberDeliveries = group.ToList();

            // Take them all off the queue before the worker starts, because it puts a delivery
            // back when it needs a retry
            foreach (var delivery in subscriberDeliveries)
            {
                queue.Remove(delivery.Id);
            }

            // Task.Run, so a delivery that blocks before its first await can't hold up the poll
            _workers[group.Key] = Task.Run(
                () => ProcessInTurnAsync(subscriberDeliveries, cancellationToken),
                CancellationToken.None
            );
        }
    }

    /// <summary>
    ///     Waits for every delivery that has been started to finish. Not safe to call during
    ///     <see cref="StartDueDeliveriesAsync" />.
    /// </summary>
    internal Task WaitForWorkersAsync()
    {
        return Task.WhenAll(_workers.Values);
    }

    private static (string Topic, string Subscriber) GetWorkerKey(PendingDelivery delivery)
    {
        return (delivery.Topic.Name, delivery.Subscriber.Name);
    }

    /// <summary>
    ///     Processes one subscriber's deliveries one at a time, in the order given. An unexpected
    ///     error is logged and doesn't stop the rest. If it's cancelled (at shutdown), the delivery
    ///     in flight finishes or is cut short, and the rest are dropped without being sent (they are
    ///     off the queue, which shutdown discards anyway).
    /// </summary>
    private async Task ProcessInTurnAsync(
        List<PendingDelivery> deliveries,
        CancellationToken cancellationToken
    )
    {
        foreach (var delivery in deliveries)
        {
            // Once cancelled, don't start another delivery: it would go out with a cancelled token
            // and be recorded as a failed attempt, or even dead-lettered, without ever being sent
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                await ProcessDeliveryAsync(delivery, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Normal shutdown
                return;
            }
            catch (Exception ex)
            {
                logger.LogError(
                    ex,
                    "Error processing event {EventId} for subscriber '{SubscriberName}'",
                    delivery.Event.Id,
                    delivery.Subscriber.Name
                );
            }
        }
    }

    /// <summary>
    ///     Processes a single delivery.
    /// </summary>
    internal async Task ProcessDeliveryAsync(
        PendingDelivery delivery,
        CancellationToken cancellationToken
    )
    {
        // Check if event has expired (TTL)
        if (delivery.IsExpired(timeProvider.GetUtcNow()))
        {
            logger.LogWarning(
                "Event {EventId} expired for subscriber '{SubscriberName}'. TTL exceeded",
                delivery.Event.Id,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, DeadLetterReasons.EventTimeToLiveExpired);
            return;
        }

        // Check if max attempts reached
        if (delivery.HasReachedMaxAttempts)
        {
            logger.LogWarning(
                "Event {EventId} reached max delivery attempts ({MaxAttempts}) for subscriber '{SubscriberName}'",
                delivery.Event.Id,
                delivery.EffectiveRetryPolicy.MaxDeliveryAttempts,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, DeadLetterReasons.MaxDeliveryAttemptsExceeded);
            return;
        }

        // Attempt delivery
        var result = await AttemptDeliveryAsync(delivery, cancellationToken);

        // Record the attempt
        delivery.AttemptCount++;
        var attempt = new DeliveryAttempt(
            delivery.AttemptCount,
            result.Outcome,
            timeProvider.GetUtcNow(),
            result.HttpStatusCode,
            result.ErrorMessage
        );
        delivery.Attempts.Add(attempt);

        // Record attempt for dashboard
        eventHistoryService.RecordDeliveryAttempt(
            delivery.Event.Id,
            delivery.Subscriber.Name,
            attempt
        );

        if (result.Success)
        {
            logger.LogDebug(
                "Event {EventId} delivered successfully to '{SubscriberName}' on attempt {Attempt}",
                delivery.Event.Id,
                delivery.Subscriber.Name,
                delivery.AttemptCount
            );
            eventHistoryService.RecordDeliveryCompleted(
                delivery.Event.Id,
                delivery.Subscriber.Name,
                DeliveryStatus.Delivered,
                timeProvider.GetUtcNow()
            );
            return;
        }

        // Handle failure
        await HandleDeliveryFailureAsync(delivery, result, cancellationToken);
    }

    /// <summary>
    ///     Attempts to deliver an event. Each delivery service turns its own failures, exceptions
    ///     included, into a failed <see cref="DeliveryResult" />.
    /// </summary>
    private async Task<DeliveryResult> AttemptDeliveryAsync(
        PendingDelivery delivery,
        CancellationToken cancellationToken
    )
    {
        return delivery.Subscriber switch
        {
            HttpSubscriberSettings => await httpDeliveryService.DeliverAsync(
                delivery,
                cancellationToken
            ),
            ServiceBusSubscriberSettings => await serviceBusDeliveryService.DeliverAsync(
                delivery,
                cancellationToken
            ),
            StorageQueueSubscriberSettings => await storageQueueDeliveryService.DeliverAsync(
                delivery,
                cancellationToken
            ),
            EventHubSubscriberSettings => await eventHubDeliveryService.DeliverAsync(
                delivery,
                cancellationToken
            ),
            _ => new DeliveryResult(
                false,
                DeliveryOutcome.NetworkError,
                ErrorMessage: "Unknown subscriber type"
            ),
        };
    }

    /// <summary>
    ///     Handles a failed delivery attempt.
    /// </summary>
    private async Task HandleDeliveryFailureAsync(
        PendingDelivery delivery,
        DeliveryResult result,
        CancellationToken cancellationToken
    )
    {
        // Check for immediate dead-letter conditions (HTTP 400, 401, 403, 413)
        if (
            result.HttpStatusCode.HasValue
            && retryScheduler.ShouldImmediatelyDeadLetter(result.HttpStatusCode.Value)
        )
        {
            var reason = retryScheduler.GetDeadLetterReasonForStatusCode(
                result.HttpStatusCode.Value
            );

            logger.LogWarning(
                "Event {EventId} immediately dead-lettered due to HTTP {StatusCode} from '{SubscriberName}'",
                delivery.Event.Id,
                result.HttpStatusCode.Value,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, reason);
            return;
        }

        // Check if retry is disabled
        if (!delivery.RetryEnabled)
        {
            logger.LogWarning(
                "Event {EventId} delivery failed and retry is disabled for '{SubscriberName}'. Dead-lettering",
                delivery.Event.Id,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, DeadLetterReasons.RetryDisabledDeliveryFailed);
            return;
        }

        // Check if we've now hit max attempts after this failure
        if (delivery.HasReachedMaxAttempts)
        {
            logger.LogWarning(
                "Event {EventId} reached max delivery attempts after failure for '{SubscriberName}'",
                delivery.Event.Id,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, DeadLetterReasons.MaxDeliveryAttemptsExceeded);
            return;
        }

        // Check if the TTL has already expired (e.g. during a slow attempt). This checks the
        // current time, not whether the TTL would run out before the next retry
        if (delivery.IsExpired(timeProvider.GetUtcNow()))
        {
            logger.LogWarning(
                "Event {EventId} TTL expired during retry for '{SubscriberName}'",
                delivery.Event.Id,
                delivery.Subscriber.Name
            );

            await DeadLetterAsync(delivery, DeadLetterReasons.EventTimeToLiveExpired);
            return;
        }

        // Schedule retry
        delivery.NextAttemptTime = retryScheduler.GetNextRetryTime(
            delivery.AttemptCount,
            result.HttpStatusCode
        );

        queue.RequeueForRetry(delivery);

        logger.LogInformation(
            "Event {EventId} scheduled for retry at {NextAttempt} (attempt {Attempt}/{MaxAttempts}) for '{SubscriberName}'",
            delivery.Event.Id,
            delivery.NextAttemptTime,
            delivery.AttemptCount,
            delivery.EffectiveRetryPolicy.MaxDeliveryAttempts,
            delivery.Subscriber.Name
        );
    }

    /// <summary>
    ///     Writes the delivery to the subscriber's dead-letter folder (when dead-lettering is
    ///     enabled), then records it as dead-lettered for the dashboard.
    /// </summary>
    private async Task DeadLetterAsync(PendingDelivery delivery, string reason)
    {
        await deadLetterService.WriteDeadLetterAsync(delivery, reason);
        eventHistoryService.RecordDeliveryCompleted(
            delivery.Event.Id,
            delivery.Subscriber.Name,
            DeliveryStatus.DeadLettered,
            timeProvider.GetUtcNow()
        );
    }
}
