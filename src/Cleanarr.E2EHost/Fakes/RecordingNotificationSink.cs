using Cleanarr.Notifications;

namespace Cleanarr.E2EHost.Fakes;

/// <summary>
///     The E2E host's in-process notification channel (design 10 section 13.5): it stands in for the Telegram client and
///     records each message instead of sending it, so nothing ever reaches Telegram. The host configures the Telegram
///     channel with <see cref="DistinctiveToken" /> and <see cref="DistinctiveChatId" /> only when a test hands it a sink;
///     by default no channel is configured. The values are synthetic and distinctive, so a test can prove that no page
///     shows them.
/// </summary>
public sealed class RecordingNotificationSink : ITelegramNotificationClient
{
    /// <summary>A synthetic bot token. It meets the token rules and never leaves the process.</summary>
    public const string DistinctiveToken = "987654321:CLEANARR-TEST-TOKEN_zz9q";

    /// <summary>A synthetic numeric chat ID.</summary>
    public const long DistinctiveChatId = -1009876543210123;

    private readonly Lock _gate = new();
    private readonly List<NotificationMessage> _messages = [];

    /// <summary>The messages the dispatcher and the test send handed over, in order.</summary>
    public IReadOnlyList<NotificationMessage> Messages
    {
        get
        {
            lock (_gate)
                return [.. _messages];
        }
    }

    /// <summary>Records the message and answers as an accepted send.</summary>
    public Task<NotificationSendResult> SendAsync(NotificationMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);

        lock (_gate)
            _messages.Add(message);

        return Task.FromResult(NotificationSendResult.Success(200));
    }
}
