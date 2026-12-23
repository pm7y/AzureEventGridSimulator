namespace AzureEventGridSimulator.Infrastructure.Settings;

public enum SubscriptionValidationStatus
{
    ValidationEventSent = 1,
    ValidationFailed = 2,
    ValidationSuccessful = 3,

    /// <summary>
    ///     The subscriber accepted the validation event but didn't return the validation code, so
    ///     someone has to call the validation URL. Azure uses the same name for this state.
    /// </summary>
    AwaitingManualAction = 4,
}
