using System.Text;
using System.Text.Json.Serialization;
using AzureEventGridSimulator.Domain.Services.Delivery;

namespace AzureEventGridSimulator.Infrastructure.Settings.Subscribers;

/// <summary>
///     Settings for HTTP webhook subscribers.
/// </summary>
public class HttpSubscriberSettings : SubscriberSettingsBase
{
    // Computed once on first read (Endpoint is init-only, so the code never changes).
    // Lazy rather than a Guid? field: the /validate handler reads this from request threads
    // and a Nullable<Guid> write is not atomic. PublicationOnly keeps today's behaviour of
    // not caching a failure (e.g. a null Endpoint throws again on the next read).
    private readonly Lazy<Guid> _validationCode;

    private readonly Lock _validationStatusLock = new();
    private SubscriptionValidationStatus _validationStatus;

    public HttpSubscriberSettings()
    {
        _validationCode = new Lazy<Guid>(GetValidationCode, LazyThreadSafetyMode.PublicationOnly);
    }

    [JsonPropertyName("endpoint")]
    public required string Endpoint { get; init; }

    [JsonPropertyName("disableValidation")]
    public bool DisableValidation { get; init; }

    /// <summary>
    ///     Gets or sets the custom headers to add to each request, including the validation event.
    ///     Keys are header names, values specify whether the header is static or dynamic.
    /// </summary>
    [JsonPropertyName("properties")]
    public Dictionary<string, DeliveryPropertySettings>? Properties { get; init; }

    [JsonIgnore]
    public SubscriptionValidationStatus ValidationStatus
    {
        get
        {
            lock (_validationStatusLock)
            {
                return _validationStatus;
            }
        }
        set
        {
            lock (_validationStatusLock)
            {
                _validationStatus = value;
            }
        }
    }

    [JsonIgnore]
    public Guid ValidationCode => _validationCode.Value;

    [JsonIgnore]
    public override string SubscriberType => "http";

    /// <summary>
    ///     How long after <see cref="CreatedAt" /> the subscriber can be validated, by returning the
    ///     validation code or by a call to the validation URL. Azure's validation URL lasts as long.
    /// </summary>
    internal static readonly TimeSpan ValidationPeriod = TimeSpan.FromMinutes(10);

    /// <summary>
    ///     Gets when these settings were created, which starts the <see cref="ValidationPeriod" />.
    ///     It's stamped from the wall clock because the settings are bound and validated at
    ///     startup, before a <see cref="TimeProvider" /> can be resolved. Tests can set it.
    /// </summary>
    internal DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;

    internal DateTimeOffset ValidationPeriodEnd => CreatedAt + ValidationPeriod;

    public override void Validate()
    {
        ValidateName();

        if (string.IsNullOrWhiteSpace(Endpoint))
        {
            throw new ArgumentException(
                "Endpoint is required for HTTP subscribers.",
                nameof(Endpoint)
            );
        }

        if (
            !Uri.TryCreate(Endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
        )
        {
            throw new ArgumentException(
                "Endpoint must be a valid HTTP or HTTPS URL.",
                nameof(Endpoint)
            );
        }

        ValidateProperties();
        ValidateCommonTail();
    }

    private void ValidateProperties()
    {
        if (Properties == null)
        {
            return;
        }

        if (Properties.Count > WebhookHeaders.MaxHeaders)
        {
            throw new ArgumentException(
                $"HTTP subscriber '{Name}' has {Properties.Count} properties, but Event Grid allows at most {WebhookHeaders.MaxHeaders}.",
                nameof(Properties)
            );
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (headerName, setting) in Properties)
        {
            setting.Validate(headerName);

            var problem = names.Add(headerName)
                ? WebhookHeaders.GetNameProblem(headerName)
                : "it's there more than once, and header names aren't case-sensitive";
            if (problem != null)
            {
                throw new ArgumentException(
                    $"HTTP subscriber '{Name}' can't have a property named '{headerName}': {problem}.",
                    nameof(Properties)
                );
            }

            // A dynamic value is a path into the event, so it's checked for each event instead
            if (setting.IsStatic && WebhookHeaders.GetValueProblem(setting.Value) is { } reason)
            {
                throw new ArgumentException(
                    $"HTTP subscriber '{Name}' can't use the value of the property '{headerName}': {reason}.",
                    nameof(Properties)
                );
            }
        }
    }

    /// <summary>
    ///     Determines if the validation period has expired.
    /// </summary>
    /// <param name="now">
    ///     The current UTC time.
    /// </param>
    /// <returns>
    ///     True if the <see cref="ValidationPeriod" /> is over.
    /// </returns>
    public bool ValidationPeriodExpired(DateTimeOffset now)
    {
        return now > ValidationPeriodEnd;
    }

    /// <summary>
    ///     Sets <see cref="ValidationStatus" /> unless the subscriber has already been validated. The
    ///     check and the change are one step, because the validation URL can be called at any time.
    /// </summary>
    /// <returns>
    ///     False if the subscriber was already validated, in which case nothing changes.
    /// </returns>
    internal bool TrySetValidationStatus(SubscriptionValidationStatus status)
    {
        lock (_validationStatusLock)
        {
            if (_validationStatus == SubscriptionValidationStatus.ValidationSuccessful)
            {
                return false;
            }

            _validationStatus = status;
            return true;
        }
    }

    /// <summary>
    ///     Validates the subscriber because its validation URL was called.
    /// </summary>
    /// <returns>
    ///     False if the call came too late, in which case nothing changes.
    /// </returns>
    internal bool TryValidateManually(DateTimeOffset now)
    {
        lock (_validationStatusLock)
        {
            if (
                ValidationPeriodExpired(now)
                || _validationStatus == SubscriptionValidationStatus.ValidationFailed
            )
            {
                return false;
            }

            _validationStatus = SubscriptionValidationStatus.ValidationSuccessful;
            return true;
        }
    }

    public Guid GetValidationCode()
    {
        // Derive a stable code from a hash of the full endpoint. Building the Guid from raw
        // endpoint bytes crashes for endpoints shorter than 16 UTF-8 bytes and collides for
        // endpoints sharing the same trailing bytes.
        var hash = System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(Endpoint));
        return new Guid(hash.AsSpan(0, 16));
    }
}
