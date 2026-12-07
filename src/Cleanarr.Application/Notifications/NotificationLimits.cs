namespace Cleanarr.Application.Notifications;

/// <summary>The notification limits of design 10 (O6): constants, not settings.</summary>
public static class NotificationLimits
{
    /// <summary>How often the dispatcher looks for events.</summary>
    public static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(60);

    /// <summary>The most sends (HTTP requests) per channel in any rolling hour, test sends included.</summary>
    public const int SendsPerHour = 12;

    /// <summary>The window the hourly limit counts over.</summary>
    public static readonly TimeSpan RateWindow = TimeSpan.FromHours(1);

    /// <summary>A run or kill-switch event older than this when first seen is recorded Expired and not sent.</summary>
    public static readonly TimeSpan MaxEventAge = TimeSpan.FromHours(24);

    /// <summary>Run and kill-switch events are never looked for further back than this.</summary>
    public static readonly TimeSpan LookbackLimit = TimeSpan.FromDays(7);

    /// <summary>The most attempts of one send, the first included.</summary>
    public const int MaxAttempts = 3;

    /// <summary>The least time between two attempts of one send.</summary>
    public static readonly TimeSpan RetryDelay = TimeSpan.FromMinutes(1);

    /// <summary>A Pending send older than this, well past the 20-second timeout cap, lost its result write.</summary>
    public static readonly TimeSpan StalePendingAge = TimeSpan.FromMinutes(5);

    /// <summary>How long the delivery history is kept (O7).</summary>
    public static readonly TimeSpan Retention = TimeSpan.FromDays(90);

    /// <summary>The most rows one retention rule removes in one tick.</summary>
    public const int RetentionBatchSize = 500;

    /// <summary>How many sends the settings tab's delivery history shows (design 10 section 11.1).</summary>
    public const int HistoryLimit = 50;

    /// <summary>The least time between two test sends through one channel (design 10 section 11.2).</summary>
    public static readonly TimeSpan TestCooldown = TimeSpan.FromSeconds(30);

    /// <summary>How long a test send waits for a dispatcher tick that is sending to finish before it gives up.</summary>
    public static readonly TimeSpan TestGateWait = TimeSpan.FromSeconds(15);

    /// <summary>
    ///     Whether the dispatcher will still try <paramref name="send" /> again: it failed with a next attempt, has attempts
    ///     left, was created within the maximum event age, and its channel is one the dispatcher serves now
    ///     (<paramref name="channelServed" />: configured and switched on in the saved settings). A send whose window
    ///     passed while Cleanarr was stopped keeps its next attempt time but is never tried again. A send whose channel is
    ///     switched off or no longer configured is not tried while that lasts; switched back on within the window, it is.
    /// </summary>
    public static bool IsRetryPending(NotificationSendRecord send, bool channelServed, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(send);

        return channelServed &&
               send is { Status: NotificationSendStatus.Failed, NextAttemptUtc: not null } &&
               send.Attempts < MaxAttempts &&
               send.CreatedUtc >= now - MaxEventAge;
    }
}

/// <summary>The stable event keys of design 10 section 6.2.</summary>
public static class NotificationEventKeys
{
    public const string RunPrefix = "run:";
    public const string ControlPrefix = "control:";
    public const string UnresolvedPrefix = "unresolved:";
    public const string TestPrefix = "test:";

    public static string Run(Guid runId) =>
        RunPrefix + runId.ToString("D", CultureInfo.InvariantCulture);

    public static string Control(long sequence) =>
        ControlPrefix + sequence.ToString(CultureInfo.InvariantCulture);

    public static string Unresolved(Guid auditId) =>
        UnresolvedPrefix + auditId.ToString("D", CultureInfo.InvariantCulture);

    public static string Test(Guid id) =>
        TestPrefix + id.ToString("D", CultureInfo.InvariantCulture);

    public static bool TryParseRun(string key, out Guid runId) =>
        TryParseGuid(key, RunPrefix, out runId);

    public static bool TryParseUnresolved(string key, out Guid auditId) =>
        TryParseGuid(key, UnresolvedPrefix, out auditId);

    public static bool TryParseControl(string key, out long sequence)
    {
        sequence = 0;

        return key.StartsWith(ControlPrefix, StringComparison.Ordinal) &&
               long.TryParse(key.AsSpan(ControlPrefix.Length),
                   NumberStyles.None,
                   CultureInfo.InvariantCulture,
                   out sequence);
    }

    private static bool TryParseGuid(string key, string prefix, out Guid id)
    {
        id = Guid.Empty;

        return key.StartsWith(prefix, StringComparison.Ordinal) &&
               Guid.TryParseExact(key.AsSpan(prefix.Length), "D", out id);
    }
}
