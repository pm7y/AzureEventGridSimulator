using System.Security.Cryptography;
using System.Text;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Infrastructure.Middleware;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using Microsoft.Net.Http.Headers;
using NSubstitute;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Middleware;

/// <summary>
///     Tokens whose expiry is a date, as real clients send them. Most are the recorded output of the
///     Azure SDK and of the Microsoft Learn samples, rather than being built here, so these tests
///     can't share a mistake with the validator.
/// </summary>
[Trait("Category", "unit")]
public class SasKeyValidatorDateExpiryTokenTests : SasKeyValidatorTestBase
{
    // EventGridSasBuilder.GenerateSas in Azure.Messaging.EventGrid 5.0.0. '%e2%80%af' is the
    // narrow no-break space that some platforms put before AM/PM.
    private const string SdkToken =
        "r=https%3a%2f%2flocalhost%3a60101%2fapi%2fevents%3fapi-version%3d2018-01-01&e=1%2f1%2f2030+1%3a00%3a00%e2%80%afPM+%2b00%3a00&s=TVFrz7gddC0mYGPCOt5FLqqdX7Ga%2fBMOHsMYoAHpaKM%3d";

    // As above, for an expiry given in a +10:00 offset
    private const string SdkTokenWithOffset =
        "r=https%3a%2f%2flocalhost%3a60101%2fapi%2fevents%3fapi-version%3d2018-01-01&e=1%2f1%2f2030+11%3a00%3a00%e2%80%afPM+%2b10%3a00&s=2SpzyNEO%2bBSkftxHHTqk7An5jg4qVAPR06CNajawXC0%3d";

    // The Microsoft Learn C# sample, run with its narrow no-break space swapped for the plain space
    // that other platforms put before AM/PM
    private const string LearnCSharpToken =
        "r=https%3a%2f%2flocalhost%3a60101%2fapi%2fevents&e=1%2f1%2f2030+1%3a00%3a00+PM&s=mlgzGJfqjSFFsSJBBu5B0pB1cn0mDqSOXUetAt3NPYM%3d";

    // The same sample, run unchanged on macOS
    private const string LearnCSharpTokenWithNarrowSpace =
        "r=https%3a%2f%2flocalhost%3a60101%2fapi%2fevents&e=1%2f1%2f2030+1%3a00%3a00%e2%80%afPM&s=ieTxZCo5i%2bKPV%2ffpOuegoGsn9MMMbOJa4SYSNUKSBSU%3d";

    // The Microsoft Learn Python sample
    private const string LearnPythonToken =
        "r=https%3A%2F%2Flocalhost%3A60101%2Fapi%2Fevents&e=2030-01-01T13%3A00%3A00.123456&s=iIy4oK4Ps6ocOxWFf9K%2FfySX67VbECl8Clk36mDenOA%3D";

    // When every token above expires (the Python one a fraction of a second later)
    private static readonly DateTimeOffset Expiry = new(2030, 1, 1, 13, 0, 0, TimeSpan.Zero);

    public static TheoryData<string> Tokens =>
        [
            SdkToken,
            SdkTokenWithOffset,
            LearnCSharpToken,
            LearnCSharpTokenWithNarrowSpace,
            LearnPythonToken,
        ];

    private SasValidationResult Validate(
        string token,
        DateTimeOffset now,
        string topicKey = ValidTopicKey
    )
    {
        var validator = new SasKeyValidator(new FakeTimeProvider(now), Logger);
        var headers = new HeaderDictionary { { Constants.AegSasTokenHeader, token } };

        return validator.Validate(headers, topicKey);
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void GivenTokenWithDateExpiry_WhenSentAsAegSasTokenJustBeforeExpiry_ThenReturnsTrue(
        string token
    )
    {
        var result = Validate(token, Expiry.AddSeconds(-1));

        result.ShouldBe(Valid);
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void GivenTokenWithDateExpiry_WhenSentAsAuthorizationHeaderJustBeforeExpiry_ThenReturnsTrue(
        string token
    )
    {
        var validator = new SasKeyValidator(new FakeTimeProvider(Expiry.AddSeconds(-1)), Logger);
        var headers = new HeaderDictionary
        {
            { HeaderNames.Authorization, $"{Constants.SasAuthorizationType} {token}" },
        };

        var result = validator.Validate(headers, ValidTopicKey);

        result.ShouldBe(Valid);
    }

    [Theory]
    [InlineData("1%2f1%2f2030+1%3a00%3a00%e2%80%afPM+%2b00%3a00")]
    [InlineData("1%2f1%2f2030+1%3a00%3a00+PM+%2b00%3a00")]
    public void GivenSdkShapedToken_WhenSpaceBeforeAmPmIsNarrowOrPlain_ThenReturnsTrue(
        string encodedExpiry
    )
    {
        // Which space the SDK writes depends on the platform it runs on, so build both here
        // to check them on every OS
        var unsignedToken =
            $"r=https%3a%2f%2flocalhost%3a60101%2fapi%2fevents%3fapi-version%3d2018-01-01&e={encodedExpiry}";
        var signature = Convert.ToBase64String(
            HMACSHA256.HashData(
                Convert.FromBase64String(ValidTopicKey),
                Encoding.UTF8.GetBytes(unsignedToken)
            )
        );

        var result = Validate(
            $"{unsignedToken}&s={Uri.EscapeDataString(signature)}",
            Expiry.AddSeconds(-1)
        );

        result.ShouldBe(Valid);
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void GivenTokenWithDateExpiry_WhenValidatedJustAfterExpiry_ThenFailsWithTokenExpired(
        string token
    )
    {
        var result = Validate(token, Expiry.AddSeconds(1));

        result.ShouldBe(Failed(SasValidationFailureReason.TokenExpired));
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void GivenTokenWithDateExpiry_WhenResourceIsTamperedWith_ThenFailsWithSignatureMismatch(
        string token
    )
    {
        var result = Validate(token.Replace("60101", "60102"), Expiry.AddSeconds(-1));

        result.ShouldBe(Failed(SasValidationFailureReason.SignatureMismatch));
    }

    [Theory]
    [MemberData(nameof(Tokens))]
    public void GivenTokenWithDateExpiry_WhenExpiryIsTamperedWith_ThenFailsWithSignatureMismatch(
        string token
    )
    {
        // Pushing the expiry back a year gets past the expiry check, but not the signature
        var result = Validate(token.Replace("2030", "2031"), Expiry.AddSeconds(1));

        result.ShouldBe(Failed(SasValidationFailureReason.SignatureMismatch));
    }

    [Fact]
    public void GivenTokenWithDateExpiry_WhenTopicKeyIsNotBase64_ThenFailsWithInvalidBase64()
    {
        var result = Validate(LearnCSharpToken, Expiry.AddSeconds(-1), "not-a-base64-key!");

        result.ShouldBe(Failed(SasValidationFailureReason.InvalidBase64));
    }

    [Fact]
    public void GivenTokenWithDateExpiryAndWrongSignature_WhenValidated_ThenLogsStringToSignButNotExpectedSignature()
    {
        var parts = LearnCSharpToken.Split("&s=");
        var expectedSignature = Uri.UnescapeDataString(parts[1]);

        var result = Validate($"{parts[0]}&s=not-the-signature", Expiry.AddSeconds(-1));

        result.ShouldBe(Failed(SasValidationFailureReason.SignatureMismatch));
        Logger
            .Received()
            .Log(
                LogLevel.Debug,
                Arg.Any<EventId>(),
                Arg.Is<object>(o => o != null && string.Concat(o).Contains($"'{parts[0]}'")),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
        Logger
            .DidNotReceive()
            .Log(
                Arg.Any<LogLevel>(),
                Arg.Any<EventId>(),
                Arg.Is<object>(o => o != null && string.Concat(o).Contains(expectedSignature)),
                Arg.Any<Exception?>(),
                Arg.Any<Func<object, Exception?, string>>()
            );
    }
}
