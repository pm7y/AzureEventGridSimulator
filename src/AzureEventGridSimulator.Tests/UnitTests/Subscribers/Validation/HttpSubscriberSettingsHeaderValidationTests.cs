using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Subscribers.Validation;

[Trait("Category", "unit")]
public class HttpSubscriberSettingsHeaderValidationTests
{
    private static HttpSubscriberSettings CreateSettings(
        params (string Name, string Type, string Value)[] properties
    )
    {
        return new HttpSubscriberSettings
        {
            Name = "TestSubscriber",
            Endpoint = "https://example.com/webhook",
            Properties = properties.ToDictionary(
                p => p.Name,
                p => new DeliveryPropertySettings { Type = p.Type, Value = p.Value }
            ),
        };
    }

    [Theory]
    [InlineData("Authorization", "static", "BEARER SlAV32hkKG==")]
    [InlineData("X-Api-Key", "static", "secret")]
    [InlineData("User-Agent", "static", "my-agent/1.0")]
    [InlineData("Channel", "dynamic", "data.system")]
    public void GivenHeader_WhenValidated_ThenItIsAccepted(string name, string type, string value)
    {
        Should.NotThrow(() => CreateSettings((name, type, value)).Validate());
    }

    [Theory]
    [InlineData("aeg-event-type")]
    [InlineData("AEG-Custom")]
    [InlineData("Host")]
    [InlineData("connection")]
    [InlineData("Expect")]
    [InlineData("Transfer-Encoding")]
    [InlineData("Content-Type")]
    [InlineData("Content-Length")]
    [InlineData("Bad Name")]
    [InlineData("Bad:Name")]
    [InlineData("")]
    public void GivenHeaderNameThatCannotBeUsed_WhenValidated_ThenThrowsNamingIt(string name)
    {
        var exception = Should.Throw<ArgumentException>(() =>
            CreateSettings((name, "static", "value")).Validate()
        );

        exception.Message.ShouldContain($"'{name}'");
        exception.Message.ShouldContain("TestSubscriber");
    }

    [Theory]
    [InlineData("a\r\nX-Injected: 1")]
    [InlineData("Jos\u00e9")]
    [InlineData("null\0")]
    public void GivenStaticValueThatCannotBeSent_WhenValidated_ThenThrowsWithoutShowingIt(
        string value
    )
    {
        var exception = Should.Throw<ArgumentException>(() =>
            CreateSettings(("X-Custom", "static", value)).Validate()
        );

        exception.Message.ShouldContain("'X-Custom'");
        exception.Message.ShouldNotContain(value);
    }

    [Theory]
    [InlineData(4096, true)]
    [InlineData(4097, false)]
    public void GivenLongStaticValue_WhenValidated_ThenAzuresLimitApplies(int length, bool isValid)
    {
        var settings = CreateSettings(("X-Custom", "static", new string('x', length)));

        if (isValid)
        {
            Should.NotThrow(settings.Validate);
        }
        else
        {
            Should.Throw<ArgumentException>(settings.Validate).Message.ShouldContain("4096");
        }
    }

    [Theory]
    [InlineData(10, true)]
    [InlineData(11, false)]
    public void GivenSeveralHeaders_WhenValidated_ThenAzuresLimitApplies(int count, bool isValid)
    {
        var settings = CreateSettings([
            .. Enumerable.Range(1, count).Select(i => ($"X-Custom-{i}", "static", "value")),
        ]);

        if (isValid)
        {
            Should.NotThrow(settings.Validate);
        }
        else
        {
            Should.Throw<ArgumentException>(settings.Validate).Message.ShouldContain("at most 10");
        }
    }

    [Fact]
    public void GivenTheSameHeaderInAnotherCase_WhenValidated_ThenThrows()
    {
        var settings = CreateSettings(("X-Custom", "static", "1"), ("x-custom", "static", "2"));

        Should.Throw<ArgumentException>(settings.Validate).Message.ShouldContain("more than once");
    }

    [Fact]
    public void GivenUnknownPropertyType_WhenValidated_ThenThrows()
    {
        Should
            .Throw<ArgumentException>(CreateSettings(("X-Custom", "secret", "1")).Validate)
            .Message.ShouldContain("'static' or 'dynamic'");
    }
}
