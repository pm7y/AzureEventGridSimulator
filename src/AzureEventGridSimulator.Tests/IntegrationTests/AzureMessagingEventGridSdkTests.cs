using System.Globalization;
using System.Net;
using Azure;
using Azure.Core.Pipeline;
using Azure.Messaging.EventGrid;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.IntegrationTests;

/// <summary>
///     Publishes events through the Azure.Messaging.EventGrid SDK. The SDK's HttpClientTransport
///     accepts any HttpMessageHandler, so its requests go to the in-process test server instead of
///     a socket, and no simulator process, certificate or free port is needed. The simulator picks
///     the topic from the request's port, so the URI still names the topic's port.
/// </summary>
[Trait("Category", "integration")]
[Collection(nameof(IntegrationContextFixtureCollection))]
public class AzureMessagingEventGridSdkTests(IntegrationContextFixture factory)
{
    // ATopicWithATestSubscriber in appsettings.test.json
    private static readonly Uri TopicEndpoint = new("https://localhost:60101/api/events");

    private EventGridPublisherClient CreateClient(string key)
    {
        return new EventGridPublisherClient(
            TopicEndpoint,
            new AzureKeyCredential(key),
            CreateOptions()
        );
    }

    private EventGridPublisherClient CreateSasClient(string key, DateTimeOffset expiresOn)
    {
        // The SDK mints the token, so these tests check the format real clients send
        var token = new EventGridSasBuilder(TopicEndpoint, expiresOn).GenerateSas(
            new AzureKeyCredential(key)
        );

        return new EventGridPublisherClient(
            TopicEndpoint,
            new AzureSasCredential(token),
            CreateOptions()
        );
    }

    private EventGridPublisherClientOptions CreateOptions()
    {
        return new EventGridPublisherClientOptions
        {
            Transport = new HttpClientTransport(factory.Server.CreateHandler()),
            Retry = { MaxRetries = 0 },
        };
    }

    [Fact]
    public async Task GivenValidEvent_WhenUriContainsNonStandardPort_ThenItShouldBeAccepted()
    {
        var client = CreateClient("TheLocal+DevelopmentKey=");

        var response = await client.SendEventAsync(
            new EventGridEvent("/the/subject", "The.Event.Type", "v1", new { Id = 1, Foo = "Bar" })
        );

        response.Status.ShouldBe((int)HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenValidEvents_WhenUriContainsNonStandardPort_TheyShouldBeAccepted()
    {
        var client = CreateClient("TheLocal+DevelopmentKey=");

        var events = new[]
        {
            new EventGridEvent(
                "/the/subject1",
                "The.Event.Type1",
                "v1",
                new { Id = 1, Foo = "Bar" }
            ),
            new EventGridEvent(
                "/the/subject2",
                "The.Event.Type2",
                "v1",
                new { Id = 2, Foo = "Baz" }
            ),
        };

        var response = await client.SendEventsAsync(events);

        response.Status.ShouldBe((int)HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenValidEvent_WhenKeyIsWrong_ThenItShouldNotBeAccepted()
    {
        var client = CreateClient("TheWrongLocal+DevelopmentKey=");

        var exception = await Should.ThrowAsync<RequestFailedException>(async () =>
        {
            await client.SendEventAsync(
                new EventGridEvent(
                    "/the/subject",
                    "The.Event.Type",
                    "v1",
                    new { Id = 1, Foo = "Bar" }
                )
            );
        });

        exception.Status.ShouldBe((int)HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task GivenSasTokenFromTheSdk_WhenEventIsSent_ThenItShouldBeAccepted()
    {
        var client = CreateSasClient(
            "TheLocal+DevelopmentKey=",
            DateTimeOffset.UtcNow.AddMinutes(5)
        );

        var response = await client.SendEventAsync(
            new EventGridEvent("/the/subject", "The.Event.Type", "v1", new { Id = 1, Foo = "Bar" })
        );

        response.Status.ShouldBe((int)HttpStatusCode.OK);
    }

    [Theory]
    [InlineData("en-AU")]
    [InlineData("de-DE")]
    public async Task GivenSasTokenFromTheSdk_WhenCurrentCultureIsDayFirst_ThenItShouldBeAccepted(
        string culture
    )
    {
        // The SDK writes the expiry month first whatever the culture. If that ever changed, the
        // 31st couldn't be misread as a month, so this would fail rather than pass by luck.
        var expiresOn = new DateTimeOffset(
            DateTimeOffset.UtcNow.Year + 1,
            12,
            31,
            13,
            0,
            0,
            TimeSpan.Zero
        );
        var originalCulture = CultureInfo.CurrentCulture;

        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var client = CreateSasClient("TheLocal+DevelopmentKey=", expiresOn);

            var response = await client.SendEventAsync(
                new EventGridEvent(
                    "/the/subject",
                    "The.Event.Type",
                    "v1",
                    new { Id = 1, Foo = "Bar" }
                )
            );

            response.Status.ShouldBe((int)HttpStatusCode.OK);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
        }
    }

    [Fact]
    public async Task GivenSasTokenFromTheSdk_WhenKeyIsWrong_ThenItShouldNotBeAccepted()
    {
        var client = CreateSasClient(
            "TheWrongLocal+DevelopmentKey",
            DateTimeOffset.UtcNow.AddMinutes(5)
        );

        var exception = await Should.ThrowAsync<RequestFailedException>(async () =>
        {
            await client.SendEventAsync(
                new EventGridEvent(
                    "/the/subject",
                    "The.Event.Type",
                    "v1",
                    new { Id = 1, Foo = "Bar" }
                )
            );
        });

        exception.Status.ShouldBe((int)HttpStatusCode.Unauthorized);
        exception.Message.ShouldContain("SAS token signature is invalid");
    }

    [Fact]
    public async Task GivenSasTokenFromTheSdk_WhenItHasExpired_ThenItShouldNotBeAccepted()
    {
        var client = CreateSasClient(
            "TheLocal+DevelopmentKey=",
            DateTimeOffset.UtcNow.AddMinutes(-5)
        );

        var exception = await Should.ThrowAsync<RequestFailedException>(async () =>
        {
            await client.SendEventAsync(
                new EventGridEvent(
                    "/the/subject",
                    "The.Event.Type",
                    "v1",
                    new { Id = 1, Foo = "Bar" }
                )
            );
        });

        exception.Status.ShouldBe((int)HttpStatusCode.Unauthorized);
        exception.Message.ShouldContain("SAS token has expired");
    }
}
