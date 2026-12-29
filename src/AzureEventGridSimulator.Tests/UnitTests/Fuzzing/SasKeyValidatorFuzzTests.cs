using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Web;
using AzureEventGridSimulator.Domain;
using AzureEventGridSimulator.Infrastructure.Middleware;
using AzureEventGridSimulator.Tests.UnitTests.Common;
using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Net.Http.Headers;
using Shouldly;
using Xunit;

namespace AzureEventGridSimulator.Tests.UnitTests.Fuzzing;

/// <summary>
///     An authentication header sent by someone who doesn't have the topic's key.
/// </summary>
public sealed record ForgedHeader(string Name, string Value);

/// <summary>
///     The parts of a SAS token that its signature covers, and a change to make to them.
/// </summary>
public sealed record TokenToSign(
    string Resource,
    TimeSpan Lifetime,
    int ChangeAt,
    char ChangeTo,
    bool UseAuthorizationHeader
);

/// <summary>
///     Only a request that holds the topic's key gets in, whatever its headers contain.
/// </summary>
[Trait("Category", "unit")]
[Properties(Arbitrary = [typeof(SasKeyValidatorFuzzTests)], MaxTest = 1000, QuietOnSuccess = true)]
public class SasKeyValidatorFuzzTests
{
    private const string TopicKey = "TheLocal+DevelopmentKey=";

    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly SasKeyValidator Validator = new(
        new FakeTimeProvider(Now),
        NullLogger<SasKeyValidator>.Instance
    );

    public static Arbitrary<ForgedHeader> ForgedHeaders()
    {
        var value = Gen.Elements(
                "r=",
                "e=",
                "s=",
                "&",
                "=",
                "+",
                "%",
                "%zz",
                "%26",
                "%00",
                "%0a",
                "%ed%a0%80",
                "\u001b",
                "é",
                "https%3a%2f%2flocalhost%3a60101%2fapi%2fevents",
                "9999-12-31T23:59:59-14:00",
                "1893502800000",
                "253402300800",
                "-9223372036854775808",
                "9223372036854775807",
                "9223372036854775808",
                "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA%3d",
                "TheLocal",
                "SharedAccessSignature ",
                "Bearer "
            )
            .ListOf()
            .Select(parts => string.Concat(parts.Take(10)));

        var futureExpiry = Gen.Elements(
            "1%2f1%2f2030+1%3a00%3a00+PM+%2b00%3a00",
            "2030-01-01T13:00:00Z",
            "1893502800"
        );

        // Usually the three parameters in place and in date, so that many reach the signature check
        var token = Gen.Frequency(
            (1, value),
            (
                2,
                from resource in value
                from expiry in Gen.OneOf(value, futureExpiry)
                from signature in value
                select $"r={resource}&e={expiry}&s={signature}"
            )
        );

        return Arb.From(
            from header in Gen.Elements(
                (Constants.AegSasKeyHeader, ""),
                (Constants.AegSasTokenHeader, ""),
                (HeaderNames.Authorization, ""),
                (HeaderNames.Authorization, "SharedAccessSignature ")
            )
            from text in token
            select new ForgedHeader(header.Item1, header.Item2 + text)
        );
    }

    public static Arbitrary<TokenToSign> TokensToSign()
    {
        return Arb.From(
            from resource in Gen.Elements("https://", "a", "/", "?", "&", "=", "+", "%", " ", "é")
                .NonEmptyListOf()
            from seconds in Gen.Choose(1, int.MaxValue)
            from changeAt in Gen.Choose(0, int.MaxValue)
            from changeTo in Gen.Choose(' ', '~')
            from useAuthorizationHeader in Gen.Elements(true, false)
            select new TokenToSign(
                string.Concat(resource),
                TimeSpan.FromSeconds(seconds),
                changeAt,
                (char)changeTo,
                useAuthorizationHeader
            )
        );
    }

    [Property]
    public void GivenAForgedHeader_WhenValidated_ThenItIsRejectedWithAReason(ForgedHeader header)
    {
        var result = Validate(header.Name, header.Value);

        result.IsValid.ShouldBeFalse();
        result.FailureReason.ShouldNotBeNull();
    }

    [Property]
    public void GivenATokenSignedWithTheTopicKey_WhenValidated_ThenItIsAccepted(TokenToSign token)
    {
        var signedText = SignedText(token, Now + token.Lifetime);

        ValidateToken(token, signedText, Sign(signedText)).ShouldBe(new SasValidationResult(true));
    }

    [Property]
    public void GivenAnExpiredToken_WhenValidated_ThenItIsRejectedAsExpired(TokenToSign token)
    {
        var signedText = SignedText(token, Now - token.Lifetime);

        ValidateToken(token, signedText, Sign(signedText))
            .ShouldBe(new SasValidationResult(false, SasValidationFailureReason.TokenExpired));
    }

    [Property]
    public void GivenASignedToken_WhenOneCharacterIsChanged_ThenItIsRejected(TokenToSign token)
    {
        var signedText = SignedText(token, Now + token.Lifetime);
        var signature = Sign(signedText);

        var changed = signedText.ToCharArray();
        var position = token.ChangeAt % changed.Length;
        // A different character, even when ChangeTo is the one that's already there
        changed[position] = changed[position] == token.ChangeTo ? '~' : token.ChangeTo;
        if (changed[position] == signedText[position])
        {
            changed[position] = '!';
        }

        ValidateToken(token, new string(changed), signature).IsValid.ShouldBeFalse();
    }

    // The form the Azure SDK sends: an en-US date with an offset
    private static string SignedText(TokenToSign token, DateTimeOffset expiry)
    {
        var date = expiry.ToString("M/d/yyyy h:mm:ss tt zzz", CultureInfo.InvariantCulture);
        return $"r={HttpUtility.UrlEncode(token.Resource)}&e={HttpUtility.UrlEncode(date)}";
    }

    private static string Sign(string signedText)
    {
        return Convert.ToBase64String(
            HMACSHA256.HashData(
                Convert.FromBase64String(TopicKey),
                Encoding.UTF8.GetBytes(signedText)
            )
        );
    }

    private static SasValidationResult ValidateToken(
        TokenToSign token,
        string signedText,
        string signature
    )
    {
        var value = $"{signedText}&s={HttpUtility.UrlEncode(signature)}";
        return token.UseAuthorizationHeader
            ? Validate(HeaderNames.Authorization, $"SharedAccessSignature {value}")
            : Validate(Constants.AegSasTokenHeader, value);
    }

    private static SasValidationResult Validate(string name, string value)
    {
        return Validator.Validate(new HeaderDictionary { [name] = value }, TopicKey);
    }
}
