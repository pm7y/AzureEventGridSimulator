using Aspire.Hosting.ApplicationModel;

namespace Aspire.Hosting;

/// <summary>
///     The custom headers added to a webhook subscriber's requests, as Azure Event Grid's delivery
///     properties are. Event Grid allows up to 10, and the simulator won't start with a header it
///     can't send.
/// </summary>
public sealed class WebhookHeadersBuilder
{
    private readonly Dictionary<string, object> _settings = new(StringComparer.OrdinalIgnoreCase);

    internal WebhookHeadersBuilder() { }

    // Keyed by the simulator's setting names, such as properties__X-Api-Key__value
    internal IReadOnlyDictionary<string, object> Settings => _settings;

    /// <summary>
    ///     Adds a header with a fixed value.
    /// </summary>
    /// <param name="name">The header's name.</param>
    /// <param name="value">The header's value.</param>
    /// <returns>This instance.</returns>
    public WebhookHeadersBuilder Add(string name, string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        return AddSetting(name, "static", value);
    }

    /// <summary>
    ///     Adds a header whose value is a parameter, such as a secret.
    /// </summary>
    /// <param name="name">The header's name.</param>
    /// <param name="value">The parameter.</param>
    /// <returns>This instance.</returns>
    public WebhookHeadersBuilder Add(string name, IResourceBuilder<ParameterResource> value)
    {
        ArgumentNullException.ThrowIfNull(value);
        return AddSetting(name, "static", value.Resource);
    }

    /// <summary>
    ///     Adds a header whose value includes parameters or other references, such as
    ///     <c>$"Bearer {token}"</c>.
    /// </summary>
    /// <param name="name">The header's name.</param>
    /// <param name="value">The interpolated value.</param>
    /// <returns>This instance.</returns>
    public WebhookHeadersBuilder Add(
        string name,
        in ReferenceExpression.ExpressionInterpolatedStringHandler value
    )
    {
        return AddSetting(name, "static", ReferenceExpression.Create(value));
    }

    /// <summary>
    ///     Adds a header whose value is read from each event. It's left out for an event that
    ///     doesn't have the property.
    /// </summary>
    /// <param name="name">The header's name.</param>
    /// <param name="path">The path to the event's property, such as <c>data.customerId</c>.</param>
    /// <returns>This instance.</returns>
    public WebhookHeadersBuilder AddFromEvent(string name, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return AddSetting(name, "dynamic", path);
    }

    private WebhookHeadersBuilder AddSetting(string name, string type, object value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (!_settings.TryAdd($"properties__{name}__type", type))
        {
            throw new ArgumentException($"The header '{name}' was already added.", nameof(name));
        }

        _settings.Add($"properties__{name}__value", value);
        return this;
    }
}
