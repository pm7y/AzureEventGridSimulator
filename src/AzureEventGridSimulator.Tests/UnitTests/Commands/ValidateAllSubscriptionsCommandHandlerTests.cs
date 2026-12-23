using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Domain.Commands;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Infrastructure;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Commands;

/// <summary>
///     Covers the startup handshake that decides whether HTTP subscribers ever
///     receive events: the outgoing SubscriptionValidation request, each way it
///     can fail, the retries, the wait for a manual validation, and which
///     subscribers are skipped.
/// </summary>
[Trait("Category", "unit")]
public sealed class ValidateAllSubscriptionsCommandHandlerTests : IAsyncLifetime
{
    private const string ValidationHost = "10.0.0.5";
    private const int TopicPort = 60101;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan ValidationPeriod = TimeSpan.FromMinutes(10);

    // Every subscriber here is created at this time, when _clock also starts
    private static readonly DateTimeOffset StartTime = new(2025, 1, 15, 10, 30, 0, TimeSpan.Zero);

    private readonly ManualClock _clock = new(StartTime);
    private readonly CancellationTokenSource _shutdown = new();
    private readonly SubscriptionValidationRetryService _retryService;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<ValidateAllSubscriptionsCommandHandler> _logger;
    private readonly StubHttpMessageHandler _subscriber = new();

    public ValidateAllSubscriptionsCommandHandlerTests()
    {
        _logger = Substitute.For<ILogger<ValidateAllSubscriptionsCommandHandler>>();

        // The handler disposes the client it creates, so hand out a new one on every call
        _httpClientFactory = Substitute.For<IHttpClientFactory>();
        _httpClientFactory
            .CreateClient(Arg.Any<string>())
            .Returns(_ => new HttpClient(_subscriber, disposeHandler: false));

        var lifetime = Substitute.For<IHostApplicationLifetime>();
        lifetime.ApplicationStopping.Returns(_shutdown.Token);
        _retryService = new SubscriptionValidationRetryService(lifetime);
    }

    public Task InitializeAsync()
    {
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        // Don't leave a retry running after its test
        await StopHostAsync();
        _shutdown.Dispose();
        _subscriber.Dispose();
    }

    [Fact]
    public async Task GivenSubscriberEchoesValidationCode_WhenHandled_ThenValidationSuccessful()
    {
        _subscriber.Respond = EchoValidationCode;
        var subscriber = CreateHttpSubscriber("Echo");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _subscriber.Requests.Count.ShouldBe(1);
        VerifyLogged(LogLevel.Information, "Successfully validated subscriber 'Echo'");
        VerifyNothingLogged(LogLevel.Error);
    }

    [Fact]
    public async Task GivenSubscriberReturnsServerError_WhenHandled_ThenFailureIsLoggedAndValidationIsStillPending()
    {
        // Even a correct echo doesn't count when it comes with an error status code
        _subscriber.Respond = request =>
        {
            var response = EchoValidationCode(request);
            response.StatusCode = HttpStatusCode.InternalServerError;
            return response;
        };
        var subscriber = CreateHttpSubscriber("Broken");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
        VerifyLogged(LogLevel.Error, "Failed to validate subscriber 'Broken'");
        VerifyLogged(LogLevel.Error, "keep trying");
        VerifyLogged(LogLevel.Error, ValidationUrlFor(subscriber));
    }

    [Theory]
    [InlineData("")]
    [InlineData("OK, got it")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"validationResponse":null}""")]
    [InlineData("""{"validationResponse":"not-the-code"}""")]
    [InlineData("""{"validationResponse":"5b3f8a52-6f0c-4c39-9d0c-0c2f7e1c8a11"}""")]
    public async Task GivenSubscriberAccepts_WhenItDoesNotReturnTheCode_ThenAwaitsManualValidationWithoutRetrying(
        string body
    )
    {
        _subscriber.Respond = _ => JsonResponse(body);
        var subscriber = CreateHttpSubscriber("NoEcho");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.AwaitingManualAction);
        _clock.HasTimerDueIn(RetryDelay).ShouldBeFalse("no other attempt should be planned");
        VerifyLogged(LogLevel.Warning, ValidationUrlFor(subscriber));
        VerifyNoExceptionLogged();
        VerifyNothingLogged(LogLevel.Error);

        // Someone calls the validation URL. The end of the validation period then changes nothing.
        subscriber.ValidationStatus = SubscriptionValidationStatus.ValidationSuccessful;
        _clock.Advance(ValidationPeriod);
        await WaitForBackgroundValidationsAsync();

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _subscriber.Requests.Count.ShouldBe(1);
        VerifyNothingLogged(LogLevel.Error);
    }

    [Fact]
    public async Task GivenBodyWithUnknownCharset_WhenSubscriberAccepts_ThenAwaitsManualValidation()
    {
        _subscriber.Respond = _ =>
        {
            var content = new ByteArrayContent("OK"u8.ToArray());
            content.Headers.TryAddWithoutValidation("Content-Type", "text/plain; charset=nonsense");
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        };
        var subscriber = CreateHttpSubscriber("NoEcho");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.AwaitingManualAction);
        VerifyNothingLogged(LogLevel.Error);
    }

    [Fact]
    public async Task GivenSubscriberAwaitingManualValidation_WhenNobodyValidatesItInTime_ThenValidationFailed()
    {
        _subscriber.Respond = _ => new HttpResponseMessage(HttpStatusCode.OK);
        var subscriber = CreateHttpSubscriber("Forgotten");
        await HandleAsync(CreateTopic(subscriber));

        _clock.Advance(ValidationPeriod - TimeSpan.FromSeconds(1));
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.AwaitingManualAction);
        VerifyNothingLogged(LogLevel.Error);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationFailed);
        await WaitForBackgroundValidationsAsync();

        VerifyLogged(LogLevel.Error, "'Forgotten'");
        _subscriber.Requests.Count.ShouldBe(1);
    }

    [Theory]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.Created)]
    public async Task GivenCorrectCodeWithAnotherSuccessStatus_WhenHandled_ThenItIsNotAcceptedAndIsRetried(
        HttpStatusCode statusCode
    )
    {
        // Azure: "HTTP 202 Accepted isn't recognized as a valid Event Grid subscription validation
        // response"
        _subscriber.Respond = request =>
        {
            var response = EchoValidationCode(request);
            response.StatusCode = statusCode;
            return response;
        };
        var subscriber = CreateHttpSubscriber("NotQuite200");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
        VerifyLogged(LogLevel.Error, "Failed to validate subscriber 'NotQuite200'");

        _subscriber.Respond = EchoValidationCode;
        await AdvanceToNextAttemptAsync();
        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenSubscriberThatStartsLate_WhenRetried_ThenValidationSuccessful()
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Late");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
        VerifyLogged(LogLevel.Error, "Failed to validate subscriber 'Late'");

        _subscriber.Respond = EchoValidationCode;
        await AdvanceToNextAttemptAsync();
        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationSuccessful);
        await WaitForBackgroundValidationsAsync();

        _subscriber.Requests.Count.ShouldBe(2);
        _subscriber.Requests[1].Headers[Constants.AegDeliveryCountHeader].ShouldBe("0");
        VerifyLogged(LogLevel.Information, "Successfully validated subscriber 'Late'");
    }

    [Fact]
    public async Task GivenSubscriberKeepsFailing_WhenRetried_ThenOnlyTheFirstFailureIsLoggedAsAnError()
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Down");
        await HandleAsync(CreateTopic(subscriber));

        for (var attempt = 2; attempt <= 4; attempt++)
        {
            await AdvanceToNextAttemptAsync();
            await WaitUntilAsync(() => _subscriber.Requests.Count == attempt);
        }

        // The next delay starts once the last failure has been logged
        await _clock.WaitForTimerDueInAsync(RetryDelay);

        CountLogged(LogLevel.Error).ShouldBe(1);
        CountLogged(LogLevel.Debug, "Failed to validate subscriber 'Down'").ShouldBe(3);
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
    }

    [Fact]
    public async Task GivenSubscriberKeepsFailing_WhenValidationPeriodEnds_ThenValidationFailedAndNoMoreAttempts()
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Down");
        await HandleAsync(CreateTopic(subscriber));

        // It's still being retried up to the last second of the period
        _clock.Advance(ValidationPeriod - TimeSpan.FromSeconds(1));
        await WaitUntilAsync(() => _subscriber.Requests.Count > 1);
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationFailed);

        // Once this has ended there can't be another attempt
        await WaitForBackgroundValidationsAsync();

        // One for the first failure and one for giving up
        CountLogged(LogLevel.Error).ShouldBe(2);
        VerifyLogged(LogLevel.Error, "Gave up on subscriber 'Down'");
    }

    [Fact]
    public async Task GivenAttemptInProgress_WhenValidationPeriodEnds_ThenValidationFailedWithoutWaitingForIt()
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Hanging");
        await HandleAsync(CreateTopic(subscriber));

        _subscriber.WaitBeforeResponding = (_, cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);
        await AdvanceToNextAttemptAsync();
        await WaitUntilAsync(() => _subscriber.Requests.Count == 2);

        _clock.Advance(ValidationPeriod);

        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationFailed);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task GivenValidationUrlIsCalled_WhenSubscriberHasNotAnsweredTheEventYet_ThenItStaysValidated(
        HttpStatusCode statusCode
    )
    {
        // The subscriber calls the validation URL first and answers the event, without the code,
        // afterwards
        var subscriber = CreateHttpSubscriber("CallsFirst");
        _subscriber.Respond = _ =>
        {
            subscriber.ValidationStatus = SubscriptionValidationStatus.ValidationSuccessful;
            return new HttpResponseMessage(statusCode);
        };

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _clock.HasTimers.ShouldBeFalse("a validated subscriber has nothing left to wait for");
        VerifyNothingLogged(LogLevel.Error);
        VerifyNothingLogged(LogLevel.Warning);
    }

    [Fact]
    public async Task GivenValidationUrlIsCalled_WhenWaitingToRetry_ThenRetriesStop()
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Manual");
        await HandleAsync(CreateTopic(subscriber));
        await _clock.WaitForTimerDueInAsync(RetryDelay);

        subscriber.ValidationStatus = SubscriptionValidationStatus.ValidationSuccessful;
        _clock.Advance(RetryDelay);
        await WaitForBackgroundValidationsAsync();

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _subscriber.Requests.Count.ShouldBe(1);
    }

    [Fact]
    public async Task GivenSubscriberAlreadyValidated_WhenHandled_ThenItIsNotSentAnotherValidationEvent()
    {
        var subscriber = CreateHttpSubscriber("Validated");
        subscriber.ValidationStatus = SubscriptionValidationStatus.ValidationSuccessful;

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _subscriber.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task GivenSubscriberThatNeverAnswers_WhenHandled_ThenOtherSubscribersAreStillValidatedAndRetried()
    {
        var hangingReleased = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        _subscriber.WaitBeforeResponding = (request, cancellationToken) =>
            request.Uri?.Host == "hanging.test"
                ? hangingReleased.Task.WaitAsync(cancellationToken)
                : Task.CompletedTask;
        _subscriber.Respond = request =>
            request.Uri?.Host == "late.test"
                ? throw new HttpRequestException("Connection refused")
                : EchoValidationCode(request);
        var hanging = CreateHttpSubscriber("Hanging", "https://hanging.test/events");
        var healthy = CreateHttpSubscriber("Healthy", "https://healthy.test/events");
        var late = CreateHttpSubscriber("Late", "https://late.test/events");

        var handling = HandleAsync(CreateTopic(hanging, healthy, late));

        await WaitForStatusAsync(healthy, SubscriptionValidationStatus.ValidationSuccessful);
        await _clock.WaitForTimerDueInAsync(RetryDelay);
        _subscriber.Respond = EchoValidationCode;
        _clock.Advance(RetryDelay);
        await WaitForStatusAsync(late, SubscriptionValidationStatus.ValidationSuccessful);

        // Startup still waits for every first attempt
        handling.IsCompleted.ShouldBeFalse();
        hangingReleased.SetResult();
        await handling.WaitAsync(TimeSpan.FromSeconds(10));
        hanging.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenRetriesInProgress_WhenHostStops_ThenTheyStopWithoutReportingFailure(
        bool duringAnAttempt
    )
    {
        _subscriber.Respond = _ => throw new HttpRequestException("Connection refused");
        var subscriber = CreateHttpSubscriber("Down");
        await HandleAsync(CreateTopic(subscriber));
        await _clock.WaitForTimerDueInAsync(RetryDelay);
        if (duringAnAttempt)
        {
            _subscriber.WaitBeforeResponding = (_, cancellationToken) =>
                Task.Delay(Timeout.Infinite, cancellationToken);
            _clock.Advance(RetryDelay);
            await WaitUntilAsync(() => _subscriber.Requests.Count == 2);
        }

        var attempts = _subscriber.Requests.Count;

        // Throws if a retry ended with an exception, or is still going after 10 seconds
        await StopHostAsync();

        _clock.HasTimers.ShouldBeFalse();
        _subscriber.Requests.Count.ShouldBe(attempts);
        subscriber.ValidationStatus.ShouldNotBe(SubscriptionValidationStatus.ValidationFailed);
        CountLogged(LogLevel.Error).ShouldBe(1, "only the first failure, from before the shutdown");
        CountLogged(LogLevel.Debug, "Failed to validate").ShouldBe(0);
    }

    [Fact]
    public async Task GivenValidationStillRunning_WhenHostStops_ThenItWaitsForItToEnd()
    {
        var validation = new TaskCompletionSource();
        _retryService.Run(_ => validation.Task);

        var stop = _retryService.StopAsync(CancellationToken.None);

        stop.IsCompleted.ShouldBeFalse();
        validation.SetResult();
        await stop.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public async Task GivenFirstAttemptTakesAMinuteToFail_WhenHandled_ThenRetryDelayRunsFromItsEndButValidationPeriodFromStartup()
    {
        var attemptLength = TimeSpan.FromMinutes(1);
        _subscriber.WaitBeforeResponding = (_, _) =>
        {
            _clock.Advance(attemptLength);
            return Task.CompletedTask;
        };
        _subscriber.Respond = _ => throw new HttpRequestException("Connection reset");

        await HandleAsync(CreateTopic(CreateHttpSubscriber("Slow")));

        await _clock.WaitForTimerDueInAsync(RetryDelay);
        _clock.HasTimerDueIn(ValidationPeriod - attemptLength).ShouldBeTrue();
    }

    [Fact]
    public async Task GivenHttpClientTimesOut_WhenHandled_ThenItIsRetried()
    {
        // HttpClient reports its own timeout as a TaskCanceledException even though the
        // caller's token was never cancelled: that is a failed validation, not a shutdown
        _subscriber.Respond = _ =>
            throw new TaskCanceledException(
                "The request was canceled due to the configured HttpClient.Timeout.",
                new TimeoutException()
            );
        var subscriber = CreateHttpSubscriber("Slow");

        await HandleAsync(CreateTopic(subscriber));

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
        VerifyLogged(LogLevel.Error, "Failed to validate subscriber 'Slow'");

        _subscriber.Respond = EchoValidationCode;
        await AdvanceToNextAttemptAsync();
        await WaitForStatusAsync(subscriber, SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenShutdownWhileWaitingForSubscriber_WhenHandled_ThenStopsWithoutReportingFailure()
    {
        // Ctrl-C arrives while a subscriber that never answers is being validated
        _subscriber.WaitBeforeResponding = (_, cancellationToken) =>
        {
            _shutdown.Cancel();
            return Task.Delay(Timeout.Infinite, cancellationToken);
        };
        var hanging = CreateHttpSubscriber("Hanging", "https://hanging.test/events");
        var next = CreateHttpSubscriber("Next", "https://next.test/events");

        await Should.NotThrowAsync(() => HandleAsync(CreateTopic(hanging, next)));

        hanging.ValidationStatus.ShouldNotBe(SubscriptionValidationStatus.ValidationFailed);
        next.ValidationStatus.ShouldNotBe(SubscriptionValidationStatus.ValidationFailed);
        VerifyNothingLogged(LogLevel.Error);
    }

    [Fact]
    public async Task GivenOneSubscriberFails_WhenHandled_ThenTheNextSubscriberIsStillValidated()
    {
        _subscriber.Respond = request =>
            request.Uri?.Host == "broken.test"
                ? new HttpResponseMessage(HttpStatusCode.InternalServerError)
                : EchoValidationCode(request);
        var broken = CreateHttpSubscriber("Broken", "https://broken.test/events");
        var healthy = CreateHttpSubscriber("Healthy", "https://healthy.test/events");

        await HandleAsync(CreateTopic(broken, healthy));

        broken.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationEventSent);
        healthy.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        _subscriber.Requests.Count.ShouldBe(2);
    }

    [Fact]
    public async Task GivenSubscriber_WhenHandled_ThenSendsSubscriptionValidationEventToItsEndpoint()
    {
        _subscriber.Respond = EchoValidationCode;
        var subscriber = CreateHttpSubscriber("MySubscriber", "https://subscriber.test/api/events");

        await HandleAsync(CreateTopic(subscriber));

        var request = _subscriber.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.Uri.ShouldBe(new Uri("https://subscriber.test/api/events"));
        request.ContentType.ShouldBe("application/json; charset=utf-8");

        using var body = JsonDocument.Parse(request.Body);
        body.RootElement.GetArrayLength().ShouldBe(1);
        var evt = body.RootElement[0];
        evt.GetProperty("eventType")
            .GetString()
            .ShouldBe("Microsoft.EventGrid.SubscriptionValidationEvent");
        evt.GetProperty("dataVersion").GetString().ShouldBe("1");
        evt.GetProperty("metadataVersion").GetString().ShouldBe("1");

        var data = evt.GetProperty("data");
        data.GetProperty("validationCode").GetGuid().ShouldBe(subscriber.ValidationCode);
        data.GetProperty("validationUrl").GetString().ShouldBe(ValidationUrlFor(subscriber));
    }

    [Fact]
    public async Task GivenSubscriber_WhenHandled_ThenSendsEventGridValidationHeaders()
    {
        _subscriber.Respond = EchoValidationCode;
        var subscriber = CreateHttpSubscriber("MySubscriber");

        await HandleAsync(CreateTopic(subscriber));

        var headers = _subscriber.Requests.ShouldHaveSingleItem().Headers;
        headers[Constants.AegEventTypeHeader].ShouldBe(Constants.ValidationEventType);
        headers[Constants.AegSubscriptionNameHeader].ShouldBe("MYSUBSCRIBER");
        headers[Constants.AegDataVersionHeader].ShouldBe("1");
        headers[Constants.AegMetadataVersionHeader].ShouldBe("1");
        headers[Constants.AegDeliveryCountHeader].ShouldBe("0");
    }

    [Fact]
    public async Task GivenCustomHeaders_WhenHandled_ThenTheValidationEventHasThem()
    {
        _subscriber.Respond = EchoValidationCode;
        var subscriber = new HttpSubscriberSettings
        {
            Name = "MySubscriber",
            Endpoint = "https://subscriber.test/events",
            CreatedAt = StartTime,
            Properties = new Dictionary<string, DeliveryPropertySettings>
            {
                ["X-Api-Key"] = new() { Type = "static", Value = "secret" },
                // Not in the header's format, which Azure only checks when it delivers events
                ["Authorization"] = new() { Type = "static", Value = "secret==" },
                ["X-Event-Type"] = new() { Type = "dynamic", Value = "eventType" },
                ["X-Customer"] = new() { Type = "dynamic", Value = "data.customerId" },
            },
        };

        await HandleAsync(CreateTopic(subscriber));

        var headers = _subscriber.Requests.ShouldHaveSingleItem().Headers;
        headers["X-Api-Key"].ShouldBe("secret");
        headers["Authorization"].ShouldBe("secret==");
        headers["X-Event-Type"].ShouldBe("Microsoft.EventGrid.SubscriptionValidationEvent");
        headers.ShouldNotContainKey("X-Customer");
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenSubscriber_WhenHandled_ThenUsesTheSimulatorsNamedHttpClient()
    {
        // The named client carries the timeout and the optional certificate bypass
        _subscriber.Respond = EchoValidationCode;

        await HandleAsync(CreateTopic(CreateHttpSubscriber("MySubscriber")));

        _httpClientFactory.Received(1).CreateClient(Constants.HttpClientName);
    }

    [Fact]
    public async Task GivenDisabledTopic_WhenHandled_ThenItsSubscribersAreNotValidated()
    {
        _subscriber.Respond = EchoValidationCode;
        var onDisabledTopic = CreateHttpSubscriber("OnDisabled", "https://on-disabled.test/events");
        var onEnabledTopic = CreateHttpSubscriber("OnEnabled", "https://on-enabled.test/events");
        var disabledTopic = new TopicSettings
        {
            Name = "DisabledTopic",
            Port = TopicPort + 1,
            Disabled = true,
            Subscribers = new SubscribersSettings { Http = [onDisabledTopic] },
        };

        await HandleAsync(disabledTopic, CreateTopic(onEnabledTopic));

        _subscriber.Requests.ShouldHaveSingleItem().Uri?.Host.ShouldBe("on-enabled.test");
        onDisabledTopic.ValidationStatus.ShouldBe(default(SubscriptionValidationStatus));
        onEnabledTopic.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenDisabledSubscriber_WhenHandled_ThenItIsNotValidated()
    {
        _subscriber.Respond = EchoValidationCode;
        var disabled = new HttpSubscriberSettings
        {
            Name = "Disabled",
            Endpoint = "https://disabled.test/events",
            Disabled = true,
        };
        var enabled = CreateHttpSubscriber("Enabled", "https://enabled.test/events");

        await HandleAsync(CreateTopic(disabled, enabled));

        _subscriber.Requests.ShouldHaveSingleItem().Uri?.Host.ShouldBe("enabled.test");
        disabled.ValidationStatus.ShouldBe(default(SubscriptionValidationStatus));
        enabled.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenSubscriberWithValidationDisabled_WhenHandled_ThenItIsNotValidated()
    {
        _subscriber.Respond = EchoValidationCode;
        var noValidation = new HttpSubscriberSettings
        {
            Name = "NoValidation",
            Endpoint = "https://no-validation.test/events",
            DisableValidation = true,
        };
        var enabled = CreateHttpSubscriber("Enabled", "https://enabled.test/events");

        await HandleAsync(CreateTopic(noValidation, enabled));

        _subscriber.Requests.ShouldHaveSingleItem().Uri?.Host.ShouldBe("enabled.test");
        noValidation.ValidationStatus.ShouldBe(default(SubscriptionValidationStatus));
        enabled.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    private async Task HandleAsync(params TopicSettings[] topics)
    {
        var handler = new ValidateAllSubscriptionsCommandHandler(
            _logger,
            _httpClientFactory,
            new SimulatorSettings { Topics = topics },
            CreateValidationIpAddressProvider(),
            _retryService,
            _clock
        );

        // Program passes the same token, which is cancelled when the host starts to stop
        await handler.Handle(new ValidateAllSubscriptionsCommand(), _shutdown.Token);
    }

    private async Task StopHostAsync()
    {
        await _shutdown.CancelAsync();
        await WaitForBackgroundValidationsAsync();
    }

    /// <summary>
    ///     Waits for the work that carries on after the first attempts to end by itself. StopAsync
    ///     only waits: it's the shutdown token, not cancelled here, that cuts the work short.
    /// </summary>
    private async Task WaitForBackgroundValidationsAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await _retryService.StopAsync(timeout.Token);
    }

    private async Task AdvanceToNextAttemptAsync()
    {
        // The delay runs from the end of the last attempt, so it may not have started yet
        await _clock.WaitForTimerDueInAsync(RetryDelay);
        var attempts = _subscriber.Requests.Count;

        _clock.Advance(RetryDelay - TimeSpan.FromMilliseconds(1));
        _subscriber.Requests.Count.ShouldBe(attempts, "the retry was sent too soon");

        _clock.Advance(TimeSpan.FromMilliseconds(1));
    }

    private static Task WaitForStatusAsync(
        HttpSubscriberSettings subscriber,
        SubscriptionValidationStatus status
    )
    {
        return WaitUntilAsync(() => subscriber.ValidationStatus == status);
    }

    /// <summary>
    ///     Waits for work on other threads. Time on <see cref="_clock" /> stands still meanwhile.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(5), timeout.Token);
        }
    }

    private static string ValidationUrlFor(HttpSubscriberSettings subscriber)
    {
        return $"https://{ValidationHost}:{TopicPort}/validate?id={subscriber.ValidationCode}";
    }

    private int CountLogged(LogLevel level, string text = "")
    {
        return _logger
            .ReceivedCalls()
            .Select(call => call.GetArguments())
            .Count(args => args[0] is LogLevel l && l == level && $"{args[2]}".Contains(text));
    }

    private void VerifyNoExceptionLogged()
    {
        _logger
            .ReceivedCalls()
            .Select(call => call.GetArguments())
            .Where(args => args.Length == 5 && args[3] is Exception)
            .ShouldBeEmpty();
    }

    private void VerifyLogged(LogLevel level, string expectedText)
    {
        _logger
            .Received()
            .Log(
                level,
                Arg.Any<EventId>(),
                Arg.Is<object>(o => o != null && string.Concat(o).Contains(expectedText)),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
    }

    private void VerifyNothingLogged(LogLevel level)
    {
        _logger
            .DidNotReceive()
            .Log(
                level,
                Arg.Any<EventId>(),
                Arg.Any<object>(),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
    }

    private static ValidationIpAddressProvider CreateValidationIpAddressProvider()
    {
        // Pin the validationUrl host instead of reading this machine's network interfaces
        return new ValidationIpAddressProvider(() =>
            [
                new ValidationIpAddressProvider.NetworkInterfaceInfo(
                    OperationalStatus.Up,
                    NetworkInterfaceType.Ethernet,
                    [IPAddress.Parse(ValidationHost)],
                    [IPAddress.Parse("10.0.0.1")]
                ),
            ]
        );
    }

    private static HttpSubscriberSettings CreateHttpSubscriber(
        string name,
        string endpoint = "https://subscriber.test/events"
    )
    {
        return new HttpSubscriberSettings
        {
            Name = name,
            Endpoint = endpoint,
            CreatedAt = StartTime,
        };
    }

    private static TopicSettings CreateTopic(params HttpSubscriberSettings[] subscribers)
    {
        return new TopicSettings
        {
            Name = "TestTopic",
            Port = TopicPort,
            Subscribers = new SubscribersSettings { Http = subscribers },
        };
    }

    private static HttpResponseMessage EchoValidationCode(RecordedRequest request)
    {
        // Behave like a well-implemented subscriber: echo the validation code back
        using var body = JsonDocument.Parse(request.Body);
        var validationCode = body.RootElement[0]
            .GetProperty("data")
            .GetProperty("validationCode")
            .GetGuid();

        return JsonResponse($$"""{"validationResponse":"{{validationCode}}"}""");
    }

    private static HttpResponseMessage JsonResponse(string json)
    {
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
    }

    /// <summary>
    ///     An outbound request, recorded before the handler disposes its content.
    /// </summary>
    private sealed record RecordedRequest(
        HttpMethod Method,
        Uri? Uri,
        string? ContentType,
        string Body,
        IReadOnlyDictionary<string, string> Headers
    );

    /// <summary>
    ///     Stands in for the subscriber: records every request and answers it with
    ///     <see cref="Respond" />.
    /// </summary>
    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        private readonly ConcurrentQueue<RecordedRequest> _requests = [];

        public Func<RecordedRequest, HttpResponseMessage> Respond { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.OK);

        /// <summary>
        ///     Optionally keeps the request waiting, e.g. to act as a subscriber that never answers.
        /// </summary>
        public Func<RecordedRequest, CancellationToken, Task>? WaitBeforeResponding { get; set; }

        public IReadOnlyList<RecordedRequest> Requests => _requests.ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            var body =
                request.Content == null
                    ? ""
                    : await request.Content.ReadAsStringAsync(cancellationToken);

            var recorded = new RecordedRequest(
                request.Method,
                request.RequestUri,
                request.Content?.Headers.ContentType?.ToString(),
                body,
                request.Headers.ToDictionary(
                    h => h.Key,
                    h => string.Join(",", h.Value),
                    StringComparer.OrdinalIgnoreCase
                )
            );
            _requests.Enqueue(recorded);

            if (WaitBeforeResponding != null)
            {
                await WaitBeforeResponding(recorded, cancellationToken);
            }

            return Respond(recorded);
        }
    }

    /// <summary>
    ///     A clock whose timers, unlike those of the shared FakeTimeProvider, also follow the time
    ///     the test sets, so nothing waits for a real delay.
    /// </summary>
    private sealed class ManualClock(DateTimeOffset startTime) : TimeProvider
    {
        private readonly Lock _lock = new();
        private readonly List<ManualTimer> _timers = [];
        private DateTimeOffset _utcNow = startTime;

        public bool HasTimers
        {
            get
            {
                lock (_lock)
                {
                    return _timers.Count > 0;
                }
            }
        }

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return _utcNow;
            }
        }

        public override ITimer CreateTimer(
            TimerCallback callback,
            object? state,
            TimeSpan dueTime,
            TimeSpan period
        )
        {
            var timer = new ManualTimer(this, () => callback(state));
            timer.Change(dueTime, period);
            return timer;
        }

        public bool HasTimerDueIn(TimeSpan dueTime)
        {
            lock (_lock)
            {
                return _timers.Any(t => t.DueAt == _utcNow + dueTime);
            }
        }

        public Task WaitForTimerDueInAsync(TimeSpan dueTime)
        {
            return WaitUntilAsync(() => HasTimerDueIn(dueTime));
        }

        /// <summary>
        ///     Moves the time forward, firing the timers that fall due on the way in order.
        /// </summary>
        public void Advance(TimeSpan duration)
        {
            var target = GetUtcNow() + duration;
            while (TakeNextTimerDueBy(target) is { } timer)
            {
                timer.Fire();
            }
        }

        private ManualTimer? TakeNextTimerDueBy(DateTimeOffset target)
        {
            lock (_lock)
            {
                var next = _timers.Where(t => t.DueAt <= target).MinBy(t => t.DueAt);
                _utcNow = next?.DueAt ?? target;
                if (next != null)
                {
                    _timers.Remove(next);
                }

                return next;
            }
        }

        private void Schedule(ManualTimer timer, TimeSpan dueTime)
        {
            lock (_lock)
            {
                _timers.Remove(timer);
                if (dueTime != Timeout.InfiniteTimeSpan)
                {
                    timer.DueAt = _utcNow + dueTime;
                    _timers.Add(timer);
                }
            }
        }

        private sealed class ManualTimer(ManualClock clock, Action fire) : ITimer
        {
            public DateTimeOffset DueAt { get; set; }

            public void Fire()
            {
                fire();
            }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                clock.Schedule(this, dueTime);
                return true;
            }

            public void Dispose()
            {
                clock.Schedule(this, Timeout.InfiniteTimeSpan);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
