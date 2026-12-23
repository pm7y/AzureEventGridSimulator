using System.Collections.Concurrent;

namespace AzureEventGridSimulator.Domain.Services;

/// <summary>
///     Owns the subscription validations that are still going after the first attempt at startup.
///     They run in the background until they finish or the host stops, which waits for them to end.
/// </summary>
public class SubscriptionValidationRetryService(IHostApplicationLifetime lifetime) : IHostedService
{
    private readonly ConcurrentBag<Task> _validations = [];

    public Task StartAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>
    ///     Starts a validation without waiting for it.
    /// </summary>
    /// <param name="validation">
    ///     The validation to run. Its token is cancelled as soon as the host starts to stop.
    /// </param>
    public void Run(Func<CancellationToken, Task> validation)
    {
        _validations.Add(validation(lifetime.ApplicationStopping));
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        // The host cancels ApplicationStopping before it stops its services
        return Task.WhenAll(_validations).WaitAsync(cancellationToken);
    }
}
