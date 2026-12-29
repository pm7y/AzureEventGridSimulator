using System.Net;
using System.Text;
using System.Text.Json;
using AzureEventGridSimulator.Domain.Entities;
using AzureEventGridSimulator.Infrastructure;
using AzureEventGridSimulator.Infrastructure.Settings;

namespace AzureEventGridSimulator.Domain.Services.Validation;

/// <summary>
///     Reasons for body validation failure.
/// </summary>
public enum BodyValidationFailureReason
{
    /// <summary>
    ///     Empty body received in CloudEvents binary mode.
    /// </summary>
    EmptyBodyInBinaryMode,

    /// <summary>
    ///     Overall message size exceeds the maximum allowed.
    /// </summary>
    OverallSizeTooLarge,

    /// <summary>
    ///     Individual event size exceeds the maximum allowed.
    /// </summary>
    IndividualEventTooLarge,

    /// <summary>
    ///     An event can't be written back out as JSON, so it could never be delivered.
    /// </summary>
    EventNotDeliverable,
}

/// <summary>
///     Result of body validation.
/// </summary>
/// <param name="IsValid">Whether the validation passed.</param>
/// <param name="ErrorMessage">Error message if validation failed.</param>
/// <param name="StatusCode">HTTP status code for the error.</param>
/// <param name="ErrorCode">Error detail code.</param>
/// <param name="FailureReason">Reason for validation failure.</param>
public record BodyValidationResult(
    bool IsValid,
    string? ErrorMessage = null,
    HttpStatusCode? StatusCode = null,
    string? ErrorCode = null,
    BodyValidationFailureReason? FailureReason = null
);

/// <summary>
///     Validates request body and event sizes against configured limits.
/// </summary>
public class RequestBodyValidator(ILogger<RequestBodyValidator> logger)
{
    /// <summary>
    ///     Validates the overall request body size and checks for empty body in binary mode.
    /// </summary>
    /// <param name="context">The HTTP context.</param>
    /// <param name="requestBody">The request body content.</param>
    /// <param name="limits">Validation limits to apply.</param>
    /// <returns>Validation result.</returns>
    public BodyValidationResult ValidateRequestBody(
        HttpContext context,
        string requestBody,
        EventValidationLimits limits
    )
    {
        // Azure returns 400 for empty body in binary mode CloudEvents
        if (
            CloudEventsHttp.IsBinaryMode(context.Request.Headers)
            && string.IsNullOrWhiteSpace(requestBody)
        )
        {
            return new BodyValidationResult(
                IsValid: false,
                ErrorMessage: "Unexpected end when reading JSON.",
                StatusCode: HttpStatusCode.BadRequest,
                ErrorCode: ErrorDetailCodes.InputJsonInvalid,
                FailureReason: BodyValidationFailureReason.EmptyBodyInBinaryMode
            );
        }

        // Validate the overall body size (the limit is in bytes, not UTF-16 chars)
        if (Encoding.UTF8.GetByteCount(requestBody) > limits.MaximumOverallMessageSizeInBytes)
        {
            logger.LogError("Payload is larger than the allowed maximum");

            return new BodyValidationResult(
                IsValid: false,
                ErrorMessage: $"The maximum size ({limits.MaximumOverallMessageSizeInBytes}) has been exceeded.",
                StatusCode: HttpStatusCode.RequestEntityTooLarge,
                ErrorCode: ErrorDetailCodes.PayloadTooLarge,
                FailureReason: BodyValidationFailureReason.OverallSizeTooLarge
            );
        }

        return new BodyValidationResult(IsValid: true);
    }

    /// <summary>
    ///     Validates the size of each individual event, and that it can be delivered.
    /// </summary>
    /// <param name="events">The events to validate.</param>
    /// <param name="limits">Validation limits to apply.</param>
    /// <returns>Validation result.</returns>
    public BodyValidationResult ValidateEventSizes(
        SimulatorEvent[] events,
        EventValidationLimits limits
    )
    {
        foreach (var evt in events)
        {
            int eventSize;
            try
            {
                eventSize = GetEventSize(evt);
            }
            catch (JsonException ex)
            {
                logger.LogError(ex, "Event can't be written as JSON");

                return new BodyValidationResult(
                    IsValid: false,
                    // The inner exception has the reason; the outer one only says where it was
                    ErrorMessage: ex.InnerException?.Message ?? ex.Message,
                    StatusCode: HttpStatusCode.BadRequest,
                    ErrorCode: ErrorDetailCodes.InputJsonInvalid,
                    FailureReason: BodyValidationFailureReason.EventNotDeliverable
                );
            }

            if (eventSize > limits.MaximumEventSizeInBytes)
            {
                logger.LogError("Event is larger than the allowed maximum");

                return new BodyValidationResult(
                    IsValid: false,
                    ErrorMessage: $"The maximum size ({limits.MaximumEventSizeInBytes}) has been exceeded.",
                    StatusCode: HttpStatusCode.RequestEntityTooLarge,
                    ErrorCode: ErrorDetailCodes.PayloadTooLarge,
                    FailureReason: BodyValidationFailureReason.IndividualEventTooLarge
                );
            }
        }

        return new BodyValidationResult(IsValid: true);
    }

    /// <summary>
    ///     Gets an event's size in bytes when written as JSON.
    /// </summary>
    /// <exception cref="JsonException">
    ///     The event can't be written. Some JSON can be read but not written: text with half of a
    ///     surrogate pair (<c>"\ud800"</c>), and data already nested as deeply as is allowed.
    /// </exception>
    private static int GetEventSize(SimulatorEvent evt)
    {
        // Events are delivered inside an array, which nests them one level deeper, so write them
        // the same way here. Otherwise an event at the depth limit is accepted but never arrives.
        var json =
            evt.Schema == EventSchema.EventGridSchema
                ? JsonSerializer.SerializeToUtf8Bytes(new[] { evt.EventGridEvent })
                : JsonSerializer.SerializeToUtf8Bytes(new[] { evt.CloudEvent });

        return json.Length - "[]".Length;
    }
}
