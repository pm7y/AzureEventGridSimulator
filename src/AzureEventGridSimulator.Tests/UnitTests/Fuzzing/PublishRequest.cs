using System.Text;
using AzureEventGridSimulator.Domain;
using FsCheck;
using FsCheck.Fluent;

namespace AzureEventGridSimulator.Tests.UnitTests.Fuzzing;

/// <summary>
///     A publish request as it arrives off the wire, before anything has checked it.
/// </summary>
/// <param name="ContentType">The Content-Type header, or null to leave it out.</param>
/// <param name="Headers">The other request headers.</param>
/// <param name="Body">The request body.</param>
public sealed record PublishRequest(
    string? ContentType,
    IReadOnlyDictionary<string, string> Headers,
    string Body
)
{
    public HttpContext ToHttpContext()
    {
        var context = new DefaultHttpContext { Request = { ContentType = ContentType } };

        foreach (var (name, value) in Headers)
        {
            context.Request.Headers[name] = value;
        }

        return context;
    }

    // What FsCheck prints for a failing case
    public override string ToString()
    {
        var headers = string.Join(", ", Headers.Select(h => $"{h.Key}: {h.Value}"));
        return $"Content-Type: {ContentType ?? "(none)"}\nHeaders: {headers}\nBody: {Body}";
    }
}

/// <summary>
///     Generates publish requests. Purely random text is nearly always rejected at the first
///     character, so most of these are close to being valid events: the right property names with
///     the wrong types, missing or repeated properties, and awkward strings, numbers and nesting.
/// </summary>
public static class PublishRequests
{
    // System.Text.Json reads and writes JSON up to 64 levels deep unless told otherwise
    private const int JsonDepthLimit = 64;

    private static readonly Gen<string?> ContentTypes = Gen.Frequency(
        (
            9,
            Gen.Elements<string?>(
                "application/json",
                "application/json; charset=utf-8",
                "application/cloudevents+json",
                "application/cloudevents-batch+json; charset=utf-8"
            )
        ),
        (1, Gen.Elements<string?>("Application/CloudEvents+JSON", "text/plain", "", null))
    );

    // The contents of a JSON string, already escaped. The lone surrogates are legal JSON, but
    // can't be turned into text.
    private static readonly Gen<string> JsonStringPart = Gen.Elements(
        "a",
        "Z",
        "7",
        " ",
        ".",
        "/",
        ":",
        "'",
        "<",
        "é",
        "日本",
        "😀",
        @"\n",
        @"\\",
        @"\u0000",
        @"\u001f",
        @"\ud83d\ude00",
        @"\ud800",
        @"\udc00"
    );

    private static readonly Gen<string> JsonString = JsonStringPart
        .ListOf()
        .Select(parts => $"\"{string.Concat(parts.Take(8))}\"");

    private static readonly Gen<string> JsonScalar = Gen.Frequency(
        (4, JsonString),
        (
            3,
            Gen.Elements(
                "null",
                "true",
                "false",
                "0",
                "-0",
                "1.0",
                "1e3",
                "1e999",
                "-1e999",
                "9223372036854775808",
                "\"\"",
                "\" \"",
                "\"2025-01-15T10:30:00Z\"",
                "\"0001-01-01T00:00:00+14:00\"",
                "\"https://example.com/schema/v1\"",
                "\"#/schema/v1\"",
                "\"http://[\""
            )
        )
    );

    // Either side of the depth limit, where an event that can be read might not be writable
    private static readonly Gen<string> DeeplyNestedJson =
        from depth in Gen.Choose(JsonDepthLimit - 4, JsonDepthLimit + 1)
        from open in Gen.Elements("[", "{\"a\":")
        select string.Concat(Enumerable.Repeat(open, depth))
            + "1"
            + new string(open[0] == '[' ? ']' : '}', depth);

    private static readonly string[] EventGridProperties =
    [
        "id",
        "subject",
        "data",
        "eventType",
        "eventTime",
        "dataVersion",
        "metadataVersion",
        "topic",
    ];

    private static readonly string[] CloudEventProperties =
    [
        "specversion",
        "type",
        "source",
        "id",
        "time",
        "subject",
        "datacontenttype",
        "dataschema",
        "data",
        "data_base64",
        "myextension",
    ];

    private static readonly Gen<string> Event = Gen.OneOf(
        EventWith(EventGridProperties),
        EventWith(CloudEventProperties)
    );

    private static readonly Gen<string> Body = Gen.Frequency(
        (6, Event),
        (4, Event.ListOf().Select(events => $"[{string.Join(',', events.Take(3))}]")),
        (3, Damaged(Event)),
        (1, JsonValue(depth: 2)),
        (1, DeeplyNestedJson),
        (1, Gen.Elements("", " ", "[]", "[null]", "{}", "{", "[{},]", "\uFEFF{}"))
    );

    // Percent-encoded, because that's how a CloudEvents header carries anything but plain ASCII
    private static readonly Gen<string> HeaderValue = Gen.Elements(
            "a",
            "1.0",
            "/source",
            " ",
            "%20",
            "%",
            "%zz",
            "%00",
            "%0d%0a",
            "%ff",
            "%ed%a0%80",
            "%F0%9F%98%80",
            "é",
            "2025-01-15T10:30:00Z"
        )
        .ListOf()
        .Select(parts => string.Concat(parts.Take(3)));

    private static readonly Gen<IReadOnlyDictionary<string, string>> BinaryModeHeaders =
        from names in Gen.SubListOf(
            Constants.CeSpecVersionHeader,
            Constants.CeTypeHeader,
            Constants.CeSourceHeader,
            Constants.CeIdHeader,
            Constants.CeTimeHeader,
            Constants.CeSubjectHeader,
            Constants.CeDataContentTypeHeader,
            Constants.CeDataSchemaHeader,
            "ce-myextension",
            "ce-"
        )
        from values in HeaderValue.ArrayOf(names.Count)
        // Usually send every required attribute, so that some requests get past the parser
        from complete in Gen.Frequency((3, Gen.Constant(true)), (1, Gen.Constant(false)))
        select BuildHeaders(names, values, complete);

    private static readonly Gen<IReadOnlyDictionary<string, string>> Headers = Gen.Frequency(
        (3, Gen.Constant<IReadOnlyDictionary<string, string>>(new Dictionary<string, string>())),
        (2, BinaryModeHeaders)
    );

    /// <summary>
    ///     The generator FsCheck uses for <see cref="PublishRequest" /> parameters.
    /// </summary>
    public static Arbitrary<PublishRequest> Arbitrary()
    {
        return Arb.From(
            from contentType in ContentTypes
            from headers in Headers
            from body in Body
            select new PublishRequest(contentType, headers, body),
            Shrink
        );
    }

    /// <summary>
    ///     Any JSON value, nested up to <paramref name="depth" /> levels.
    /// </summary>
    internal static Gen<string> JsonValue(int depth)
    {
        if (depth == 0)
        {
            return JsonScalar;
        }

        var child = JsonValue(depth - 1);
        var property = from name in JsonString from value in child select $"{name}:{value}";

        return Gen.Frequency(
            (4, JsonScalar),
            (1, child.ListOf().Select(items => $"[{string.Join(',', items.Take(4))}]")),
            (1, property.ListOf().Select(items => $"{{{string.Join(',', items.Take(4))}}}"))
        );
    }

    /// <summary>
    ///     An event object. Each property usually has a plausible value, but can be missing, or have
    ///     any other JSON value.
    /// </summary>
    private static Gen<string> EventWith(string[] properties)
    {
        var value = Gen.Frequency(
            (40, Gen.Constant<string?>(null)),
            (2, JsonValue(depth: 2).Select(string? (json) => json)),
            (1, Gen.Constant<string?>(""))
        );

        return from values in value.ArrayOf(properties.Length)
            from data in Gen.Frequency(
                (3, JsonValue(depth: 2)),
                (1, DeeplyNestedJson),
                (1, Gen.Constant(""))
            )
            from repeated in Gen.Frequency((9, Gen.Constant(false)), (1, Gen.Constant(true)))
            select BuildEvent(properties, values, data, repeated);
    }

    private static string BuildEvent(
        string[] properties,
        string?[] values,
        string data,
        bool repeatProperties
    )
    {
        var pairs = properties
            .Zip(values, (name, value) => (Name: name, Value: value ?? UsualValue(name, data)))
            .Where(p => p.Value.Length > 0)
            .Select(p => $"\"{p.Name}\":{p.Value}")
            .ToList();

        return $"{{{string.Join(',', repeatProperties ? [.. pairs, .. pairs] : pairs)}}}";
    }

    /// <summary>
    ///     A value that Azure accepts for the property, or an empty string to leave it out. The
    ///     data is given, and can be empty too.
    /// </summary>
    private static string UsualValue(string property, string data)
    {
        return property switch
        {
            "data" => data,
            "eventTime" or "time" => "\"2025-01-15T10:30:00Z\"",
            "metadataVersion" => "\"1\"",
            "dataschema" => "\"https://example.com/schema/v1\"",
            // Publishers mustn't set the topic
            "topic" => "",
            _ => $"\"{property}-value\"",
        };
    }

    /// <summary>
    ///     Deletes, repeats or replaces one character.
    /// </summary>
    private static Gen<string> Damaged(Gen<string> json)
    {
        return from text in json
            from position in Gen.Choose(0, text.Length - 1)
            from replacement in Gen.Elements("", "{", "}", "[", "]", "\"", ",", ":", "\\", "\0")
            select AsReceived(text[..position] + replacement + text[(position + 1)..]);
    }

    /// <summary>
    ///     The simulator decodes a request body as UTF-8, so it can never contain half a surrogate
    ///     pair. Cutting a character in two would, unless it goes through the same decoding.
    /// </summary>
    private static string AsReceived(string text)
    {
        return Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text));
    }

    private static IReadOnlyDictionary<string, string> BuildHeaders(
        IEnumerable<string> names,
        string[] values,
        bool complete
    )
    {
        var headers = names
            .Zip(values)
            .ToDictionary(h => h.First, h => h.Second, StringComparer.OrdinalIgnoreCase);

        if (complete)
        {
            foreach (
                var name in new[]
                {
                    Constants.CeSpecVersionHeader,
                    Constants.CeTypeHeader,
                    Constants.CeSourceHeader,
                    Constants.CeIdHeader,
                }
            )
            {
                if (string.IsNullOrEmpty(headers.GetValueOrDefault(name)))
                {
                    headers[name] = "value";
                }
            }
        }

        return headers;
    }

    /// <summary>
    ///     Offers smaller versions of a failing request: without a header, or without part of the
    ///     body.
    /// </summary>
    private static IEnumerable<PublishRequest> Shrink(PublishRequest request)
    {
        foreach (var name in request.Headers.Keys)
        {
            yield return request with
            {
                Headers = request
                    .Headers.Where(h => h.Key != name)
                    .ToDictionary(h => h.Key, h => h.Value, StringComparer.OrdinalIgnoreCase),
            };
        }

        for (var length = request.Body.Length / 2; length > 0; length /= 2)
        {
            for (var start = 0; start + length <= request.Body.Length; start += length)
            {
                yield return request with
                {
                    Body = AsReceived(request.Body.Remove(start, length)),
                };
            }
        }
    }
}
