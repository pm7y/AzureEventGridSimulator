using AzureEventGridSimulator.Infrastructure.Mediator;

namespace AzureEventGridSimulator.Domain.Commands;

public class ValidateSubscriptionCommandHandler(
    TimeProvider timeProvider,
    ILogger<ValidateSubscriptionCommandHandler> logger
) : IRequestHandler<ValidateSubscriptionCommand, bool>
{
    public Task<bool> Handle(
        ValidateSubscriptionCommand request,
        CancellationToken cancellationToken
    )
    {
        var now = timeProvider.GetUtcNow();

        // Only HTTP subscribers need validation (Service Bus doesn't use webhook validation).
        // Subscribers with the same endpoint share a code, so it can validate more than one.
        var validated = request
            .Topic.Subscribers.HttpSubscribers.Where(s =>
                !s.Disabled
                && s.ValidationCode == request.ValidationCode
                && s.TryValidateManually(now)
            )
            .ToList();

        foreach (var subscriber in validated)
        {
            logger.LogInformation(
                "Subscription {SubscriptionName} on topic {TopicName} was successfully validated",
                subscriber.Name,
                request.Topic.Name
            );
        }

        if (validated.Count > 0)
        {
            return Task.FromResult(true);
        }

        logger.LogWarning(
            "Validation failed for code {ValidationCode} on topic {TopicName}",
            request.ValidationCode,
            request.Topic.Name
        );
        return Task.FromResult(false);
    }
}
