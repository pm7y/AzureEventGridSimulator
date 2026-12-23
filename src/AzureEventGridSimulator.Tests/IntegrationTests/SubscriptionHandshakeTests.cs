using System.Net;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Domain.Commands;
using AzureEventGridSimulator.Domain.Services;
using AzureEventGridSimulator.Infrastructure;
using AzureEventGridSimulator.Infrastructure.Mediator;
using AzureEventGridSimulator.Infrastructure.Settings;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using Microsoft.AspNetCore.Mvc.Testing;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.IntegrationTests;

/// <summary>
///     End-to-end coverage of the subscription validation handshake: the
///     synchronous echo flow (subscriber returns the validation code in the
///     response) and the manual flow (subscriber calls the /validate URL).
/// </summary>
[Trait("Category", "integration")]
[Collection(nameof(IntegrationContextFixtureCollection))]
public class SubscriptionHandshakeTests(IntegrationContextFixture factory)
{
    private HttpSubscriberSettings GetSubscriber(string name)
    {
        var settings = factory.Services.GetRequiredService<SimulatorSettings>();
        return settings
            .Topics.Single(t => t.Name == "DeliveryFlowTopic")
            .Subscribers.HttpSubscribers.Single(s => s.Name == name);
    }

    private HttpClient CreateTopicClient(int port = 60102)
    {
        return factory.CreateClient(
            new WebApplicationFactoryClientOptions
            {
                BaseAddress = new Uri($"https://localhost:{port}"),
            }
        );
    }

    private async Task TriggerValidationSweep()
    {
        var mediator = factory.Services.GetRequiredService<IMediator>();
        await mediator.Send(new ValidateAllSubscriptionsCommand());
    }

    private static async Task WaitForStatus(
        HttpSubscriberSettings subscriber,
        SubscriptionValidationStatus status
    )
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (subscriber.ValidationStatus != status)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20), timeout.Token);
        }
    }

    [Fact]
    public async Task GivenSubscriberEchoesValidationCode_WhenValidationRuns_ThenSubscriberIsValidated()
    {
        // The capturing handler echoes the validation code back for the
        // echo-handshaker.test endpoint (the synchronous handshake).
        await TriggerValidationSweep();

        GetSubscriber("EchoHandshaker")
            .ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);

        // Other tests in the collection publish events that are delivered to the
        // same host, so pick out the validation event by its payload
        var validationRequest = factory.OutboundHttp.Requests.FirstOrDefault(r =>
            r.Url.StartsWith("https://echo-handshaker.test", StringComparison.OrdinalIgnoreCase)
            && r.Body.Contains(
                "Microsoft.EventGrid.SubscriptionValidationEvent",
                StringComparison.Ordinal
            )
        );

        var captured = validationRequest.ShouldNotBeNullAnd("no validation event was sent");
        captured.Headers[Constants.AegEventTypeHeader].ShouldBe(Constants.ValidationEventType);
        captured.Body.ShouldContain("Microsoft.EventGrid.SubscriptionValidationEvent");
        captured.Body.ShouldContain("validationCode");
        captured.Body.ShouldContain("validationUrl");
    }

    [Fact]
    public void GivenTheSimulatorsNamedHttpClient_WhenCreated_ThenItTimesOutAfter60Seconds()
    {
        // Subscription validation and webhook delivery both send through this client
        using var client = factory
            .Services.GetRequiredService<IHttpClientFactory>()
            .CreateClient(Constants.HttpClientName);

        client.Timeout.ShouldBe(TimeSpan.FromSeconds(60));
    }

    [Fact]
    public async Task GivenSubscriberThatDoesNotEcho_WhenValidationUrlIsCalledWithCorrectCode_ThenValidated()
    {
        // The manual flow: the subscriber didn't echo synchronously, so it calls
        // the /validate?id=<code> URL from the validation event instead.
        // This is the only test that validates ManualHandshaker, so until it does, the
        // subscriber is waiting whatever order the tests run in. The sweep at startup may
        // still be going, hence the wait.
        var subscriber = GetSubscriber("ManualHandshaker");
        var client = CreateTopicClient();
        await TriggerValidationSweep();
        await WaitForStatus(subscriber, SubscriptionValidationStatus.AwaitingManualAction);

        var response = await client.GetAsync($"/validate?id={subscriber.ValidationCode}");

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadAsStringAsync()).ShouldContain("successfully validated");
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);

        // Nothing undoes a manual validation, not even another sweep
        await TriggerValidationSweep();
        subscriber.ValidationStatus.ShouldBe(SubscriptionValidationStatus.ValidationSuccessful);
    }

    [Fact]
    public void GivenTheHost_WhenBuilt_ThenItOwnsTheValidationRetryServiceTheHandlerUses()
    {
        // If the host had its own instance, stopping it wouldn't stop the handler's retries
        factory
            .Services.GetServices<IHostedService>()
            .ShouldContain(
                factory.Services.GetRequiredService<SubscriptionValidationRetryService>()
            );
    }

    [Fact]
    public async Task GivenWrongValidationCode_WhenValidationUrlIsCalled_ThenBadRequest()
    {
        var client = CreateTopicClient();

        var response = await client.GetAsync($"/validate?id={Guid.NewGuid()}");

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            "The validation code was not correct"
        );
    }

    [Theory]
    [InlineData(60199)] // no topic on this port, e.g. a dedicated dashboardPort
    [InlineData(60103)] // DisabledTopic's port
    public async Task GivenPortWithNoEnabledTopic_WhenValidationUrlIsCalled_ThenNotFound(int port)
    {
        var client = CreateTopicClient(port);

        var response = await client.GetAsync($"/validate?id={Guid.NewGuid()}");

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        (await response.Content.ReadAsStringAsync()).ShouldContain(
            ErrorDetailCodes.ResourceNotFound
        );
    }
}
