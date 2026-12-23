using System.Net;
using System.Text;
using System.Text.Json;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Infrastructure;
using AzureEventGridSimulator.Infrastructure.JsonConverters;
using AzureEventGridSimulator.Infrastructure.Mediator;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

namespace AzureEventGridSimulator.Domain.Commands;

// ReSharper disable once UnusedMember.Global
public class ValidateAllSubscriptionsCommandHandler(
    ILogger<ValidateAllSubscriptionsCommandHandler> logger,
    IHttpClientFactory httpClientFactory,
    SimulatorSettings simulatorSettings,
    ValidationIpAddressProvider validationIpAddress,
    SubscriptionValidationRetryService retryService,
    TimeProvider timeProvider
) : IRequestHandler<ValidateAllSubscriptionsCommand>
{
    // Azure's delay between attempts
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);

    /// <summary>
    ///     Makes the first attempt to validate each subscriber, all at the same time, and returns
    ///     when they have all ended. Whatever is left to do after that carries on in the background.
    /// </summary>
    public Task Handle(ValidateAllSubscriptionsCommand request, CancellationToken cancellationToken)
    {
        // Only HTTP subscribers need validation (Service Bus subscribers don't use webhook validation)
        var firstAttempts =
            from topic in simulatorSettings.Topics
            where !topic.Disabled
            from subscriber in topic.Subscribers.HttpSubscribers
            where !subscriber.DisableValidation && !subscriber.Disabled
            select StartValidationAsync(topic, subscriber, cancellationToken);

        return Task.WhenAll(firstAttempts);
    }

    private async Task StartValidationAsync(
        TopicSettings topic,
        HttpSubscriberSettings subscription,
        CancellationToken cancellationToken
    )
    {
        if (!subscription.TrySetValidationStatus(SubscriptionValidationStatus.ValidationEventSent))
        {
            return;
        }

        await AttemptValidationAsync(topic, subscription, isFirstAttempt: true, cancellationToken);

        if (subscription.ValidationStatus != SubscriptionValidationStatus.ValidationSuccessful)
        {
            // Not after the other first attempts, because one of them may take a minute to time out
            retryService.Run(stoppingToken =>
                FinishValidationAsync(topic, subscription, stoppingToken)
            );
        }
    }

    /// <summary>
    ///     Repeats failed attempts, or waits for a manual validation, until the subscriber is
    ///     validated or its validation period ends.
    /// </summary>
    private async Task FinishValidationAsync(
        TopicSettings topic,
        HttpSubscriberSettings subscription,
        CancellationToken stoppingToken
    )
    {
        var timeLeft = subscription.ValidationPeriodEnd - timeProvider.GetUtcNow();
        using var validationPeriod = new CancellationTokenSource(
            timeLeft > TimeSpan.Zero ? timeLeft : TimeSpan.Zero,
            timeProvider
        );
        using var ended = CancellationTokenSource.CreateLinkedTokenSource(
            validationPeriod.Token,
            stoppingToken
        );

        try
        {
            while (
                subscription.ValidationStatus == SubscriptionValidationStatus.ValidationEventSent
            )
            {
                await Task.Delay(RetryDelay, timeProvider, ended.Token);

                // The validation URL may have been called during the delay
                if (
                    subscription.ValidationStatus
                    == SubscriptionValidationStatus.ValidationEventSent
                )
                {
                    await AttemptValidationAsync(
                        topic,
                        subscription,
                        isFirstAttempt: false,
                        ended.Token
                    );
                }
            }

            if (subscription.ValidationStatus == SubscriptionValidationStatus.AwaitingManualAction)
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, timeProvider, ended.Token);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // The simulator is shutting down, so this isn't a failed validation
        }
        catch (OperationCanceledException)
        {
            if (subscription.TrySetValidationStatus(SubscriptionValidationStatus.ValidationFailed))
            {
                logger.LogError(
                    "Gave up on subscriber '{SubscriberName}', which wasn't validated within {ValidationMinutes} minutes. It won't receive any events until the simulator is restarted and validates it.",
                    subscription.Name,
                    HttpSubscriberSettings.ValidationPeriod.TotalMinutes
                );
            }
        }
    }

    /// <summary>
    ///     Sends the validation event once and updates the subscriber's status from the answer. A
    ///     failed attempt leaves the status as it was, and so does a cancelled one.
    /// </summary>
    private async Task AttemptValidationAsync(
        TopicSettings topic,
        HttpSubscriberSettings subscription,
        bool isFirstAttempt,
        CancellationToken cancellationToken
    )
    {
        var validationUrl =
            $"https://{validationIpAddress}:{topic.Port}/validate?id={subscription.ValidationCode}";

        try
        {
            logger.LogDebug(
                "Sending subscription validation event to subscriber '{SubscriberName}'",
                subscription.Name
            );

            var evt = new EventGridEvent
            {
                EventTime = timeProvider.GetUtcNow().ToString("o"),
                DataVersion = "1",
                EventType = "Microsoft.EventGrid.SubscriptionValidationEvent",
                Id = Guid.NewGuid().ToString(),
                Subject = "",
                MetadataVersion = "1",
                Data = new SubscriptionValidationRequest
                {
                    ValidationCode = subscription.ValidationCode,
                    ValidationUrl = validationUrl,
                },
            };

            var json = JsonSerializer.Serialize(
                new[] { evt },
                JsonSerializerOptionsProvider.Indented
            );
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            // Use the named client so its timeout and the optional
            // DangerousAcceptAnyServerCertificateValidator apply
            using var httpClient = httpClientFactory.CreateClient(Constants.HttpClientName);

            // Per-request headers belong on the request message, not the client
            using var request = new HttpRequestMessage(HttpMethod.Post, subscription.Endpoint)
            {
                Content = content,
            };
            request.Headers.Add(Constants.AegEventTypeHeader, Constants.ValidationEventType);
            request.Headers.Add(
                Constants.AegSubscriptionNameHeader,
                subscription.Name.ToUpperInvariant()
            );
            request.Headers.Add(Constants.AegDataVersionHeader, evt.DataVersion);
            request.Headers.Add(Constants.AegMetadataVersionHeader, evt.MetadataVersion);
            // Azure doesn't document a different count for repeated attempts
            request.Headers.Add(Constants.AegDeliveryCountHeader, "0");
            request.AddCustomHeaders(
                subscription,
                SimulatorEvent.FromEventGridEvent(evt),
                checkWellKnownHeaders: false,
                logger
            );

            using var response = await httpClient.SendAsync(request, cancellationToken);

            // Azure accepts no other status, not even another 2xx
            if (response.StatusCode != HttpStatusCode.OK)
            {
                throw new HttpRequestException(
                    $"The subscriber answered with HTTP status {(int)response.StatusCode} instead of 200.",
                    null,
                    response.StatusCode
                );
            }

            if (await HasValidationCodeAsync(response, subscription, cancellationToken))
            {
                if (
                    subscription.TrySetValidationStatus(
                        SubscriptionValidationStatus.ValidationSuccessful
                    )
                )
                {
                    logger.LogInformation(
                        "Successfully validated subscriber '{SubscriberName}'",
                        subscription.Name
                    );
                }
            }
            else if (
                subscription.TrySetValidationStatus(
                    SubscriptionValidationStatus.AwaitingManualAction
                )
            )
            {
                logger.LogWarning(
                    "Subscriber '{SubscriberName}' accepted the validation event but didn't return the validation code. To validate it, open its manual validation url within {ValidationMinutes} minutes of starting the simulator: {ValidationUrl}",
                    subscription.Name,
                    HttpSubscriberSettings.ValidationPeriod.TotalMinutes,
                    validationUrl
                );
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested)
        {
            // The simulator is shutting down or the validation period is over, so the attempt
            // didn't fail. An HttpClient timeout also throws TaskCanceledException, but without
            // cancelling our token, so it still falls through to the catch below.
        }
        catch (Exception ex)
        {
            if (subscription.ValidationStatus == SubscriptionValidationStatus.ValidationSuccessful)
            {
                // The validation URL was called during the attempt
                return;
            }

            if (isFirstAttempt)
            {
                logger.LogError(
                    ex,
                    "Failed to validate subscriber '{SubscriberName}'. The simulator will keep trying every {RetrySeconds} seconds until {ValidationMinutes} minutes after it started. Or you can disable validation for this subscriber via settings, or open its manual validation url: {ValidationUrl}",
                    subscription.Name,
                    RetryDelay.TotalSeconds,
                    HttpSubscriberSettings.ValidationPeriod.TotalMinutes,
                    validationUrl
                );
            }
            else
            {
                logger.LogDebug(
                    ex,
                    "Failed to validate subscriber '{SubscriberName}' again",
                    subscription.Name
                );
            }
        }
    }

    private static async Task<bool> HasValidationCodeAsync(
        HttpResponseMessage response,
        HttpSubscriberSettings subscription,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            var validationResponse = JsonSerializer.Deserialize<SubscriptionValidationResponse>(
                text
            );

            return validationResponse?.ValidationResponse == subscription.ValidationCode;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // The body isn't JSON, or its charset is unknown (InvalidOperationException)
            return false;
        }
    }
}
