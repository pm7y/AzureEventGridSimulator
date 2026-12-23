using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

namespace AzureEventGridSimulator.Domain.Services.Delivery;

/// <summary>
///     The custom headers a webhook subscriber can add to its requests, with Azure Event Grid's
///     limits. See https://learn.microsoft.com/azure/event-grid/delivery-properties.
/// </summary>
internal static class WebhookHeaders
{
    internal const int MaxHeaders = 10;

    // Values that pass GetValueProblem are ASCII, so this is the limit in bytes too
    internal const int MaxValueLength = 4096;

    private const string SystemPrefix = "aeg-";

    // These describe the connection or the message, so setting them could break the request
    private static readonly string[] _reservedNames =
    [
        "Connection",
        "Expect",
        "Host",
        "Transfer-Encoding",
    ];

    /// <summary>
    ///     Explains why a header can't be added to a webhook request, or returns null if it can.
    /// </summary>
    internal static string? GetNameProblem(string name)
    {
        if (name.StartsWith(SystemPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return $"the '{SystemPrefix}' prefix is used by Event Grid's own headers";
        }

        if (_reservedNames.Contains(name, StringComparer.OrdinalIgnoreCase))
        {
            return "it's set by the simulator";
        }

        // Refuses names with invalid characters, and content headers such as Content-Type
        using var request = new HttpRequestMessage();
        return request.Headers.TryAddWithoutValidation(name, "")
            ? null
            : "it isn't a header that can be set on a request";
    }

    /// <summary>
    ///     Explains why a value can't be sent in a header, or returns null if it can.
    /// </summary>
    internal static string? GetValueProblem(string value)
    {
        // HttpClient fails the whole request for a non-ASCII value, and a line break could start
        // another header
        if (value.Any(c => c != '\t' && c is < ' ' or > '~'))
        {
            return "it contains a line break or another character that isn't printable ASCII";
        }

        return value.Length > MaxValueLength ? $"it's longer than {MaxValueLength} bytes" : null;
    }

    /// <summary>
    ///     Adds the subscriber's custom headers to a request. A header is left out if the event
    ///     doesn't have the property it's read from, or with a warning if its value can't be sent.
    /// </summary>
    /// <param name="request">
    ///     The request to the webhook.
    /// </param>
    /// <param name="subscriber">
    ///     The subscriber the headers are configured on.
    /// </param>
    /// <param name="evt">
    ///     The event being sent, which dynamic values are read from.
    /// </param>
    /// <param name="checkWellKnownHeaders">
    ///     Whether to leave out a well-known header, such as Authorization, when its value isn't in
    ///     that header's format. Azure does so for events, but not for the validation event.
    /// </param>
    /// <param name="logger">
    ///     The logger for the warnings. Values aren't logged, because they can be secrets.
    /// </param>
    internal static void AddCustomHeaders(
        this HttpRequestMessage request,
        HttpSubscriberSettings subscriber,
        SimulatorEvent evt,
        bool checkWellKnownHeaders,
        ILogger logger
    )
    {
        foreach (var (name, setting) in subscriber.Properties ?? [])
        {
            var value = DeliveryPropertyResolver.ResolveHeaderValue(setting, evt);
            if (value == null)
            {
                continue;
            }

            var problem = GetValueProblem(value);
            if (problem == null && !TryAdd(request, name, value, checkWellKnownHeaders))
            {
                problem = "it isn't in the format that header needs";
            }

            if (problem != null)
            {
                logger.LogWarning(
                    "Left the header '{HeaderName}' out of the request to subscriber '{SubscriberName}' for event {EventId}, because of its value: {Problem}",
                    name,
                    subscriber.Name,
                    evt.Id,
                    problem
                );
            }
        }
    }

    private static bool TryAdd(HttpRequestMessage request, string name, string value, bool validate)
    {
        if (!validate)
        {
            return request.Headers.TryAddWithoutValidation(name, value);
        }

        try
        {
            request.Headers.Add(name, value);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
