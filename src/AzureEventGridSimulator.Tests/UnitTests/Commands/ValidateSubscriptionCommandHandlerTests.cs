using AzureEventGridSimulator.Domain.Commands;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Commands;

[Trait("Category", "unit")]
public class ValidateSubscriptionCommandHandlerTests
{
    // Every subscriber here is created at this time, and _handler's clock stands still at it
    private static readonly DateTimeOffset CreatedAt = new(2025, 1, 15, 10, 30, 0, TimeSpan.Zero);

    private readonly ValidateSubscriptionCommandHandler _handler;
    private readonly ILogger<ValidateSubscriptionCommandHandler> _logger;

    public ValidateSubscriptionCommandHandlerTests()
    {
        _logger = Substitute.For<ILogger<ValidateSubscriptionCommandHandler>>();
        _handler = new ValidateSubscriptionCommandHandler(new FakeTimeProvider(CreatedAt), _logger);
    }

    [Fact]
    public async Task GivenMatchingValidationCode_WhenHandled_ThenReturnsTrue()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeTrue();
    }

    [Fact]
    public async Task GivenMatchingValidationCode_WhenHandled_ThenSetsValidationStatusToSuccessful()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);

        await _handler.Handle(command, CancellationToken.None);

        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenMatchingValidationCode_WhenHandled_ThenLogsInformation()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);

        await _handler.Handle(command, CancellationToken.None);

        _logger
            .Received()
            .Log(
                LogLevel.Information,
                Arg.Any<EventId>(),
                Arg.Is<object>(o =>
                    o != null && string.Concat(o).Contains("successfully validated")
                ),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
    }

    [Fact]
    public async Task GivenNonMatchingValidationCode_WhenHandled_ThenReturnsFalse()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var wrongCode = Guid.NewGuid();
        var command = new ValidateSubscriptionCommand(topic, wrongCode);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenNonMatchingValidationCode_WhenHandled_ThenLogsWarning()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var wrongCode = Guid.NewGuid();
        var command = new ValidateSubscriptionCommand(topic, wrongCode);

        await _handler.Handle(command, CancellationToken.None);

        _logger
            .Received()
            .Log(
                LogLevel.Warning,
                Arg.Any<EventId>(),
                Arg.Is<object>(o => o != null && string.Concat(o).Contains("Validation failed")),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
    }

    [Fact]
    public async Task GivenValidationCodeAtTheEndOfTheTenMinuteWindow_WhenHandled_ThenReturnsTrue()
    {
        // The ten-minute window runs from the subscriber's CreatedAt, measured on the
        // handler's clock, and includes its last instant
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);
        var handler = new ValidateSubscriptionCommandHandler(
            new FakeTimeProvider(CreatedAt.AddMinutes(10)),
            _logger
        );

        var result = await handler.Handle(command, CancellationToken.None);

        result.ShouldBeTrue();
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public async Task GivenValidationCodeAfterTenMinutes_WhenHandled_ThenReturnsFalseAndStatusUnchanged()
    {
        // One tick past the ten-minute window that starts at the subscriber's CreatedAt
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);
        var handler = new ValidateSubscriptionCommandHandler(
            new FakeTimeProvider(CreatedAt.AddMinutes(10).AddTicks(1)),
            _logger
        );

        var result = await handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
        subscriber.ValidationStatus.ShouldBe(default);
    }

    [Fact]
    public async Task GivenNoHttpSubscribers_WhenHandled_ThenReturnsFalse()
    {
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings(),
        };
        var command = new ValidateSubscriptionCommand(topic, Guid.NewGuid());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenOnlyServiceBusSubscribers_WhenHandled_ThenReturnsFalse()
    {
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings
            {
                ServiceBus =
                [
                    new ServiceBusSubscriberSettings
                    {
                        Name = "ServiceBusSub",
                        ConnectionString =
                            "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=Key;SharedAccessKey=abc123",
                        Queue = "test-queue",
                    },
                ],
            },
        };
        var command = new ValidateSubscriptionCommand(topic, Guid.NewGuid());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
    }

    [Fact]
    public async Task GivenMultipleSubscribers_WhenCorrectCodeProvided_ThenOnlyMatchingSubscriberValidated()
    {
        var subscriber1 = CreateHttpSubscriber("https://example.com/webhook1");
        var subscriber2 = CreateHttpSubscriber("https://example.com/webhook2");
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings { Http = [subscriber1, subscriber2] },
        };
        var command = new ValidateSubscriptionCommand(topic, subscriber1.ValidationCode);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeTrue();
        subscriber1.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        subscriber2.ValidationStatus.ShouldBe(default);
    }

    [Fact]
    public async Task GivenEnabledAndDisabledSubscribersSharingAnEndpoint_WhenHandled_ThenEveryEnabledOneIsValidated()
    {
        // The code is derived from the endpoint, so these all have the same one
        const string endpoint = "https://example.com/webhook";
        var disabled = new HttpSubscriberSettings
        {
            Name = "Disabled",
            Endpoint = endpoint,
            Disabled = true,
            CreatedAt = CreatedAt,
        };
        var subscriber1 = CreateHttpSubscriber(endpoint);
        var subscriber2 = CreateHttpSubscriber(endpoint);
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings { Http = [disabled, subscriber1, subscriber2] },
        };
        var command = new ValidateSubscriptionCommand(topic, subscriber1.ValidationCode);

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeTrue();
        subscriber1.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        subscriber2.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
        disabled.ValidationStatus.ShouldBe(default);
    }

    [Fact]
    public async Task GivenSubscriberAlreadyMarkedAsFailed_WhenHandled_ThenReturnsFalseAndItStaysFailed()
    {
        // The timer that ends the validation period can fire just before the clock gets there
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        subscriber.ValidationStatus = SubscriptionValidationStatus.ValidationFailed;
        var command = new ValidateSubscriptionCommand(
            CreateTopicWithSubscriber(subscriber),
            subscriber.ValidationCode
        );

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationFailed);
    }

    [Fact]
    public async Task GivenMultipleSubscribers_WhenNoMatchingCode_ThenReturnsFalse()
    {
        var subscriber1 = CreateHttpSubscriber("https://example.com/webhook1");
        var subscriber2 = CreateHttpSubscriber("https://example.com/webhook2");
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings { Http = [subscriber1, subscriber2] },
        };
        var command = new ValidateSubscriptionCommand(topic, Guid.NewGuid());

        var result = await _handler.Handle(command, CancellationToken.None);

        result.ShouldBeFalse();
        subscriber1.ValidationStatus.ShouldBe(default);
        subscriber2.ValidationStatus.ShouldBe(default);
    }

    [Fact]
    public async Task GivenCancellationToken_WhenHandled_ThenCompletesSuccessfully()
    {
        var subscriber = CreateHttpSubscriber("https://example.com/webhook");
        var topic = CreateTopicWithSubscriber(subscriber);
        var command = new ValidateSubscriptionCommand(topic, subscriber.ValidationCode);
        using var cts = new CancellationTokenSource();

        var result = await _handler.Handle(command, cts.Token);

        result.ShouldBeTrue();
    }

    private static HttpSubscriberSettings CreateHttpSubscriber(string endpoint)
    {
        return new HttpSubscriberSettings
        {
            Name = $"Subscriber_{Guid.NewGuid():N}",
            Endpoint = endpoint,
            CreatedAt = CreatedAt,
        };
    }

    private static TopicSettings CreateTopicWithSubscriber(HttpSubscriberSettings subscriber)
    {
        return new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TestKey",
            Subscribers = new SubscribersSettings { Http = [subscriber] },
        };
    }
}
