using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.IntegrationTests;

/// <summary>
///     Some JSON can be read but not written back out, so the simulator could never deliver it. The
///     publisher gets a 400 for it, not a 500, or a 200 for an event that never arrives.
/// </summary>
[Trait("Category", "integration")]
[Collection(nameof(IntegrationContextFixtureCollection))]
public class UnwritableEventTests(IntegrationContextFixture factory)
{
    private const int EventGridTopicPort = 60102;
    private const int CloudEventsTopicPort = 60104;

    // Half of a surrogate pair: legal in JSON, but not text that can be encoded as UTF-8
    private const string LoneSurrogate = """{"text":"\ud800"}""";

    private static string Nested(int depth)
    {
        return new string('[', depth) + "1" + new string(']', depth);
    }

    private static string EventGridEvent(string data)
    {
        return $$"""{"id":"1","subject":"s","eventType":"Ignore.Me","eventTime":"2025-01-15T10:30:00Z","data":{{data}}}""";
    }

    private static string CloudEvent(string data)
    {
        return $$"""{"specversion":"1.0","id":"1","source":"s","type":"t","data":{{data}}}""";
    }

    private async Task<HttpResponseMessage> PublishAsync(
        int port,
        string body,
        string contentType = "application/json",
        bool binaryMode = false
    )
    {
        using var client = factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri($"https://localhost:{port}"),
            }
        );

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/events")
        {
            Content = new StringContent(body, Encoding.UTF8),
        };
        request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
        request.Headers.Add(Constants.AegSasKeyHeader, "TheLocal+DevelopmentKey=");

        if (binaryMode)
        {
            request.Headers.Add(Constants.CeSpecVersionHeader, "1.0");
            request.Headers.Add(Constants.CeIdHeader, "1");
            request.Headers.Add(Constants.CeSourceHeader, "s");
            request.Headers.Add(Constants.CeTypeHeader, "t");
        }

        return await client.SendAsync(request);
    }

    private static async Task ShouldBeInvalidJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, body);

        using var document = JsonDocument.Parse(body);
        document
            .RootElement.GetProperty("error")
            .GetProperty("details")[0]
            .GetProperty("code")
            .GetString()
            .ShouldBe(ErrorDetailCodes.InputJsonInvalid);
    }

    [Fact]
    public async Task GivenEventGridDataWithALoneSurrogate_WhenPublished_ThenBadRequest()
    {
        using var response = await PublishAsync(EventGridTopicPort, EventGridEvent(LoneSurrogate));

        await ShouldBeInvalidJsonAsync(response);
    }

    [Theory]
    [InlineData("application/cloudevents+json", false)]
    [InlineData("application/json", true)]
    public async Task GivenCloudEventDataWithALoneSurrogate_WhenPublished_ThenBadRequest(
        string contentType,
        bool binaryMode
    )
    {
        var body = binaryMode ? LoneSurrogate : CloudEvent(LoneSurrogate);

        using var response = await PublishAsync(
            CloudEventsTopicPort,
            body,
            contentType,
            binaryMode
        );

        await ShouldBeInvalidJsonAsync(response);
    }

    [Theory]
    [InlineData(62, HttpStatusCode.OK)]
    [InlineData(63, HttpStatusCode.BadRequest)]
    public async Task GivenNestedData_WhenPublishedAloneOrInAnArray_ThenTheDepthLimitIsTheSame(
        int depth,
        HttpStatusCode expected
    )
    {
        var evt = EventGridEvent(Nested(depth));

        using var alone = await PublishAsync(EventGridTopicPort, evt);
        using var inAnArray = await PublishAsync(EventGridTopicPort, $"[{evt}]");

        alone.StatusCode.ShouldBe(expected);
        inAnArray.StatusCode.ShouldBe(expected);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(65)]
    public async Task GivenBinaryModeDataNestedTooDeeply_WhenPublished_ThenBadRequest(int depth)
    {
        using var response = await PublishAsync(
            CloudEventsTopicPort,
            Nested(depth),
            binaryMode: true
        );

        await ShouldBeInvalidJsonAsync(response);
    }
}
