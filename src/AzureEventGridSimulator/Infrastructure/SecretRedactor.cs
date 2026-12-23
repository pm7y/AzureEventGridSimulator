namespace AzureEventGridSimulator.Infrastructure;

/// <summary>
///     Keeps secrets (topic keys, broker credentials, certificate passwords) out of log output.
/// </summary>
public static class SecretRedactor
{
    /// <summary>
    ///     What a secret value in a connection string is replaced with.
    /// </summary>
    public const string RedactedValue = "***REDACTED***";

    // A configuration key names a secret when its last segment ends with one of these
    private static readonly string[] SecretKeySuffixes =
    [
        "key",
        "password",
        "connectionString",
        "sharedAccessKey",
    ];

    // Connection string settings whose values are credentials
    private static readonly string[] SecretConnectionStringSettings =
    [
        "SharedAccessKey",
        "SharedAccessSignature",
        "AccountKey",
    ];

    /// <summary>
    ///     Whether a configuration key (e.g. <c>topics:0:key</c>) holds a secret: its last
    ///     segment ends with key, password, connectionString or sharedAccessKey, ignoring case,
    ///     or it's the value of a delivery property, which can be an Authorization header.
    ///     Nothing under an advanced filter is a secret (its <c>key</c> is the event property
    ///     being filtered), so those stay readable.
    /// </summary>
    /// <param name="key">
    ///     The key's full path, not just its last segment.
    /// </param>
    public static bool IsSecretKey(string key)
    {
        var segments = key.Split(':');
        if (
            segments.Any(segment =>
                segment.Equals("advancedFilters", StringComparison.OrdinalIgnoreCase)
            )
        )
        {
            return false;
        }

        // properties:<name>:value
        if (
            segments.Length >= 3
            && segments[^3].Equals("properties", StringComparison.OrdinalIgnoreCase)
            && segments[^1].Equals("value", StringComparison.OrdinalIgnoreCase)
        )
        {
            return true;
        }

        return SecretKeySuffixes.Any(suffix =>
            segments[^1].EndsWith(suffix, StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>
    ///     Masks the SharedAccessKey, SharedAccessSignature and AccountKey values in a
    ///     connection string, wherever they appear, and leaves every other setting (such as
    ///     the endpoint) readable.
    /// </summary>
    public static string? RedactConnectionString(string? connectionString)
    {
        if (string.IsNullOrEmpty(connectionString))
        {
            return connectionString;
        }

        var settings = connectionString.Split(';');

        for (var i = 0; i < settings.Length; i++)
        {
            // Split on the first '=' only, because values such as SAS tokens contain '=' too
            var separator = settings[i].IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                continue;
            }

            var name = settings[i][..separator].Trim();
            if (SecretConnectionStringSettings.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                settings[i] = settings[i][..(separator + 1)] + RedactedValue;
            }
        }

        return string.Join(';', settings);
    }
}
