namespace Cleanarr.Persistence.Configurations;

internal static class DeletionAuditEntityConfigurations
{
    public static void Configure(ModelBuilder model)
    {
        var audit = model.Entity<DeletionAuditEntity>();
        audit.ToTable("DeletionAudits");
        audit.HasKey(a => a.Sequence);
        audit.HasAlternateKey(a => a.Id);

        // UTC ticks permit server-side chronological ordering with SQLite, including offset input.
        audit
            .Property(a => a.AttemptedUtc)
            .HasConversion(v => v.UtcTicks, v => new(v, TimeSpan.Zero));

        audit.HasIndex(a => a.AttemptedUtc);

        // The unresolved-attempt query and the anti-churn identity lookups. Outcome leads, because the banner and the
        // Needs review section ask for every media kind; automation's per-library query narrows on MediaKind after it.
        audit.HasIndex(a => new
        {
            a.Outcome,
            a.DeleteRequestSent,
            a.MediaKind,
        });

        audit.HasIndex(a => new
        {
            a.MediaKind,
            a.TmdbId,
        });

        audit.HasIndex(a => new
        {
            a.MediaKind,
            a.TvdbId,
        });

        audit
            .Property(a => a.MediaKind)
            .HasMaxLength(30);

        audit
            .Property(a => a.Title)
            .HasMaxLength(500);

        audit
            .Property(a => a.Trigger)
            .HasMaxLength(30);

        audit
            .Property(a => a.Outcome)
            .HasMaxLength(30);

        audit
            .Property(a => a.FailureCategory)
            .HasMaxLength(30);

        audit
            .Property(a => a.MonitoringChoice)
            .HasMaxLength(30);

        audit
            .HasMany(a => a.Steps)
            .WithOne()
            .HasForeignKey(s => s.AuditId)
            .HasPrincipalKey(a => a.Id)
            .OnDelete(DeleteBehavior.Cascade);

        audit
            .HasMany(a => a.RefusalReasons)
            .WithOne()
            .HasForeignKey(r => r.AuditId)
            .HasPrincipalKey(a => a.Id)
            .OnDelete(DeleteBehavior.Cascade);

        audit
            .HasMany(a => a.Contributions)
            .WithOne()
            .HasForeignKey(c => c.AuditId)
            .HasPrincipalKey(a => a.Id)
            .OnDelete(DeleteBehavior.Cascade);

        var reason = model.Entity<DeletionAuditReasonEntity>();
        reason.ToTable("DeletionAuditReasons");

        reason.HasKey(r => new
        {
            r.AuditId,
            r.Position,
        });

        reason
            .Property(r => r.Reason)
            .HasMaxLength(2000);

        var contribution = model.Entity<DeletionAuditContributionEntity>();
        contribution.ToTable("DeletionAuditContributions");

        contribution.HasKey(c => new
        {
            c.AuditId,
            c.Position,
        });

        contribution
            .Property(c => c.RuleId)
            .HasMaxLength(100);

        contribution
            .Property(c => c.DisplayName)
            .HasMaxLength(200);

        var step = model.Entity<DeletionAuditStepEntity>();
        step.ToTable("DeletionAuditSteps");

        step.HasKey(s => new
        {
            s.AuditId,
            s.Position,
        });

        step
            .Property(s => s.Kind)
            .HasMaxLength(30);

        step
            .Property(s => s.State)
            .HasMaxLength(30);

        step
            .Property(s => s.FailureCategory)
            .HasMaxLength(30);

        // Design 09 section 9.3: one row per audit entry and kind, so one attempt sends at most one Seerr DELETE.
        var followUp = model.Entity<DeletionAuditFollowUpEntity>();
        followUp.ToTable("DeletionAuditFollowUps");

        followUp.HasKey(f => new
        {
            f.AuditEntryId,
            f.Kind,
        });

        followUp
            .HasOne<DeletionAuditEntity>()
            .WithMany()
            .HasForeignKey(f => f.AuditEntryId)
            .HasPrincipalKey(a => a.Id)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
