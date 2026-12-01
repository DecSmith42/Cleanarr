namespace Cleanarr.Persistence.Configurations;

/// <summary>
///     The automated-cleanup tables (design 08 §6.3). Enums are stored as member names, at most 30 characters, like
///     <c>DeletionAudits</c>. Timestamps that are compared or sorted in SQL use the UTC-ticks conversion.
/// </summary>
internal static class AutomationEntityConfigurations
{
    private const int EnumNameLength = 30;

    public static void Configure(ModelBuilder model)
    {
        ConfigurePolicy(model.Entity<MovieAutomationPolicyEntity>(), "MovieAutomationPolicies");
        ConfigurePolicy(model.Entity<TvAutomationPolicyEntity>(), "TvAutomationPolicies");

        var control = model.Entity<AutomationControlEventEntity>();
        control.ToTable("AutomationControlEvents");
        control.HasKey(c => c.Sequence);

        var run = model.Entity<AutomationRunEntity>();
        run.ToTable("AutomationRuns");
        run.HasKey(r => r.Sequence);
        run.HasAlternateKey(r => r.Id);

        run
            .Property(r => r.StartedUtc)
            .HasConversion(v => v.UtcTicks, v => new(v, TimeSpan.Zero));

        // Cool-down reads the latest start of one library and mode.
        run.HasIndex(r => new
        {
            r.Library,
            r.Mode,
            r.StartedUtc,
        });

        run.HasIndex(r => r.Status);

        foreach (var name in new[]
                 {
                     nameof(AutomationRunEntity.Library),
                     nameof(AutomationRunEntity.Mode),
                     nameof(AutomationRunEntity.Trigger),
                     nameof(AutomationRunEntity.Status),
                     nameof(AutomationRunEntity.StopReason),
                     nameof(AutomationRunEntity.SkipReason),
                 })
            run
                .Property(name)
                .HasMaxLength(EnumNameLength);

        // A flags value written as its member names, for example "None" or "RankingPolicyNotApproved".
        run
            .Property(r => r.Warnings)
            .HasMaxLength(200);

        run
            .Property(r => r.SkipDetail)
            .HasMaxLength(500);

        var item = model.Entity<AutomationRunItemEntity>();
        item.ToTable("AutomationRunItems");

        item.HasKey(i => new
        {
            i.RunId,
            i.Position,
        });

        item
            .Property(i => i.Position)
            .ValueGeneratedNever();

        item
            .Property(i => i.MediaKind)
            .HasMaxLength(EnumNameLength);

        item
            .Property(i => i.Outcome)
            .HasMaxLength(EnumNameLength);

        item
            .Property(i => i.Title)
            .HasMaxLength(500);

        item
            .HasOne<AutomationRunEntity>()
            .WithMany()
            .HasForeignKey(i => i.RunId)
            .HasPrincipalKey(r => r.Id)
            .OnDelete(DeleteBehavior.Cascade);

        item
            .HasMany(i => i.Reasons)
            .WithOne()
            .HasForeignKey(r => new
            {
                r.RunId,
                r.Position,
            })
            .OnDelete(DeleteBehavior.Cascade);

        var reason = model.Entity<AutomationRunItemReasonEntity>();
        reason.ToTable("AutomationRunItemReasons");

        reason.HasKey(r => new
        {
            r.RunId,
            r.Position,
            r.Index,
        });

        reason
            .Property(r => r.Index)
            .ValueGeneratedNever();

        reason
            .Property(r => r.Reason)
            .HasMaxLength(2000);

        var runReview = model.Entity<AutomationRunReviewEntity>();
        runReview.ToTable("AutomationRunReviews");
        runReview.HasKey(r => r.RunId);

        runReview
            .HasOne<AutomationRunEntity>()
            .WithOne()
            .HasForeignKey<AutomationRunReviewEntity>(r => r.RunId)
            .HasPrincipalKey<AutomationRunEntity>(r => r.Id)
            .OnDelete(DeleteBehavior.Cascade);

        var auditReview = model.Entity<DeletionAuditReviewEntity>();
        auditReview.ToTable("DeletionAuditReviews");

        // By value, with no foreign key, like the audit's own references: the primary key alone keeps one review per
        // audit entry.
        auditReview.HasKey(r => r.AuditId);

        auditReview
            .Property(r => r.Resolution)
            .HasMaxLength(EnumNameLength);
    }

    private static void ConfigurePolicy<TEntity>(EntityTypeBuilder<TEntity> policy, string table)
        where TEntity : AutomationPolicyEntity
    {
        policy.ToTable(table);
        policy.HasKey(p => p.Version);

        policy
            .Property(p => p.Version)
            .ValueGeneratedOnAdd();

        policy
            .Property(p => p.Mode)
            .HasMaxLength(EnumNameLength);
    }
}
