using System.Net;
using System.Net.Sockets;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Subscribers.Delivery;

/// <summary>
///     Shutdown cancels the deliveries in flight and then waits for them. A client that's still
///     connecting can take a long time to stop, so a broker that accepts the connection and never
///     answers used to hold up shutdown for 30 seconds.
/// </summary>
[Trait("Category", "unit")]
public sealed class DeliveryCancellationTests : IDisposable
{
    private const string Key = "Zm9vYmFyZm9vYmFyZm9vYmFyZm9vYmFyZm9vYmFyZm9vYmE=";

    // Far longer than a cancelled delivery needs, and shorter than the SDKs' own timeouts
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(10);

    private readonly EventSchemaFormatterFactory _formatterFactory = new(
        new EventGridSchemaFormatter(TimeProvider.System),
        new CloudEventSchemaFormatter()
    );

    // Accepts connections but never answers
    private readonly TcpListener _silentBroker = new(IPAddress.Loopback, 0);

    public DeliveryCancellationTests()
    {
        _silentBroker.Start();
    }

    private int BrokerPort => ((IPEndPoint)_silentBroker.LocalEndpoint).Port;

    private string AmqpConnectionString =>
        $"Endpoint=sb://127.0.0.1:{BrokerPort};SharedAccessKeyName=key;SharedAccessKey={Key};UseDevelopmentEmulator=true;";

    public void Dispose()
    {
        _silentBroker.Dispose();
    }

    [Fact]
    public async Task GivenServiceBusNeverAnswers_WhenDeliveryIsCancelled_ThenItStopsStraightAway()
    {
        var service = new ServiceBusEventDeliveryService(
            NullLogger<ServiceBusEventDeliveryService>.Instance,
            _formatterFactory,
            new DeliveryPropertyResolver()
        );
        var subscription = new ServiceBusSubscriberSettings
        {
            Name = "TestSubscriber",
            ConnectionString = AmqpConnectionString,
            Queue = "my-queue",
        };

        await DeliveryShouldStopWhenCancelled(service, subscription);
        await service.DisposeAsync().AsTask().WaitAsync(Limit);
    }

    [Fact]
    public async Task GivenEventHubNeverAnswers_WhenDeliveryIsCancelled_ThenItStopsStraightAway()
    {
        var service = new EventHubEventDeliveryService(
            NullLogger<EventHubEventDeliveryService>.Instance,
            _formatterFactory,
            new DeliveryPropertyResolver()
        );
        var subscription = new EventHubSubscriberSettings
        {
            Name = "TestSubscriber",
            ConnectionString = AmqpConnectionString,
            EventHubName = "my-hub",
        };

        await DeliveryShouldStopWhenCancelled(service, subscription);
        await service.DisposeAsync().AsTask().WaitAsync(Limit);
    }

    [Fact]
    public async Task GivenStorageNeverAnswers_WhenDeliveryIsCancelled_ThenItStopsStraightAway()
    {
        var service = new StorageQueueEventDeliveryService(
            NullLogger<StorageQueueEventDeliveryService>.Instance,
            _formatterFactory
        );

        await DeliveryShouldStopWhenCancelled(service, CreateStorageQueueSettings());
        await service.DisposeAsync().AsTask().WaitAsync(Limit);
    }

    [Fact]
    public async Task GivenADeliveryIsCancelled_WhenAnotherNeedsTheSameQueue_ThenItSharesTheClientBeingCreated()
    {
        var logger = Substitute.For<ILogger<StorageQueueEventDeliveryService>>();
        await using var service = new StorageQueueEventDeliveryService(logger, _formatterFactory);
        var subscription = CreateStorageQueueSettings();
        await DeliveryShouldStopWhenCancelled(service, subscription);

        // The client is asked for before the first await, so it has been by the time this returns
        using var stopping = new CancellationTokenSource();
        var second = service.DeliverAsync(
            TestHelpers.CreatePendingDelivery(subscription),
            stopping.Token
        );

        logger
            .Received(1)
            .Log(
                LogLevel.Debug,
                Arg.Any<EventId>(),
                Arg.Is<object>(o =>
                    o != null && string.Concat(o).Contains("Creating Storage Queue client")
                ),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );

        await stopping.CancelAsync();
        await second.WaitAsync(Limit);
    }

    private StorageQueueSubscriberSettings CreateStorageQueueSettings()
    {
        return new StorageQueueSubscriberSettings
        {
            Name = "TestSubscriber",
            ConnectionString =
                $"DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey={Key};QueueEndpoint=http://127.0.0.1:{BrokerPort}/devstoreaccount1;",
            QueueName = "my-queue",
        };
    }

    private async Task DeliveryShouldStopWhenCancelled(
        IEventDeliveryService service,
        SubscriberSettingsBase subscription
    )
    {
        using var stopping = new CancellationTokenSource();
        var delivering = service.DeliverAsync(
            TestHelpers.CreatePendingDelivery(subscription),
            stopping.Token
        );

        // Once it has connected, it's waiting for an answer that never comes
        using var connection = await _silentBroker.AcceptTcpClientAsync().WaitAsync(Limit);
        delivering.IsCompleted.ShouldBeFalse();

        await stopping.CancelAsync();

        var result = await delivering.WaitAsync(Limit);
        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.Cancelled);
    }
}
