using System.Text.Json;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Domain.Services.Validation;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Fuzzing;

/// <summary>
///     Whatever a publisher sends, it must get an answer rather than an unhandled exception, and
///     every event that's accepted must be deliverable.
/// </summary>
[Trait("Category", "unit")]
[Properties(Arbitrary = [typeof(PublishRequests)], MaxTest = 1000, QuietOnSuccess = true)]
public class PublishRequestFuzzTests
{
    private static readonly EventValidationOrchestrator Orchestrator = CreateOrchestrator();

    private static readonly IEventSchemaFormatter[] Formatters =
    [
        new EventGridSchemaFormatter(new FakeTimeProvider(DateTimeOffset.UnixEpoch)),
        new CloudEventSchemaFormatter(),
    ];

    [Property]
    public void GivenAnyRequest_WhenValidated_ThenItIsAcceptedOrRejectedWithAnError(
        PublishRequest request,
        EventSchema? inputSchema
    )
    {
        var result = Validate(request, inputSchema);

        if (result.IsValid)
        {
            result.Events.ShouldNotBeNullAnd().ShouldNotBeEmpty();
            result.DetectedSchema.ShouldNotBeNull();
        }
        else
        {
            result.ErrorMessage.ShouldNotBeNullOrEmpty();
            result.ErrorCode.ShouldNotBeNullOrEmpty();
            ((int)result.StatusCode.ShouldNotBeNull()).ShouldBeInRange(400, 499);
        }
    }

    [Property]
    public void GivenAnAcceptedRequest_WhenFormattedForDelivery_ThenTheEventIsUnchanged(
        PublishRequest request,
        EventSchema? inputSchema
    )
    {
        foreach (var evt in Validate(request, inputSchema).Events ?? [])
        {
            foreach (var formatter in Formatters)
            {
                using var batch = JsonDocument.Parse(formatter.Serialize(evt));
                using var single = JsonDocument.Parse(formatter.SerializeSingle(evt));

                batch.RootElement.GetArrayLength().ShouldBe(1);
                var delivered = single.RootElement;
                JsonElement.DeepEquals(batch.RootElement[0], delivered).ShouldBeTrue();

                var isEventGrid = formatter.Schema == EventSchema.EventGridSchema;
                var typeProperty = isEventGrid ? "eventType" : "type";
                delivered.GetProperty("id").GetString().ShouldBe(evt.Id);
                delivered.GetProperty(typeProperty).GetString().ShouldBe(evt.EventType);

                // A CloudEvent doesn't have to have one
                if (delivered.TryGetProperty("subject", out var subject))
                {
                    subject.GetString().ShouldBe(evt.Subject);
                }

                // The Event Grid schema has no data_base64, so it's delivered there as the data
                var dataBase64 = evt.CloudEvent?.DataBase64;
                if (!isEventGrid && dataBase64 is not null)
                {
                    delivered.GetProperty("data_base64").GetString().ShouldBe(dataBase64);
                }

                if ((evt.Data ?? (isEventGrid ? dataBase64 : null)) is { } data)
                {
                    JsonElement
                        .DeepEquals(
                            delivered.GetProperty("data"),
                            JsonSerializer.SerializeToElement(data)
                        )
                        .ShouldBeTrue();
                }
            }
        }
    }

    private static EventValidationResult Validate(PublishRequest request, EventSchema? inputSchema)
    {
        var topic = new TopicSettings
        {
            Name = "TestTopic",
            Port = 60101,
            InputSchema = inputSchema,
        };
        return Orchestrator.ValidateEvents(request.ToHttpContext(), topic, request.Body);
    }

    private static EventValidationOrchestrator CreateOrchestrator()
    {
        var detector = new EventSchemaDetector();
        return new EventValidationOrchestrator(
            detector,
            new EventSchemaParserFactory(
                new EventGridSchemaParser(),
                new CloudEventSchemaParser(detector)
            ),
            new RequestBodyValidator(NullLogger<RequestBodyValidator>.Instance),
            new ContentTypeValidator(NullLogger<ContentTypeValidator>.Instance),
            new SimulatorSettings(),
            NullLogger<EventValidationOrchestrator>.Instance
        );
    }
}
