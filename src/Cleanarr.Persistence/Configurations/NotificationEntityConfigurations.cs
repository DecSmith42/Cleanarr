using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Cleanarr.Persistence.Configurations;

/// <summary>
///     The notification dispatcher's four tables (design 10 section 10). Enums are stored as member names, at most 30
///     characters. Every timestamp uses the UTC-ticks conversion, because the dispatcher compares them in SQL (the
///     hourly cap, due retries, stale sends and retention) and SQLite cannot compare text timestamps as times.
/// </summary>
internal static class NotificationEntityConfigurations
{
    private const int EnumNameLength = 30;

    /// <summary>The longest event key: a prefix of at most 12 characters and a GUID or a sequence number.</summary>
    private const int EventKeyLength = 100;

    /// <summary>EF Core never passes a null to a converter, so the nullable column uses the same one.</summary>
    private static readonly ValueConverter<DateTimeOffset, long> UtcTicks = new(v => v.UtcTicks,
        v => new(v, TimeSpan.Zero));

    public static void Configure(ModelBuilder model)
    {
        var settings = model.Entity<NotificationSettingsEntity>();
        settings.ToTable("NotificationSettings");
        settings.HasKey(s => s.Version);

        settings
            .Property(s => s.Version)
            .ValueGeneratedOnAdd();

        settings
            .Property(s => s.CreatedUtc)
            .HasConversion(UtcTicks);

        var channel = model.Entity<NotificationChannelEntity>();
        channel.ToTable("NotificationChannels");
        channel.HasKey(c => c.Channel);

        channel
            .Property(c => c.Channel)
            .HasMaxLength(EnumNameLength)
            .ValueGeneratedNever();

        channel
            .Property(c => c.FirstEnabledUtc)
            .HasConversion(UtcTicks);

        var send = model.Entity<NotificationSendEntity>();
        send.ToTable("NotificationSends");
        send.HasKey(s => s.Id);

        send
            .Property(s => s.Id)
            .ValueGeneratedNever();

        foreach (var name in new[]
                 {
                     nameof(NotificationSendEntity.Channel),
                     nameof(NotificationSendEntity.Kind),
                     nameof(NotificationSendEntity.Status),
                     nameof(NotificationSendEntity.FailureCategory),
                 })
            send
                .Property(name)
                .HasMaxLength(EnumNameLength);

        send
            .Property(s => s.CreatedUtc)
            .HasConversion(UtcTicks);

        send
            .Property(s => s.LastAttemptUtc)
            .HasConversion(UtcTicks);

        send
            .Property(s => s.NextAttemptUtc)
            .HasConversion(UtcTicks);

        // The hourly cap counts one channel's sends since a time.
        send.HasIndex(s => new
        {
            s.Channel,
            s.CreatedUtc,
        });

        // Due retries and the stale-pending sweep read by status.
        send.HasIndex(s => s.Status);

        var notificationEvent = model.Entity<NotificationEventEntity>();
        notificationEvent.ToTable("NotificationEvents");
        notificationEvent.HasKey(e => e.Sequence);

        foreach (var name in new[]
                 {
                     nameof(NotificationEventEntity.Channel),
                     nameof(NotificationEventEntity.EventKind),
                     nameof(NotificationEventEntity.Status),
                 })
            notificationEvent
                .Property(name)
                .HasMaxLength(EnumNameLength);

        notificationEvent
            .Property(e => e.EventKey)
            .HasMaxLength(EventKeyLength);

        notificationEvent
            .Property(e => e.CreatedUtc)
            .HasConversion(UtcTicks);

        // The deduplication record: a second insert for the same pair fails, so an event is never sent twice.
        notificationEvent
            .HasIndex(e => new
            {
                e.Channel,
                e.EventKey,
            })
            .IsUnique();

        // By value, with no foreign key, like the audit references: retention keeps an unresolved event's row after
        // its send is deleted.
        notificationEvent.HasIndex(e => e.SendId);

        // So a run's events can be found by its ID without a table scan. By value, with no foreign key, like SendId.
        notificationEvent.HasIndex(e => e.RunId);

        notificationEvent.HasIndex(e => new
        {
            e.Channel,
            e.Status,
        });
    }
}
