using System.Text.Json;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

namespace AzureEventGridSimulator.Domain.Services.Delivery;

/// <summary>
///     Resolves static and dynamic delivery properties, for Service Bus and Event Hub messages
///     (application properties) and webhook requests (headers).
/// </summary>
public class DeliveryPropertyResolver
{
    /// <summary>
    ///     Resolves all delivery properties for a given event.
    /// </summary>
    /// <param name="properties">
    ///     The property configurations.
    /// </param>
    /// <param name="evt">
    ///     The event to extract dynamic property values from.
    /// </param>
    /// <returns>
    ///     A dictionary of resolved property names and values.
    /// </returns>
    public Dictionary<string, object> ResolveProperties(
        Dictionary<string, DeliveryPropertySettings>? properties,
        SimulatorEvent evt
    )
    {
        var result = new Dictionary<string, object>();

        if (properties == null)
        {
            return result;
        }

        foreach (var (name, setting) in properties)
        {
            var value = ResolveProperty(setting, evt);
            if (value != null)
            {
                result[name] = value;
            }
        }

        return result;
    }

    /// <summary>
    ///     Resolves a single delivery property value.
    /// </summary>
    /// <param name="setting">
    ///     The property configuration.
    /// </param>
    /// <param name="evt">
    ///     The event to extract dynamic property values from.
    /// </param>
    /// <returns>
    ///     The resolved property value, or null if not found.
    /// </returns>
    public object? ResolveProperty(DeliveryPropertySettings setting, SimulatorEvent evt)
    {
        if (setting == null)
        {
            return null;
        }

        if (setting.IsStatic)
        {
            return setting.Value;
        }

        if (setting.IsDynamic)
        {
            return GetValueFromEvent(evt, setting.Value, ConvertJsonElement);
        }

        return null;
    }

    /// <summary>
    ///     Resolves a delivery property to the text of an HTTP header. Unlike a message property,
    ///     it has no type, so a value from the event data keeps the exact text that was sent.
    /// </summary>
    /// <param name="setting">
    ///     The property configuration.
    /// </param>
    /// <param name="evt">
    ///     The event to extract dynamic property values from.
    /// </param>
    /// <returns>
    ///     The text, or null if the property wasn't found or isn't a string, number or boolean.
    /// </returns>
    internal static string? ResolveHeaderValue(DeliveryPropertySettings setting, SimulatorEvent evt)
    {
        if (setting.IsStatic)
        {
            return setting.Value;
        }

        return GetValueFromEvent(evt, setting.Value, GetHeaderText) switch
        {
            string text => text,
            // The path was just "data"
            JsonElement data => GetHeaderText(data),
            _ => null,
        };
    }

    /// <summary>
    ///     Gets a value from an event using a property path (e.g., "Subject", "data.customerId").
    ///     Uses the same property access pattern as the filter extensions.
    /// </summary>
    private static object? GetValueFromEvent(
        SimulatorEvent evt,
        string? path,
        Func<JsonElement, object?> convertDataValue
    )
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        // Handle top-level properties
        switch (path)
        {
            case "Id":
            case "id":
                return evt.Id;
            case "Topic":
            case "topic":
            case "Source":
            case "source":
                return evt.Source;
            case "Subject":
            case "subject":
                return evt.Subject;
            case "EventType":
            case "eventType":
            case "Type":
            case "type":
                return evt.EventType;
            case "DataVersion":
            case "dataVersion":
            case "DataSchema":
            case "dataschema":
                return evt.DataVersion;
            case "EventTime":
            case "eventTime":
            case "Time":
            case "time":
                return evt.EventTime;
            case "Data":
            case "data":
                return evt.Data;
        }

        // Handle nested data properties (e.g., "data.customerId" or "Data.order.id")
        var split = path.Split('.');
        if (
            string.Equals(split[0], "Data", StringComparison.OrdinalIgnoreCase)
            && evt.Data != null
            && split.Length > 1
        )
        {
            return GetNestedValue(evt.Data, split, 1, convertDataValue);
        }

        return null;
    }

    /// <summary>
    ///     Gets a nested value from an object using a property path.
    /// </summary>
    private static object? GetNestedValue(
        object data,
        string[] pathParts,
        int startIndex,
        Func<JsonElement, object?> convert
    )
    {
        try
        {
            // Parsed event data is already a JsonElement; anything else is serialised to one
            var current = data is JsonElement je ? je : JsonSerializer.SerializeToElement(data);

            for (var i = startIndex; i < pathParts.Length; i++)
            {
                if (current.ValueKind == JsonValueKind.Null)
                {
                    return null;
                }

                if (current.ValueKind != JsonValueKind.Object)
                {
                    return null;
                }

                // Try case-insensitive property lookup
                var found = false;
                foreach (var prop in current.EnumerateObject())
                {
                    if (prop.Name.Equals(pathParts[i], StringComparison.OrdinalIgnoreCase))
                    {
                        current = prop.Value;
                        found = true;
                        break;
                    }
                }

                if (!found)
                {
                    return null;
                }
            }

            return convert(current);
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    ///     Converts a JsonElement to an appropriate .NET type for use as a Service Bus or Event Hub
    ///     message property. Only an ISO 8601 date/time or a hyphenated GUID is converted from a
    ///     string; any other string keeps the exact text that was sent.
    /// </summary>
    private static object? ConvertJsonElement(JsonElement element)
    {
        return element.ValueKind switch
        {
            // No offset is read as UTC, so the result doesn't depend on this machine's time zone
            JsonValueKind.String
                when element.TryGetDateTime(out var utc) && utc.Kind == DateTimeKind.Unspecified =>
                new DateTimeOffset(utc, TimeSpan.Zero),
            JsonValueKind.String when element.TryGetDateTimeOffset(out var dt) => dt,
            JsonValueKind.String when element.TryGetGuid(out var guid) => guid,
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number when element.TryGetInt64(out var l) => l,
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null => null,
            // Objects and arrays: compact JSON re-escaped by the default encoder
            _ => JsonSerializer.Serialize(element),
        };
    }

    /// <summary>
    ///     Gets the text of a string, number or boolean, the only types Azure allows in a header.
    /// </summary>
    private static string? GetHeaderText(JsonElement element)
    {
        return element.ValueKind switch
        {
            JsonValueKind.String => element.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False =>
                element.GetRawText(),
            _ => null,
        };
    }
}
