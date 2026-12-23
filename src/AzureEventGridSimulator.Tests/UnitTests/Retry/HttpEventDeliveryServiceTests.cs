using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Delivery;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Retry;

[Trait("Category", "unit")]
public class HttpEventDeliveryServiceTests : IDisposable
{
    private readonly EventSchemaFormatterFactory _formatterFactory;
    private readonly List<HttpClient> _httpClients = [];
    private readonly ILogger<HttpEventDeliveryService> _logger;

    public HttpEventDeliveryServiceTests()
    {
        _logger = Substitute.For<ILogger<HttpEventDeliveryService>>();
        _formatterFactory = new EventSchemaFormatterFactory(
            new EventGridSchemaFormatter(TimeProvider.System),
            new CloudEventSchemaFormatter()
        );
    }

    public void Dispose()
    {
        foreach (var client in _httpClients)
        {
            client.Dispose();
        }

        _httpClients.Clear();
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.Created)]
    [InlineData(HttpStatusCode.Accepted)]
    [InlineData(HttpStatusCode.NoContent)]
    public async Task GivenSuccessStatusCode_WhenDelivering_ThenReturnsSuccess(
        HttpStatusCode statusCode
    )
    {
        var httpClientFactory = CreateMockHttpClientFactory(statusCode);
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeTrue();
        result.Outcome.ShouldBe(DeliveryOutcome.Success);
        result.HttpStatusCode.ShouldBe((int)statusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task GivenErrorStatusCode_WhenDelivering_ThenReturnsHttpError(
        HttpStatusCode statusCode
    )
    {
        var httpClientFactory = CreateMockHttpClientFactory(statusCode);
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.HttpError);
        result.HttpStatusCode.ShouldBe((int)statusCode);
    }

    [Fact]
    public async Task GivenTimeout_WhenDelivering_ThenReturnsTimeout()
    {
        // HTTP client timeout throws TaskCanceledException with a different cancellation token
        using var timeoutCts = new CancellationTokenSource();
        var timeoutException = new TaskCanceledException(
            "The request was cancelled due to timeout",
            new TimeoutException("The operation timed out"),
            timeoutCts.Token
        );
        var httpClientFactory = CreateMockHttpClientFactory(throwException: timeoutException);
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        // Pass a DIFFERENT cancellation token than the one in the exception
        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.Timeout);
        result.ErrorMessage.ShouldBe("Request timed out");
    }

    [Fact]
    public async Task GivenCancellation_WhenDelivering_ThenReturnsCancelled()
    {
        using var cts = new CancellationTokenSource();
        var httpClientFactory = CreateMockHttpClientFactory(
            responseAction: () => cts.Cancel(), // Cancel during request
            throwException: new TaskCanceledException(null, null, cts.Token)
        );
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        var result = await service.DeliverAsync(delivery, cts.Token);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.Cancelled);
        result.ErrorMessage.ShouldBe("Delivery cancelled");
    }

    [Fact]
    public async Task GivenNonHttpSubscriber_WhenDelivering_ThenReturnsError()
    {
        var httpClientFactory = CreateMockHttpClientFactory();
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);

        var serviceBusSubscriber = new ServiceBusSubscriberSettings
        {
            Name = "TestServiceBus",
            ConnectionString =
                "Endpoint=sb://test.servicebus.windows.net/;SharedAccessKeyName=Key;SharedAccessKey=abc",
            Queue = "test-queue",
        };

        // Wrong subscriber type
        var delivery = TestHelpers.CreatePendingDelivery(serviceBusSubscriber);

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.NetworkError);
        result.ErrorMessage.ShouldNotBeNullAnd().ShouldContain("Invalid subscriber type");
    }

    [Fact]
    public async Task GivenHttpSubscriber_WhenDelivering_ThenUsesTheSimulatorsNamedHttpClient()
    {
        // The named client carries the timeout and the optional certificate bypass
        var httpClientFactory = CreateMockHttpClientFactory();
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);

        await service.DeliverAsync(TestHelpers.CreatePendingDelivery(), CancellationToken.None);

        httpClientFactory.Received(1).CreateClient(Constants.HttpClientName);
    }

    [Fact]
    public async Task GivenMultipleAttempts_WhenDelivering_ThenIncludesDeliveryCountHeader()
    {
        string? capturedDeliveryCount = null;
        var httpClientFactory = CreateMockHttpClientFactory(captureHeaders: headers =>
        {
            if (headers.TryGetValues(Constants.AegDeliveryCountHeader, out var values))
            {
                capturedDeliveryCount = values.FirstOrDefault();
            }
        });
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();
        delivery.AttemptCount = 5;

        await service.DeliverAsync(delivery, CancellationToken.None);

        // AttemptCount is 5, delivery count header should be AttemptCount + 1 = 6
        capturedDeliveryCount.ShouldBe("6");
    }

    [Fact]
    public async Task GivenNetworkError_WhenDelivering_ThenReturnsNetworkError()
    {
        var httpClientFactory = CreateMockHttpClientFactory(
            throwException: new HttpRequestException("Connection refused")
        );
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.NetworkError);
        result.ErrorMessage.ShouldNotBeNullAnd().ShouldContain("Connection refused");
    }

    [Fact]
    public async Task GivenDnsError_WhenDelivering_ThenReturnsNetworkError()
    {
        var httpClientFactory = CreateMockHttpClientFactory(
            throwException: new HttpRequestException("No such host is known")
        );
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var delivery = TestHelpers.CreatePendingDelivery();

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeFalse();
        result.Outcome.ShouldBe(DeliveryOutcome.NetworkError);
        result.ErrorMessage.ShouldNotBeNullAnd().ShouldContain("No such host");
    }

    // The subscriber's deliverySchema wins, then the topic's outputSchema, then the input schema
    [Theory]
    [InlineData(null, null, EventSchema.EventGridSchema, EventSchema.EventGridSchema)]
    [InlineData(null, null, EventSchema.CloudEventV1_0, EventSchema.CloudEventV1_0)]
    [InlineData(
        null,
        EventSchema.CloudEventV1_0,
        EventSchema.EventGridSchema,
        EventSchema.CloudEventV1_0
    )]
    [InlineData(
        null,
        EventSchema.EventGridSchema,
        EventSchema.CloudEventV1_0,
        EventSchema.EventGridSchema
    )]
    [InlineData(
        EventSchema.CloudEventV1_0,
        EventSchema.EventGridSchema,
        EventSchema.EventGridSchema,
        EventSchema.CloudEventV1_0
    )]
    [InlineData(
        EventSchema.EventGridSchema,
        EventSchema.CloudEventV1_0,
        EventSchema.CloudEventV1_0,
        EventSchema.EventGridSchema
    )]
    public async Task GivenSchemaSettings_WhenDelivering_ThenTheMostSpecificSchemaIsUsed(
        EventSchema? subscriberDeliverySchema,
        EventSchema? topicOutputSchema,
        EventSchema inputSchema,
        EventSchema expectedSchema
    )
    {
        // Captured inside the handler, because the request is disposed once delivery returns
        string? mediaType = null;
        var hasDataVersionHeader = false;
        var httpClientFactory = CreateMockHttpClientFactory(captureRequest: request =>
        {
            mediaType = request.Content?.Headers.ContentType?.MediaType;
            hasDataVersionHeader = request.Headers.Contains(Constants.AegDataVersionHeader);
        });
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var subscriber = new HttpSubscriberSettings
        {
            Name = "TestSubscriber",
            Endpoint = "https://example.com/webhook",
            DisableValidation = true,
            DeliverySchema = subscriberDeliverySchema,
        };
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            Key = "TheLocal+DevelopmentKey=",
            OutputSchema = topicOutputSchema,
        };
        var delivery = TestHelpers.CreatePendingDelivery(
            subscriber,
            topic: topic,
            inputSchema: inputSchema
        );

        var result = await service.DeliverAsync(delivery, CancellationToken.None);

        result.Success.ShouldBeTrue();
        if (expectedSchema == EventSchema.CloudEventV1_0)
        {
            mediaType.ShouldBe("application/cloudevents-batch+json");
            hasDataVersionHeader.ShouldBeFalse();
        }
        else
        {
            mediaType.ShouldBe("application/json");
            hasDataVersionHeader.ShouldBeTrue();
        }
    }

    [Fact]
    public async Task GivenCustomHeaders_WhenDelivering_ThenTheyAreAddedToTheRequest()
    {
        var headers = await DeliverWithHeaders(
            """{ "customerId": "C-42", "at": "2025-01-15T10:30:00Z", "ref": "7D444840-9DC0-11D1-B245-5FFDCE74FAD2", "total": 1.50, "paid": true }""",
            ("Authorization", "static", "BEARER SlAV32hkKG=="),
            ("X-Customer", "dynamic", "data.customerId"),
            ("X-At", "dynamic", "data.at"),
            ("X-Ref", "dynamic", "data.ref"),
            ("X-Total", "dynamic", "data.total"),
            ("X-Paid", "dynamic", "data.paid"),
            ("X-Subject", "dynamic", "subject")
        );

        headers["Authorization"].ShouldBe("BEARER SlAV32hkKG==");
        headers["X-Customer"].ShouldBe("C-42");
        // The text that was sent, not a date, GUID, number or boolean that .NET has reformatted
        headers["X-At"].ShouldBe("2025-01-15T10:30:00Z");
        headers["X-Ref"].ShouldBe("7D444840-9DC0-11D1-B245-5FFDCE74FAD2");
        headers["X-Total"].ShouldBe("1.50");
        headers["X-Paid"].ShouldBe("true");
        headers["X-Subject"].ShouldBe("/orders/1");
        headers[Constants.AegEventTypeHeader].ShouldBe(Constants.NotificationEventType);
        VerifyWarnings(0);
    }

    // Azure allows only strings, numbers and booleans
    [Theory]
    [InlineData("data.missing")]
    [InlineData("data.nothing")]
    [InlineData("data.object")]
    [InlineData("data.array")]
    [InlineData("data")]
    [InlineData("unknown")]
    public async Task GivenPropertyWithNoUsableValue_WhenDelivering_ThenItsHeaderIsLeftOut(
        string path
    )
    {
        var headers = await DeliverWithHeaders(
            """{ "nothing": null, "object": { "a": 1 }, "array": [1] }""",
            ("X-Custom", "dynamic", path),
            ("X-Other", "static", "other")
        );

        headers.ShouldNotContainKey("X-Custom");
        headers["X-Other"].ShouldBe("other");
        VerifyWarnings(0);
    }

    // HttpClient would fail the request for the first, so the event could never be delivered. The
    // second would add a header of its own.
    [Theory]
    [InlineData("X-Custom", "Jos\u00e9")]
    [InlineData("X-Custom", "a\r\nX-Injected: 1")]
    [InlineData("Authorization", "secret==")]
    [InlineData("Date", "yesterday")]
    public async Task GivenEventWithUnsendableValue_WhenDelivering_ThenOnlyThatHeaderIsLeftOut(
        string headerName,
        string value
    )
    {
        var headers = await DeliverWithHeaders(
            JsonSerializer.Serialize(new { value }),
            (headerName, "dynamic", "data.value"),
            ("X-Other", "static", "other")
        );

        headers.ShouldNotContainKey(headerName);
        headers.ShouldNotContainKey("X-Injected");
        headers["X-Other"].ShouldBe("other");
        VerifyWarnings(1);
    }

    [Theory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    public async Task GivenEventWithLongValue_WhenDelivering_ThenItsHeaderIsSentUpToAzuresLimit(
        int length,
        bool isSent
    )
    {
        var headers = await DeliverWithHeaders(
            JsonSerializer.Serialize(new { value = new string('x', length) }),
            ("X-Custom", "dynamic", "data.value")
        );

        headers.ContainsKey("X-Custom").ShouldBe(isSent);
        VerifyWarnings(isSent ? 0 : 1);
    }

    /// <summary>
    ///     Delivers an event to a subscriber with these properties, and returns the headers it got.
    /// </summary>
    private async Task<Dictionary<string, string>> DeliverWithHeaders(
        string dataJson,
        params (string Name, string Type, string Value)[] properties
    )
    {
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var httpClientFactory = CreateMockHttpClientFactory(captureHeaders: sent =>
        {
            foreach (var (name, values) in sent)
            {
                headers[name] = string.Join(' ', values);
            }
        });
        var service = new HttpEventDeliveryService(httpClientFactory, _formatterFactory, _logger);
        var subscriber = new HttpSubscriberSettings
        {
            Name = "TestSubscriber",
            Endpoint = "https://example.com/webhook",
            Properties = properties.ToDictionary(
                p => p.Name,
                p => new DeliveryPropertySettings { Type = p.Type, Value = p.Value }
            ),
        };
        subscriber.Validate();
        var evt = SimulatorEvent.FromEventGridEvent(
            new EventGridEvent
            {
                Id = "event-1",
                Subject = "/orders/1",
                EventType = "Order.Created",
                EventTime = "2025-01-15T10:30:00Z",
                DataVersion = "1.0",
                Data = JsonSerializer.Deserialize<JsonElement>(dataJson),
            }
        );

        var result = await service.DeliverAsync(
            TestHelpers.CreatePendingDelivery(subscriber, evt),
            CancellationToken.None
        );

        result.Success.ShouldBeTrue();
        return headers;
    }

    private void VerifyWarnings(int count)
    {
        _logger
            .ReceivedCalls()
            .Count(call => call.GetArguments()[0] is LogLevel.Warning)
            .ShouldBe(count);
    }

    private IHttpClientFactory CreateMockHttpClientFactory(
        HttpStatusCode statusCode = HttpStatusCode.OK,
        Exception? throwException = null,
        Action? responseAction = null,
        Action<HttpRequestHeaders>? captureHeaders = null,
        Action<HttpRequestMessage>? captureRequest = null
    )
    {
        var handler = new MockHttpMessageHandler(
            statusCode,
            throwException,
            responseAction,
            captureHeaders,
            captureRequest
        );
        var httpClient = new HttpClient(handler);
        _httpClients.Add(httpClient);

        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient(Arg.Any<string>()).Returns(httpClient);

        return factory;
    }

    private class MockHttpMessageHandler(
        HttpStatusCode statusCode,
        Exception? exception = null,
        Action? responseAction = null,
        Action<HttpRequestHeaders>? captureHeaders = null,
        Action<HttpRequestMessage>? captureRequest = null
    ) : HttpMessageHandler
    {
        private readonly List<HttpResponseMessage> _responses = [];

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken
        )
        {
            captureHeaders?.Invoke(request.Headers);
            captureRequest?.Invoke(request);
            responseAction?.Invoke();

            if (exception != null)
            {
                throw exception;
            }

            var response = new HttpResponseMessage(statusCode)
            {
                Content = new StringContent(""),
                ReasonPhrase = statusCode.ToString(),
            };
            _responses.Add(response);

            return Task.FromResult(response);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                foreach (var response in _responses)
                {
                    response.Dispose();
                }

                _responses.Clear();
            }

            base.Dispose(disposing);
        }
    }
}
