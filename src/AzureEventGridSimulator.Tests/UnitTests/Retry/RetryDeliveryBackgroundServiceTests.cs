using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Threading.Channels;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Entities.Dashboard;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Dashboard;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Domain.Services.Retry;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Retry;

/// <summary>
///     Mostly drives the retry and dead-letter state machine one poll at a time through
///     StartDueDeliveriesAsync, so no timers are involved: the fake clock only moves when a test,
///     or the stub HTTP endpoint, moves it. The tests of how polls and deliveries overlap start the
///     service instead, on a clock whose timers only fire when the test says so. The dead-letter
///     reasons are read back from the JSON file the real DeadLetterService writes, and are asserted
///     as literals because they are output.
/// </summary>
[Trait("Category", "unit")]
public sealed class RetryDeliveryBackgroundServiceTests : IAsyncLifetime
{
    private const string EventId = "test-id-123";
    private const string SubscriberName = "TestSubscriber";
    private const string HangingSubscriberName = "HangingSubscriber";
    private const string HangingHost = "hanging.example.com";
    private static readonly DateTimeOffset FixedTime = new(2025, 1, 15, 12, 0, 0, TimeSpan.Zero);

    // How long a test waits for something that should happen straight away
    private static readonly TimeSpan PromptTimeout = TimeSpan.FromSeconds(5);

    private readonly string _deadLetterFolder = Path.Combine(
        Path.GetTempPath(),
        $"retry-loop-tests-{Guid.NewGuid()}"
    );

    private readonly StubHttpMessageHandler _endpoint = new();
    private readonly EventHubEventDeliveryService _eventHub;
    private readonly IEventHistoryService _eventHistory = Substitute.For<IEventHistoryService>();
    private readonly HttpEventDeliveryService _http;
    private readonly HttpClient _httpClient;

    private readonly ILogger<RetryDeliveryBackgroundService> _logger = Substitute.For<
        ILogger<RetryDeliveryBackgroundService>
    >();

    private readonly InMemoryDeliveryQueue _queue;
    private readonly RetryScheduler _retryScheduler;
    private readonly RetryDeliveryBackgroundService _service;
    private readonly ServiceBusEventDeliveryService _serviceBus;
    private readonly StorageQueueEventDeliveryService _storageQueue;
    private readonly FakeTimeProvider _timeProvider = new(FixedTime);
    private bool? _deadLetterFileExistedWhenCompleted;

    public RetryDeliveryBackgroundServiceTests()
    {
        _queue = new InMemoryDeliveryQueue(
            _timeProvider,
            Substitute.For<ILogger<InMemoryDeliveryQueue>>()
        );
        _retryScheduler = new RetryScheduler(_timeProvider);

        // HttpEventDeliveryService over a stub handler, wired as HttpEventDeliveryServiceTests does
        _httpClient = new HttpClient(_endpoint);
        var httpClientFactory = Substitute.For<IHttpClientFactory>();
        httpClientFactory.CreateClient(Arg.Any<string>()).Returns(_httpClient);
        var formatterFactory = new EventSchemaFormatterFactory(
            new EventGridSchemaFormatter(_timeProvider),
            new CloudEventSchemaFormatter()
        );
        var propertyResolver = new DeliveryPropertyResolver();

        _http = new HttpEventDeliveryService(
            httpClientFactory,
            formatterFactory,
            Substitute.For<ILogger<HttpEventDeliveryService>>()
        );
        _serviceBus = new ServiceBusEventDeliveryService(
            Substitute.For<ILogger<ServiceBusEventDeliveryService>>(),
            formatterFactory,
            propertyResolver
        );
        _storageQueue = new StorageQueueEventDeliveryService(
            Substitute.For<ILogger<StorageQueueEventDeliveryService>>(),
            formatterFactory
        );
        _eventHub = new EventHubEventDeliveryService(
            Substitute.For<ILogger<EventHubEventDeliveryService>>(),
            formatterFactory,
            propertyResolver
        );

        // Pins the order: the dead-letter file is written before the dashboard hears about it
        _eventHistory
            .When(h =>
                h.RecordDeliveryCompleted(
                    Arg.Any<string?>(),
                    Arg.Any<string?>(),
                    DeliveryStatus.DeadLettered,
                    Arg.Any<DateTimeOffset>()
                )
            )
            .Do(_ => _deadLetterFileExistedWhenCompleted = DeadLetterFiles().Length > 0);

        _service = CreateService();
    }

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _service.Dispose();
        await _serviceBus.DisposeAsync();
        await _storageQueue.DisposeAsync();
        await _eventHub.DisposeAsync();
        _httpClient.Dispose();
        _endpoint.Dispose();

        if (Directory.Exists(_deadLetterFolder))
        {
            Directory.Delete(_deadLetterFolder, true);
        }
    }

    [Fact]
    public async Task GivenExpiredDelivery_WhenProcessed_ThenDeadLetteredForTtlWithoutAnAttempt()
    {
        var subscriber = CreateHttpSubscriber(
            new RetryPolicySettings { EventTimeToLiveInMinutes = 60 }
        );
        var delivery = CreateDelivery(subscriber, enqueuedTime: FixedTime.AddMinutes(-61));

        await ProcessAsync(delivery);

        var deadLetter = ShouldHaveDeadLettered("EventTimeToLiveExpired");
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(0);
        _endpoint.CallCount.ShouldBe(0);
        _eventHistory.DidNotReceiveWithAnyArgs().RecordDeliveryAttempt(default, default, default!);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} expired for subscriber '{SubscriberName}'. TTL exceeded"
        );
    }

    [Theory]
    [InlineData(3, 3, 3)]
    [InlineData(null, 30, 30)] // No retry policy: the default of 30 applies
    public async Task GivenDeliveryAtMaxAttempts_WhenProcessed_ThenDeadLetteredWithoutAnotherAttempt(
        int? maxDeliveryAttempts,
        int attemptCount,
        int expectedLoggedMaximum
    )
    {
        var retryPolicy = maxDeliveryAttempts is { } max
            ? new RetryPolicySettings { MaxDeliveryAttempts = max }
            : null;
        var delivery = CreateDelivery(CreateHttpSubscriber(retryPolicy), attemptCount);

        await ProcessAsync(delivery);

        var deadLetter = ShouldHaveDeadLettered("MaxDeliveryAttemptsExceeded");
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(attemptCount);
        _endpoint.CallCount.ShouldBe(0);
        _eventHistory.DidNotReceiveWithAnyArgs().RecordDeliveryAttempt(default, default, default!);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} reached max delivery attempts ({expectedLoggedMaximum}) for subscriber '{SubscriberName}'"
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest, "BadRequest")]
    [InlineData(HttpStatusCode.Unauthorized, "Unauthorized")]
    [InlineData(HttpStatusCode.Forbidden, "Forbidden")]
    [InlineData(HttpStatusCode.RequestEntityTooLarge, "PayloadTooLarge")]
    public async Task GivenImmediateDeadLetterStatus_WhenDeliveryFails_ThenDeadLetteredWithoutRetry(
        HttpStatusCode statusCode,
        string expectedReason
    )
    {
        _endpoint.StatusCode = statusCode;
        var delivery = CreateDelivery(CreateHttpSubscriber());

        await ProcessAsync(delivery);

        var deadLetter = ShouldHaveDeadLettered(expectedReason);
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(1);
        deadLetter.GetProperty("lastDeliveryOutcome").GetString().ShouldBe("HttpError");
        deadLetter.GetProperty("lastHttpStatusCode").GetInt32().ShouldBe((int)statusCode);
        _endpoint.CallCount.ShouldBe(1);
        ShouldHaveRecordedAttempt(1, DeliveryOutcome.HttpError, (int)statusCode);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} immediately dead-lettered due to HTTP {(int)statusCode} from '{SubscriberName}'"
        );
    }

    [Fact]
    public async Task GivenImmediateDeadLetterStatusAndRetryDisabled_WhenDeliveryFails_ThenTheStatusReasonWins()
    {
        _endpoint.StatusCode = HttpStatusCode.BadRequest;
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { Enabled = false });

        await ProcessAsync(CreateDelivery(subscriber));

        ShouldHaveDeadLettered("BadRequest");
    }

    [Fact]
    public async Task GivenRetryDisabled_WhenDeliveryFails_ThenDeadLetteredAsRetryDisabled()
    {
        _endpoint.StatusCode = HttpStatusCode.InternalServerError;
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { Enabled = false });

        await ProcessAsync(CreateDelivery(subscriber));

        var deadLetter = ShouldHaveDeadLettered("RetryDisabled_DeliveryFailed");
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(1);
        deadLetter.GetProperty("lastHttpStatusCode").GetInt32().ShouldBe(500);
        _endpoint.CallCount.ShouldBe(1);
        ShouldHaveRecordedAttempt(1, DeliveryOutcome.HttpError, 500);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} delivery failed and retry is disabled for '{SubscriberName}'. Dead-lettering"
        );
    }

    [Fact]
    public async Task GivenLastAllowedAttempt_WhenDeliveryFails_ThenDeadLetteredForMaxAttempts()
    {
        _endpoint.StatusCode = HttpStatusCode.InternalServerError;
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { MaxDeliveryAttempts = 2 });

        await ProcessAsync(CreateDelivery(subscriber, 1));

        var deadLetter = ShouldHaveDeadLettered("MaxDeliveryAttemptsExceeded");
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(2);
        deadLetter.GetProperty("lastHttpStatusCode").GetInt32().ShouldBe(500);
        _endpoint.CallCount.ShouldBe(1);
        ShouldHaveRecordedAttempt(2, DeliveryOutcome.HttpError, 500);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} reached max delivery attempts after failure for '{SubscriberName}'"
        );
    }

    [Fact]
    public async Task GivenTtlRunsOutDuringAnAttempt_WhenDeliveryFails_ThenDeadLetteredForTtl()
    {
        // Not expired when the attempt starts, but the endpoint takes two minutes to fail
        _endpoint.StatusCode = HttpStatusCode.InternalServerError;
        _endpoint.OnSend = () => _timeProvider.Advance(TimeSpan.FromMinutes(2));
        var subscriber = CreateHttpSubscriber(
            new RetryPolicySettings { EventTimeToLiveInMinutes = 60 }
        );
        var delivery = CreateDelivery(subscriber, enqueuedTime: FixedTime.AddMinutes(-59));

        await ProcessAsync(delivery);

        var deadLetter = ShouldHaveDeadLettered("EventTimeToLiveExpired", FixedTime.AddMinutes(2));
        deadLetter.GetProperty("deliveryAttempts").GetInt32().ShouldBe(1);
        _endpoint.CallCount.ShouldBe(1);
        _logger.ShouldHaveLogged(
            LogLevel.Warning,
            $"Event {EventId} TTL expired during retry for '{SubscriberName}'"
        );
    }

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError, 0, 10)]
    [InlineData(HttpStatusCode.InternalServerError, 3, 300)]
    [InlineData(HttpStatusCode.NotFound, 0, 300)]
    [InlineData(HttpStatusCode.RequestTimeout, 0, 120)]
    [InlineData(HttpStatusCode.ServiceUnavailable, 0, 30)]
    public async Task GivenRetryableFailure_WhenProcessed_ThenRequeuedForTheSchedulersNextRetryTime(
        HttpStatusCode statusCode,
        int previousAttempts,
        int expectedDelaySeconds
    )
    {
        _endpoint.StatusCode = statusCode;
        var delivery = CreateDelivery(CreateHttpSubscriber(), previousAttempts);

        await ProcessAsync(delivery);

        var attemptNumber = previousAttempts + 1;
        _queue.Count.ShouldBe(1);
        delivery.AttemptCount.ShouldBe(attemptNumber);
        delivery.NextAttemptTime.ShouldBe(
            _retryScheduler.GetNextRetryTime(attemptNumber, (int)statusCode)
        );
        delivery.NextAttemptTime.ShouldBe(FixedTime.AddSeconds(expectedDelaySeconds));
        DeadLetterFiles().ShouldBeEmpty();
        ShouldHaveRecordedAttempt(attemptNumber, DeliveryOutcome.HttpError, (int)statusCode);
        _eventHistory
            .DidNotReceiveWithAnyArgs()
            .RecordDeliveryCompleted(default, default, default, default);
        _logger.ShouldHaveLogged(
            LogLevel.Information,
            $"(attempt {attemptNumber}/30) for '{SubscriberName}'"
        );
    }

    [Fact]
    public async Task GivenRetryPolicy_WhenRequeued_ThenTheLogShowsThePolicysMaximum()
    {
        _endpoint.StatusCode = HttpStatusCode.InternalServerError;
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { MaxDeliveryAttempts = 5 });

        await ProcessAsync(CreateDelivery(subscriber));

        _queue.Count.ShouldBe(1);
        _logger.ShouldHaveLogged(LogLevel.Information, $"(attempt 1/5) for '{SubscriberName}'");
    }

    [Fact]
    public async Task GivenRequeuedDelivery_WhenTheRetryFallsDue_ThenItIsRedeliveredAndCompleted()
    {
        _endpoint.StatusCode = HttpStatusCode.ServiceUnavailable;
        var delivery = CreateDelivery(CreateHttpSubscriber());
        await ProcessAsync(delivery);

        // Not due yet: another poll at the same time does nothing
        _endpoint.StatusCode = HttpStatusCode.OK;
        await PollAsync();
        _endpoint.CallCount.ShouldBe(1);
        _queue.Count.ShouldBe(1);

        _timeProvider.Advance(TimeSpan.FromSeconds(30));
        await PollAsync();

        _endpoint.CallCount.ShouldBe(2);
        _queue.Count.ShouldBe(0);
        delivery.AttemptCount.ShouldBe(2);
        ShouldHaveRecordedAttempt(2, DeliveryOutcome.Success, 200, FixedTime.AddSeconds(30));
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(
                EventId,
                SubscriberName,
                DeliveryStatus.Delivered,
                FixedTime.AddSeconds(30)
            );
    }

    [Fact]
    public async Task GivenSuccessfulDelivery_WhenProcessed_ThenRecordedAsDelivered()
    {
        _endpoint.StatusCode = HttpStatusCode.OK;
        var delivery = CreateDelivery(CreateHttpSubscriber());

        await ProcessAsync(delivery);

        _endpoint.CallCount.ShouldBe(1);
        _queue.Count.ShouldBe(0);
        delivery.AttemptCount.ShouldBe(1);
        ShouldHaveRecordedAttempt(1, DeliveryOutcome.Success, 200);
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(EventId, SubscriberName, DeliveryStatus.Delivered, FixedTime);
        _eventHistory
            .DidNotReceive()
            .RecordDeliveryCompleted(
                Arg.Any<string?>(),
                Arg.Any<string?>(),
                DeliveryStatus.DeadLettered,
                Arg.Any<DateTimeOffset>()
            );
        DeadLetterFiles().ShouldBeEmpty();
    }

    // Each broker client throws before any network call because there is no connection string,
    // and the failure surfaces as the broker's *Error outcome
    [Theory]
    [InlineData("serviceBus", DeliveryOutcome.ServiceBusError)]
    [InlineData("storageQueue", DeliveryOutcome.StorageQueueError)]
    [InlineData("eventHub", DeliveryOutcome.EventHubError)]
    public async Task GivenBrokerDeliveryThatThrows_WhenProcessed_ThenTheAttemptHasTheBrokerErrorOutcome(
        string subscriberType,
        DeliveryOutcome expectedOutcome
    )
    {
        var retryDisabled = new RetryPolicySettings { Enabled = false };
        ISubscriberSettings subscriber = subscriberType switch
        {
            "serviceBus" => new ServiceBusSubscriberSettings
            {
                Name = SubscriberName,
                Queue = "my-queue",
                RetryPolicy = retryDisabled,
                DeadLetter = DeadLetterToTempFolder(),
            },
            "storageQueue" => new StorageQueueSubscriberSettings
            {
                Name = SubscriberName,
                QueueName = "my-queue",
                RetryPolicy = retryDisabled,
                DeadLetter = DeadLetterToTempFolder(),
            },
            _ => new EventHubSubscriberSettings
            {
                Name = SubscriberName,
                EventHubName = "my-event-hub",
                RetryPolicy = retryDisabled,
                DeadLetter = DeadLetterToTempFolder(),
            },
        };

        await ProcessAsync(CreateDelivery(subscriber));

        _eventHistory
            .Received(1)
            .RecordDeliveryAttempt(
                EventId,
                SubscriberName,
                Arg.Is<DeliveryAttempt>(a =>
                    a.AttemptNumber == 1
                    && a.Outcome == expectedOutcome
                    && a.HttpStatusCode == null
                    && !string.IsNullOrWhiteSpace(a.ErrorMessage)
                )
            );
        var deadLetter = ShouldHaveDeadLettered("RetryDisabled_DeliveryFailed");
        deadLetter
            .GetProperty("lastDeliveryOutcome")
            .GetString()
            .ShouldBe(expectedOutcome.ToString());
        deadLetter.TryGetProperty("lastHttpStatusCode", out _).ShouldBeFalse();
        _endpoint.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task GivenUnknownSubscriberType_WhenProcessed_ThenTheAttemptIsANetworkErrorAndIsRetried()
    {
        var delivery = CreateDelivery(new UnknownSubscriberSettings());

        await ProcessAsync(delivery);

        _eventHistory
            .Received(1)
            .RecordDeliveryAttempt(
                EventId,
                SubscriberName,
                Arg.Is<DeliveryAttempt>(a =>
                    a.Outcome == DeliveryOutcome.NetworkError
                    && a.ErrorMessage == "Unknown subscriber type"
                    && a.HttpStatusCode == null
                )
            );
        _queue.Count.ShouldBe(1);
        delivery.NextAttemptTime.ShouldBe(FixedTime.AddSeconds(10));
        _endpoint.CallCount.ShouldBe(0);
    }

    [Fact]
    public async Task GivenDeadLetteringDisabled_WhenDeadLettered_ThenCompletionIsRecordedWithoutAFile()
    {
        _endpoint.StatusCode = HttpStatusCode.BadRequest;
        var subscriber = CreateHttpSubscriber(deadLetter: false);

        await ProcessAsync(CreateDelivery(subscriber));

        DeadLetterFiles().ShouldBeEmpty();
        _queue.Count.ShouldBe(0);
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(
                EventId,
                SubscriberName,
                DeliveryStatus.DeadLettered,
                FixedTime
            );
    }

    [Fact]
    public async Task GivenDeliveryNotYetDue_WhenProcessed_ThenItIsLeftInTheQueue()
    {
        var delivery = CreateDelivery(CreateHttpSubscriber());
        delivery.NextAttemptTime = FixedTime.AddSeconds(1);

        await ProcessAsync(delivery);

        _queue.Count.ShouldBe(1);
        delivery.AttemptCount.ShouldBe(0);
        _endpoint.CallCount.ShouldBe(0);
        _eventHistory.ReceivedCalls().ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenASubscriberThatNeverResponds_WhenAnotherSubscribersDeliveryIsDue_ThenItIsDeliveredWithoutWaiting()
    {
        var hangingRequestSent = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var releaseHangingRequest = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _endpoint.OnSendAsync = async (request, cancellationToken) =>
        {
            if (request.RequestUri?.Host == HangingHost)
            {
                hangingRequestSent.TrySetResult();
                await releaseHangingRequest.Task.WaitAsync(cancellationToken);
            }
        };
        var healthyDelivered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _eventHistory
            .When(h =>
                h.RecordDeliveryCompleted(
                    EventId,
                    SubscriberName,
                    DeliveryStatus.Delivered,
                    Arg.Any<DateTimeOffset>()
                )
            )
            .Do(_ => healthyDelivered.TrySetResult());

        // The hanging subscriber's delivery falls due first, so a single loop over every due
        // delivery would reach it first and wait on it
        var hanging = CreateHttpSubscriber(
            name: HangingSubscriberName,
            endpoint: $"https://{HangingHost}/webhook"
        );
        _queue.Enqueue(CreateDelivery(hanging, nextAttemptTime: FixedTime.AddSeconds(-1)));
        _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));

        try
        {
            // The poll doesn't wait for the hanging subscriber either
            await _service.StartDueDeliveriesAsync(CancellationToken.None).WaitAsync(PromptTimeout);
            await hangingRequestSent.Task.WaitAsync(PromptTimeout);
            await healthyDelivered.Task.WaitAsync(PromptTimeout);
        }
        finally
        {
            releaseHangingRequest.TrySetResult();
        }

        await _service.WaitForWorkersAsync();

        _endpoint.CallCount.ShouldBe(2);
        _queue.Count.ShouldBe(0);
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(
                EventId,
                HangingSubscriberName,
                DeliveryStatus.Delivered,
                FixedTime
            );
    }

    [Fact]
    public async Task GivenSeveralDeliveriesForOneSubscriber_WhenDue_ThenTheyAreSentOneAtATimeInDueOrder()
    {
        var inFlight = 0;
        var maxInFlight = 0;
        var sentEventIds = new ConcurrentQueue<string>();
        _endpoint.OnSendAsync = async (request, cancellationToken) =>
        {
            InterlockedMax(ref maxInFlight, Interlocked.Increment(ref inFlight));

            sentEventIds.Enqueue(await ReadEventIdAsync(request, cancellationToken));

            // Long enough for an overlapping send to the same subscriber to show up
            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
            Interlocked.Decrement(ref inFlight);
        };
        var subscriber = CreateHttpSubscriber();

        // Queued in the reverse of the order they fall due
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "third", nextAttemptTime: FixedTime.AddSeconds(-1))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "second", nextAttemptTime: FixedTime.AddSeconds(-2))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "first", nextAttemptTime: FixedTime.AddSeconds(-3))
        );

        await PollAsync();

        sentEventIds.ShouldBe(["first", "second", "third"]);
        maxInFlight.ShouldBe(1);
        _queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task GivenShutdownStartsDuringADelivery_WhenTheSubscriberHasMoreDue_ThenTheyAreNotSentOrDeadLettered()
    {
        // Shutdown starts while the first delivery is in flight, and the endpoint gives up on
        // the request as a real one would. Retry is disabled, so any delivery that fails
        // because of the cancellation is dead-lettered straight away
        using var shutdown = new CancellationTokenSource();
        _endpoint.OnSendAsync = (_, cancellationToken) =>
        {
            shutdown.Cancel();
            cancellationToken.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        };
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { Enabled = false });
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "first", nextAttemptTime: FixedTime.AddSeconds(-3))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "second", nextAttemptTime: FixedTime.AddSeconds(-2))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "third", nextAttemptTime: FixedTime.AddSeconds(-1))
        );

        await PollAsync(shutdown.Token);

        // Only the delivery in flight when the shutdown started was attempted, and so only it
        // was dead-lettered
        _endpoint.CallCount.ShouldBe(1);
        _eventHistory.ReceivedWithAnyArgs(1).RecordDeliveryAttempt(default, default, default!);
        Path.GetFileName(DeadLetterFiles().ShouldHaveSingleItem()).ShouldEndWith("_first.json");
    }

    [Fact]
    public async Task GivenOneSubscribersDeliveryThrows_WhenProcessed_ThenTheErrorIsLoggedAndOtherSubscribersAreStillDeliveredTo()
    {
        const string brokenSubscriberName = "BrokenSubscriber";
        _eventHistory
            .When(h =>
                h.RecordDeliveryAttempt(EventId, brokenSubscriberName, Arg.Any<DeliveryAttempt>())
            )
            .Do(_ => throw new InvalidOperationException("The dashboard store is broken"));
        var broken = CreateHttpSubscriber(name: brokenSubscriberName);

        // The broken subscriber's delivery falls due first
        _queue.Enqueue(CreateDelivery(broken, nextAttemptTime: FixedTime.AddSeconds(-1)));
        _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));

        await PollAsync();

        _endpoint.CallCount.ShouldBe(2);
        _queue.Count.ShouldBe(0);
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(EventId, SubscriberName, DeliveryStatus.Delivered, FixedTime);
        _logger.ShouldHaveLogged(
            LogLevel.Error,
            $"Error processing event {EventId} for subscriber '{brokenSubscriberName}'"
        );
    }

    [Theory]
    [InlineData(SubscriberName, "TestTopic")]
    [InlineData(SubscriberName, "AnotherTopic")]
    [InlineData(HangingSubscriberName, "AnotherTopic")] // Only the topic tells the two apart
    public async Task GivenASubscriberHangsMidDelivery_WhenAnotherSubscribersDeliveryFallsDueLater_ThenItIsDeliveredDuringTheHang(
        string healthySubscriberName,
        string healthyTopicName
    )
    {
        var hold = new RequestHold();
        _endpoint.OnSendAsync = (request, cancellationToken) =>
            request.RequestUri?.Host == HangingHost
                ? hold.HoldAsync(cancellationToken)
                : Task.CompletedTask;
        var healthyDelivered = WhenDelivered(healthySubscriberName, "healthy");
        var lastHangingDelivered = WhenDelivered(HangingSubscriberName, "hanging-2");
        var hanging = CreateHttpSubscriber(
            name: HangingSubscriberName,
            endpoint: $"https://{HangingHost}/webhook"
        );
        _queue.Enqueue(
            CreateDelivery(hanging, eventId: "hanging-1", nextAttemptTime: FixedTime.AddSeconds(-2))
        );
        _queue.Enqueue(
            CreateDelivery(hanging, eventId: "hanging-2", nextAttemptTime: FixedTime.AddSeconds(-1))
        );

        var clock = new SteppedTimeProvider(FixedTime);
        using var service = CreateService(clock);
        await service.StartAsync(CancellationToken.None);
        try
        {
            await hold.ExpectedRequestsHeld;

            // Only queued once the hang has started, so it's a later poll that has to pick it up
            _queue.Enqueue(
                CreateDelivery(
                    CreateHttpSubscriber(name: healthySubscriberName),
                    eventId: "healthy",
                    topicName: healthyTopicName
                )
            );
            await clock.StartNextPollAsync();
            await healthyDelivered.WaitAsync(PromptTimeout);

            // The hanging subscriber's second delivery is still waiting its turn
            _endpoint.CallCount.ShouldBe(2);

            hold.Release();
            await lastHangingDelivered.WaitAsync(PromptTimeout);
        }
        finally
        {
            hold.Release();
            await service.StopAsync(CancellationToken.None);
        }

        _endpoint.CallCount.ShouldBe(3);
        _queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task GivenManySubscribersHang_WhenAnotherSubscribersDeliveryFallsDueLater_ThenItIsStillDelivered()
    {
        const int hangingSubscribers = 20;
        var hold = new RequestHold(hangingSubscribers);
        _endpoint.OnSendAsync = (request, cancellationToken) =>
            request.RequestUri?.Host == HangingHost
                ? hold.HoldAsync(cancellationToken)
                : Task.CompletedTask;
        var healthyDelivered = WhenDelivered(SubscriberName);
        for (var i = 0; i < hangingSubscribers; i++)
        {
            var hanging = CreateHttpSubscriber(
                name: $"{HangingSubscriberName}{i}",
                endpoint: $"https://{HangingHost}/webhook"
            );
            _queue.Enqueue(CreateDelivery(hanging));
        }

        var clock = new SteppedTimeProvider(FixedTime);
        using var service = CreateService(clock);
        await service.StartAsync(CancellationToken.None);
        try
        {
            await hold.ExpectedRequestsHeld;

            _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));
            await clock.StartNextPollAsync();
            await healthyDelivered.WaitAsync(PromptTimeout);
        }
        finally
        {
            hold.Release();
            await service.StopAsync(CancellationToken.None);
        }

        _endpoint.CallCount.ShouldBe(hangingSubscribers + 1);
    }

    [Fact]
    public async Task GivenASubscriberIsHanging_WhenTheServiceStops_ThenItStopsPromptlyWithoutSendingOrDeadLetteringTheRest()
    {
        var hold = new RequestHold();
        _endpoint.OnSendAsync = (_, cancellationToken) => hold.HoldAsync(cancellationToken);

        // Retry is disabled, so any delivery that fails because of the shutdown is dead-lettered
        // straight away
        var subscriber = CreateHttpSubscriber(new RetryPolicySettings { Enabled = false });
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "first", nextAttemptTime: FixedTime.AddSeconds(-2))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "second", nextAttemptTime: FixedTime.AddSeconds(-1))
        );

        var clock = new SteppedTimeProvider(FixedTime);
        using var service = CreateService(clock);
        await service.StartAsync(CancellationToken.None);
        await hold.ExpectedRequestsHeld;

        // Falls due while the subscriber is busy, and is seen by a poll before the shutdown
        _queue.Enqueue(CreateDelivery(subscriber, eventId: "third"));
        await clock.StartNextPollAsync();
        await clock.NextTimerAsync();

        await service.StopAsync(CancellationToken.None).WaitAsync(PromptTimeout);

        // Only the delivery in flight at shutdown was attempted, and so only it was dead-lettered
        _endpoint.CallCount.ShouldBe(1);
        _eventHistory.ReceivedWithAnyArgs(1).RecordDeliveryAttempt(default, default, default!);
        Path.GetFileName(DeadLetterFiles().ShouldHaveSingleItem()).ShouldEndWith("_first.json");
    }

    [Fact]
    public async Task GivenADeliveryThatIgnoresCancellation_WhenTheServiceStops_ThenItWaitsForTheDeliveryToFinish()
    {
        var hold = new RequestHold();
        _endpoint.OnSendAsync = (_, _) => hold.HoldAsync(CancellationToken.None);
        _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));

        using var service = CreateService(new SteppedTimeProvider(FixedTime));
        await service.StartAsync(CancellationToken.None);
        Task stop;
        try
        {
            await hold.ExpectedRequestsHeld;
            stop = service.StopAsync(CancellationToken.None);

            // The delivery services are disposed after this, so it mustn't end with one in use
            await Should.ThrowAsync<TimeoutException>(() =>
                stop.WaitAsync(TimeSpan.FromMilliseconds(200))
            );
        }
        finally
        {
            hold.Release();
        }

        await stop.WaitAsync(PromptTimeout);
        _eventHistory.ReceivedWithAnyArgs(1).RecordDeliveryAttempt(default, default, default!);
    }

    [Fact]
    public async Task GivenABusySubscriber_WhenMoreDeliveriesFallDue_ThenTheyWaitAndGoOutOneAtATimeInDueOrder()
    {
        var hold = new RequestHold();
        var inFlight = 0;
        var maxInFlight = 0;
        var sentEventIds = new ConcurrentQueue<string>();
        _endpoint.OnSendAsync = async (request, cancellationToken) =>
        {
            InterlockedMax(ref maxInFlight, Interlocked.Increment(ref inFlight));
            sentEventIds.Enqueue(await ReadEventIdAsync(request, cancellationToken));
            await hold.HoldAsync(cancellationToken);
            Interlocked.Decrement(ref inFlight);
        };
        var subscriber = CreateHttpSubscriber();

        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "first", nextAttemptTime: FixedTime.AddSeconds(-3))
        );
        await _service.StartDueDeliveriesAsync(CancellationToken.None).WaitAsync(PromptTimeout);
        try
        {
            await hold.ExpectedRequestsHeld;

            // Queued in the reverse of the order they fall due
            _queue.Enqueue(
                CreateDelivery(
                    subscriber,
                    eventId: "third",
                    nextAttemptTime: FixedTime.AddSeconds(-1)
                )
            );
            await _service.StartDueDeliveriesAsync(CancellationToken.None);
            _queue.Enqueue(
                CreateDelivery(
                    subscriber,
                    eventId: "second",
                    nextAttemptTime: FixedTime.AddSeconds(-2)
                )
            );
            await _service.StartDueDeliveriesAsync(CancellationToken.None);

            // Neither poll took them off the queue, so nothing is about to send them
            _queue.Count.ShouldBe(2);
            sentEventIds.ShouldBe(["first"]);
        }
        finally
        {
            hold.Release();
        }

        await _service.WaitForWorkersAsync();
        await PollAsync();

        sentEventIds.ShouldBe(["first", "second", "third"]);
        maxInFlight.ShouldBe(1);
        _queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task GivenABusySubscriberRequeuesARetryAndFinishesDuringAPoll_WhenMoreAreDue_ThenEachIsSentOnceAndInOrder()
    {
        var hold = new RequestHold();
        var sentEventIds = new ConcurrentQueue<string>();
        _endpoint.StatusCode = HttpStatusCode.InternalServerError;
        _endpoint.OnSendAsync = async (request, cancellationToken) =>
        {
            sentEventIds.Enqueue(await ReadEventIdAsync(request, cancellationToken));
            await hold.HoldAsync(cancellationToken);
        };
        var queue = new InterruptibleDeliveryQueue(_queue);
        using var service = CreateService(queue: queue);
        var subscriber = CreateHttpSubscriber();

        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "first", nextAttemptTime: FixedTime.AddSeconds(-3))
        );
        await service.StartDueDeliveriesAsync(CancellationToken.None).WaitAsync(PromptTimeout);
        await hold.ExpectedRequestsHeld;

        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "second", nextAttemptTime: FixedTime.AddSeconds(-2))
        );
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "third", nextAttemptTime: FixedTime.AddSeconds(-1))
        );

        // The first delivery fails, is requeued and leaves the subscriber free, all after this
        // poll has looked at the second delivery and before it looks at the third
        queue.AfterFirstDueDelivery = async () =>
        {
            hold.Release();
            await service.WaitForWorkersAsync();
            _endpoint.StatusCode = HttpStatusCode.OK;
        };
        await service.StartDueDeliveriesAsync(CancellationToken.None);
        queue.AfterFirstDueDelivery = null;
        await service.WaitForWorkersAsync();

        await service.StartDueDeliveriesAsync(CancellationToken.None);
        await service.WaitForWorkersAsync();
        sentEventIds.ShouldBe(["first", "second", "third"]);
        _queue.Count.ShouldBe(1);

        _timeProvider.Advance(TimeSpan.FromSeconds(10));
        await service.StartDueDeliveriesAsync(CancellationToken.None);
        await service.WaitForWorkersAsync();
        sentEventIds.ShouldBe(["first", "second", "third", "first"]);
        _queue.Count.ShouldBe(0);
    }

    [Fact]
    public async Task GivenADeliveryIsDue_WhenAPollStartsIt_ThenItIsOffTheQueueBeforeItIsSent()
    {
        // If it were sent first, a retry it put back on the queue could be removed by mistake
        var sentBeforeRemoval = false;
        var queue = new InterruptibleDeliveryQueue(_queue)
        {
            // Long enough for a delivery that was started too soon to show up
            BeforeRemove = () =>
                sentBeforeRemoval = SpinWait.SpinUntil(() => _endpoint.CallCount > 0, 200),
        };
        using var service = CreateService(queue: queue);
        _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));

        await service.StartDueDeliveriesAsync(CancellationToken.None);
        await service.WaitForWorkersAsync();

        sentBeforeRemoval.ShouldBeFalse();
        _endpoint.CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task GivenADeliveryBlocksItsThread_WhenAPollStartsIt_ThenThePollStillFinishes()
    {
        using var release = new ManualResetEventSlim();
        _endpoint.OnSend = release.Wait;
        _queue.Enqueue(CreateDelivery(CreateHttpSubscriber()));

        try
        {
            // On another thread, so that a poll that gets blocked fails the test instead of
            // hanging it
            await Task.Run(() => _service.StartDueDeliveriesAsync(CancellationToken.None))
                .WaitAsync(PromptTimeout);
        }
        finally
        {
            release.Set();
        }

        await _service.WaitForWorkersAsync();
        _endpoint.CallCount.ShouldBe(1);
    }

    [Fact]
    public async Task GivenADeliveryThrows_WhenTheSameSubscriberHasMoreDue_ThenTheErrorIsLoggedAndTheRestAreStillDelivered()
    {
        _eventHistory
            .When(h =>
                h.RecordDeliveryAttempt("broken", SubscriberName, Arg.Any<DeliveryAttempt>())
            )
            .Do(_ => throw new InvalidOperationException("The dashboard store is broken"));
        var subscriber = CreateHttpSubscriber();
        _queue.Enqueue(
            CreateDelivery(subscriber, eventId: "broken", nextAttemptTime: FixedTime.AddSeconds(-1))
        );
        _queue.Enqueue(CreateDelivery(subscriber, eventId: "same-poll"));
        await PollAsync();

        _queue.Enqueue(CreateDelivery(subscriber, eventId: "later-poll"));
        await PollAsync();

        _logger.ShouldHaveLogged(
            LogLevel.Error,
            $"Error processing event broken for subscriber '{SubscriberName}'"
        );
        foreach (var eventId in new[] { "same-poll", "later-poll" })
        {
            _eventHistory
                .Received(1)
                .RecordDeliveryCompleted(
                    eventId,
                    SubscriberName,
                    DeliveryStatus.Delivered,
                    FixedTime
                );
        }
    }

    [Fact]
    public async Task GivenTheServiceIsRunning_WhenAPollFinishes_ThenTheOneSecondWaitIsTimedByTheInjectedClock()
    {
        var clock = new SteppedTimeProvider(FixedTime);
        using var service = CreateService(clock);

        await service.StartAsync(CancellationToken.None);
        try
        {
            var timer = await clock.NextTimerAsync();

            timer.DueTime.ShouldBe(TimeSpan.FromSeconds(1));
        }
        finally
        {
            await service.StopAsync(CancellationToken.None);
        }
    }

    private RetryDeliveryBackgroundService CreateService(
        TimeProvider? timeProvider = null,
        IDeliveryQueue? queue = null
    )
    {
        return new RetryDeliveryBackgroundService(
            queue ?? _queue,
            _http,
            _serviceBus,
            _storageQueue,
            _eventHub,
            new DeadLetterService(Substitute.For<ILogger<DeadLetterService>>()),
            _eventHistory,
            _retryScheduler,
            timeProvider ?? _timeProvider,
            _logger
        );
    }

    private async Task ProcessAsync(PendingDelivery delivery)
    {
        _queue.Enqueue(delivery);
        await PollAsync();
    }

    // One poll, and everything it starts
    private async Task PollAsync(CancellationToken cancellationToken = default)
    {
        await _service.StartDueDeliveriesAsync(cancellationToken);
        await _service.WaitForWorkersAsync();
    }

    // Call this before the service starts: a substitute can't safely be set up while it's in use
    private Task WhenDelivered(string subscriberName, string eventId = EventId)
    {
        var delivered = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _eventHistory
            .When(h =>
                h.RecordDeliveryCompleted(
                    eventId,
                    subscriberName,
                    DeliveryStatus.Delivered,
                    Arg.Any<DateTimeOffset>()
                )
            )
            .Do(_ => delivered.TrySetResult());
        return delivered.Task;
    }

    private static async Task<string> ReadEventIdAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken
    )
    {
        var body = await request.Content!.ReadAsStringAsync(cancellationToken);
        using var document = JsonDocument.Parse(body);
        return document.RootElement[0].GetProperty("id").GetString()!;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        var current = Volatile.Read(ref target);
        while (value > current)
        {
            var seen = Interlocked.CompareExchange(ref target, value, current);
            if (seen == current)
            {
                return;
            }

            current = seen;
        }
    }

    private DeadLetterSettings DeadLetterToTempFolder()
    {
        return new DeadLetterSettings { Enabled = true, FolderPath = _deadLetterFolder };
    }

    private HttpSubscriberSettings CreateHttpSubscriber(
        RetryPolicySettings? retryPolicy = null,
        bool deadLetter = true,
        string name = SubscriberName,
        string endpoint = "https://example.com/webhook"
    )
    {
        return new HttpSubscriberSettings
        {
            Name = name,
            Endpoint = endpoint,
            DisableValidation = true,
            ValidationStatus = SubscriptionValidationStatus.ValidationSuccessful,
            RetryPolicy = retryPolicy,
            DeadLetter = deadLetter ? DeadLetterToTempFolder() : null,
        };
    }

    // Stamps both times from the fake clock, as SendNotificationEventsToSubscriberCommandHandler
    // does, so the delivery is due now and its TTL is measured against the fake clock
    private static PendingDelivery CreateDelivery(
        ISubscriberSettings subscriber,
        int attemptCount = 0,
        DateTimeOffset? enqueuedTime = null,
        string eventId = EventId,
        DateTimeOffset? nextAttemptTime = null,
        string topicName = "TestTopic"
    )
    {
        return new PendingDelivery
        {
            Event = TestHelpers.CreateSimulatorEventFromEventGrid(id: eventId),
            Subscriber = subscriber,
            Topic = TestHelpers.CreateValidTopicSettings(topicName),
            InputSchema = EventSchema.EventGridSchema,
            EnqueuedTime = enqueuedTime ?? FixedTime,
            NextAttemptTime = nextAttemptTime ?? FixedTime,
            AttemptCount = attemptCount,
        };
    }

    private string[] DeadLetterFiles()
    {
        return Directory.Exists(_deadLetterFolder)
            ? Directory.GetFiles(_deadLetterFolder, "*.json", SearchOption.AllDirectories)
            : [];
    }

    private JsonElement ShouldHaveDeadLettered(
        string expectedReason,
        DateTimeOffset? expectedCompletedAt = null
    )
    {
        var file = DeadLetterFiles().ShouldHaveSingleItem();
        using var document = JsonDocument.Parse(File.ReadAllText(file));
        var deadLetter = document.RootElement.Clone();

        deadLetter.GetProperty("deadLetterReason").GetString().ShouldBe(expectedReason);
        _eventHistory
            .Received(1)
            .RecordDeliveryCompleted(
                EventId,
                SubscriberName,
                DeliveryStatus.DeadLettered,
                expectedCompletedAt ?? FixedTime
            );
        _deadLetterFileExistedWhenCompleted.ShouldBe(true);
        _queue.Count.ShouldBe(0);

        return deadLetter;
    }

    private void ShouldHaveRecordedAttempt(
        int attemptNumber,
        DeliveryOutcome outcome,
        int httpStatusCode,
        DateTimeOffset? attemptTime = null
    )
    {
        _eventHistory
            .Received(1)
            .RecordDeliveryAttempt(
                EventId,
                SubscriberName,
                new DeliveryAttempt(
                    attemptNumber,
                    outcome,
                    attemptTime ?? FixedTime,
                    httpStatusCode,
                    outcome == DeliveryOutcome.Success
                        ? null
                        : ((HttpStatusCode)httpStatusCode).ToString()
                )
            );
    }

    /// <summary>
    ///     An HTTP endpoint that answers every request with <see cref="StatusCode" />, after running
    ///     <see cref="OnSend" /> (which can move the fake clock to simulate a slow endpoint) and
    ///     <see cref="OnSendAsync" /> (which can hold a request up). Requests to different
    ///     subscribers can arrive concurrently.
    /// </summary>
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private int _callCount;

        public HttpStatusCode StatusCode { get; set; } = HttpStatusCode.OK;

        public Action? OnSend { get; set; }

        public Func<HttpRequestMessage, CancellationToken, Task>? OnSendAsync { get; set; }

        public int CallCount => Volatile.Read(ref _callCount);

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            Interlocked.Increment(ref _callCount);
            OnSend?.Invoke();

            if (OnSendAsync is { } onSendAsync)
            {
                await onSendAsync(request, cancellationToken);
            }

            return new HttpResponseMessage(StatusCode)
            {
                Content = new StringContent(""),
                ReasonPhrase = StatusCode.ToString(),
            };
        }
    }

    /// <summary>
    ///     A clock that stands still and whose timers only fire when a test fires them, so the
    ///     service's wait between polls lasts until the test ends it.
    /// </summary>
    private sealed class SteppedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        private readonly Channel<SteppedTimer> _timers = Channel.CreateUnbounded<SteppedTimer>();

        /// <summary>
        ///     Waits for the service to start its next wait between polls, which it only does once
        ///     the poll before it has finished.
        /// </summary>
        public Task<SteppedTimer> NextTimerAsync()
        {
            return _timers.Reader.ReadAsync().AsTask().WaitAsync(PromptTimeout);
        }

        /// <summary>
        ///     Lets the service finish the poll it's on, then start another.
        /// </summary>
        public async Task StartNextPollAsync()
        {
            (await NextTimerAsync()).Fire();
        }

        public override DateTimeOffset GetUtcNow()
        {
            return now;
        }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            var timer = new SteppedTimer(callback, state, dueTime);
            _timers.Writer.TryWrite(timer);
            return timer;
        }
    }

    private sealed class SteppedTimer(TimerCallback callback, object? state, TimeSpan dueTime)
        : ITimer
    {
        public TimeSpan DueTime => dueTime;

        // On the thread pool, like a real timer, so the poll doesn't run on the test's thread
        public void Fire()
        {
            ThreadPool.QueueUserWorkItem(_ => callback(state));
        }

        public bool Change(TimeSpan newDueTime, TimeSpan period)
        {
            return true;
        }

        public void Dispose() { }

        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    ///     Holds up requests until they are released or, as with a real HTTP request, cancelled.
    /// </summary>
    private sealed class RequestHold(int expectedRequests = 1)
    {
        private readonly TaskCompletionSource _expectedRequestsHeld = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        private readonly TaskCompletionSource _released = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        private int _held;

        public Task ExpectedRequestsHeld => _expectedRequestsHeld.Task.WaitAsync(PromptTimeout);

        public async Task HoldAsync(CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _held) == expectedRequests)
            {
                _expectedRequestsHeld.TrySetResult();
            }

            await _released.Task.WaitAsync(cancellationToken);
        }

        public void Release()
        {
            _released.TrySetResult();
        }
    }

    /// <summary>
    ///     The real queue, but a test can make something happen part-way through a poll.
    /// </summary>
    private sealed class InterruptibleDeliveryQueue(IDeliveryQueue inner) : IDeliveryQueue
    {
        public Func<Task>? AfterFirstDueDelivery { get; set; }

        public Action? BeforeRemove { get; init; }

        public int Count => inner.Count;

        public void Enqueue(PendingDelivery delivery)
        {
            inner.Enqueue(delivery);
        }

        public bool Remove(string deliveryId)
        {
            BeforeRemove?.Invoke();
            return inner.Remove(deliveryId);
        }

        public void RequeueForRetry(PendingDelivery delivery)
        {
            inner.RequeueForRetry(delivery);
        }

        public async IAsyncEnumerable<PendingDelivery> GetDueDeliveriesAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default
        )
        {
            var isFirst = true;
            await foreach (var delivery in inner.GetDueDeliveriesAsync(cancellationToken))
            {
                yield return delivery;

                if (isFirst && AfterFirstDueDelivery is { } afterFirstDueDelivery)
                {
                    await afterFirstDueDelivery();
                }

                isFirst = false;
            }
        }
    }

    /// <summary>
    ///     A subscriber type the retry loop has no delivery service for.
    /// </summary>
    private sealed class UnknownSubscriberSettings : ISubscriberSettings
    {
        public string Name => SubscriberName;

        public FilterSetting? Filter => null;

        public bool Disabled => false;

        public EventSchema? DeliverySchema => null;

        public string SubscriberType => "unknown";

        public RetryPolicySettings? RetryPolicy => null;

        public DeadLetterSettings? DeadLetter => null;

        public void Validate() { }
    }
}
