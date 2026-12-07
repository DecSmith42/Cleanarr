using Cleanarr.Application.Notifications;
using MudBlazor;

namespace Cleanarr.Components;

/// <summary>
///     Fixed display text for notification channels, kinds and delivery results (design 10 section 11). Every string is
///     written here from enum values; nothing comes from a configuration value, a response or an exception.
/// </summary>
public static class NotificationDisplay
{
    /// <summary>Where the README explains each channel's keys.</summary>
    public const string ReadmeHref = "https://github.com/DecSmith42/Cleanarr#notifications";

    public static string Channel(NotificationChannelKind channel) =>
        channel switch
        {
            NotificationChannelKind.Telegram => "Telegram",
            NotificationChannelKind.Webhook => "Webhook",
            _ => channel.ToString(),
        };

    /// <summary>The configuration keys a channel needs, in the form the README and the Compose template use.</summary>
    public static IReadOnlyList<string> ChannelKeys(NotificationChannelKind channel) =>
        channel switch
        {
            NotificationChannelKind.Telegram =>
            [
                Cleanarr.Services.CleanarrNotificationConfiguration.TelegramBotTokenKey,
                Cleanarr.Services.CleanarrNotificationConfiguration.TelegramChatIdKey,
            ],
            NotificationChannelKind.Webhook =>
            [
                Cleanarr.Services.CleanarrNotificationConfiguration.WebhookUrlKey,
                $"{Cleanarr.Services.CleanarrNotificationConfiguration.WebhookAuthorizationHeaderKey} (optional)",
            ],
            _ => [],
        };

    public static string Kind(NotificationKind kind) =>
        kind switch
        {
            NotificationKind.RunDeleted => "Run deleted media",
            NotificationKind.RunNeedsAttention => "Run needs attention",
            NotificationKind.RunInterrupted => "Run interrupted",
            NotificationKind.AutomationPaused => "Automation paused",
            NotificationKind.AutomationResumed => "Automation resumed",
            NotificationKind.AttemptsNeedReview => "Attempts need review",
            NotificationKind.DryRunResults => "Dry-run results",
            NotificationKind.Test => "Test",
            NotificationKind.Digest => "Digest",
            _ => kind.ToString(),
        };

    public static string Status(NotificationSendStatus status) =>
        status switch
        {
            NotificationSendStatus.Pending => "Pending",
            NotificationSendStatus.Sent => "Sent",
            NotificationSendStatus.Failed => "Failed",
            _ => status.ToString(),
        };

    public static Color StatusColor(NotificationSendStatus status) =>
        status switch
        {
            NotificationSendStatus.Sent => Color.Success,
            NotificationSendStatus.Failed => Color.Error,
            _ => Color.Default,
        };

    public static string EventStatus(NotificationEventStatus status) =>
        status switch
        {
            NotificationEventStatus.Held => "Held for the next digest",
            NotificationEventStatus.Expired => "Expired, not sent",
            NotificationEventStatus.Carried => "Sent",
            _ => status.ToString(),
        };

    public static string Category(NotificationFailureCategory category) =>
        category switch
        {
            NotificationFailureCategory.Unreachable => "Unreachable",
            NotificationFailureCategory.Tls => "TLS failure",
            NotificationFailureCategory.RateLimited => "Rate limited",
            NotificationFailureCategory.Rejected => "Rejected",
            NotificationFailureCategory.ServerError => "Server error",
            NotificationFailureCategory.Redirected => "Redirected",
            NotificationFailureCategory.Unknown => "Unknown",
            NotificationFailureCategory.InvalidConfiguration => "Invalid configuration",
            _ => category.ToString(),
        };

    /// <summary>The category, with the HTTP status when an answer arrived, for example "Rejected, HTTP 401".</summary>
    public static string Failure(NotificationFailureCategory category, int? httpStatus) =>
        httpStatus is { } status
            ? $"{Category(category)}, HTTP {status.ToString(CultureInfo.InvariantCulture)}"
            : Category(category);

    /// <summary>The snackbar text for a test send's result.</summary>
    public static string TestResult(NotificationChannelKind channel, NotificationTestResult result) =>
        result.Outcome switch
        {
            NotificationTestOutcome.Sent => $"{Channel(channel)} test notification sent.",
            NotificationTestOutcome.Failed =>
                $"{Channel(channel)} test notification failed: " +
                $"{Failure(result.FailureCategory ?? NotificationFailureCategory.Unknown, result.HttpStatus)}." +
                (result.WillRetry
                    ? " It will be tried again."
                    : string.Empty),
            NotificationTestOutcome.NotConfigured => $"{Channel(channel)} is not configured.",
            NotificationTestOutcome.RunActive => "Try again when the automation run has finished.",
            NotificationTestOutcome.TooSoon => "Wait 30 seconds between test notifications.",
            NotificationTestOutcome.HourlyLimit =>
                $"{Channel(channel)} has used its {NotificationLimits.SendsPerHour} notifications for this hour. Try again later.",
            NotificationTestOutcome.Busy => "Notifications are being sent. Try the test again in a minute.",
            _ => "The test notification was not sent.",
        };

    /// <summary>
    ///     The <c>/automation</c> line for a run notification that could not be sent (design 10 section 11.3).
    /// </summary>
    public static string RunDeliveryFailure(NotificationRunDeliveryFailure failure) =>
        $"The {Channel(failure.Channel)} notification for this run could not be sent " +
        $"({Failure(failure.FailureCategory, failure.HttpStatus)})." +
        (failure.RetryDue
            ? " It will be tried again."
            : string.Empty);
}
