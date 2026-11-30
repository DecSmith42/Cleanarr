namespace Cleanarr.Persistence.Configurations;

internal static class TvEntityConfigurations
{
    public static void Configure(ModelBuilder model)
    {
        var policy = model.Entity<TvPolicyEntity>();
        policy.ToTable("TvPolicies");
        policy.HasKey(p => p.Version);

        policy
            .Property(p => p.Version)
            .ValueGeneratedOnAdd();

        policy
            .HasMany(p => p.RuleWeights)
            .WithOne()
            .HasForeignKey(w => w.PolicyVersion)
            .OnDelete(DeleteBehavior.Cascade);

        var weight = model.Entity<TvRuleWeightEntity>();
        weight.ToTable("TvRuleWeights");

        weight.HasKey(w => new
        {
            w.PolicyVersion,
            w.RuleId,
        });

        weight
            .Property(w => w.RuleId)
            .HasMaxLength(100);

        weight
            .Property(w => w.DisplayName)
            .HasMaxLength(200);

        var protection = model.Entity<TvProtectionEntity>();
        protection.ToTable("TvProtections");
        protection.HasKey(p => p.Id);

        protection
            .Property(p => p.Kind)
            .HasMaxLength(30);

        protection
            .Property(p => p.Role)
            .HasMaxLength(30);

        protection
            .Property(p => p.DisplayLabel)
            .HasMaxLength(500);

        protection.HasIndex(p => new
        {
            p.IsActive,
            p.Kind,
            p.ExternalId,
        });

        var run = model.Entity<TvRunEntity>();
        run.ToTable("TvRuns");
        run.HasKey(r => r.Sequence);
        run.HasAlternateKey(r => r.Id);

        // UTC ticks permit server-side chronological ordering with SQLite, including offset input.
        run
            .Property(r => r.StartedUtc)
            .HasConversion(v => v.UtcTicks, v => new(v, TimeSpan.Zero));

        run.HasIndex(r => new
        {
            r.Status,
            r.StartedUtc,
        });

        run
            .Property(r => r.Status)
            .HasMaxLength(30);

        run
            .HasOne<TvPolicyEntity>()
            .WithMany()
            .HasForeignKey(r => r.PolicyVersion)
            .OnDelete(DeleteBehavior.Restrict);

        run
            .HasMany(r => r.Failures)
            .WithOne()
            .HasForeignKey(f => f.RunId)
            .HasPrincipalKey(r => r.Id)
            .OnDelete(DeleteBehavior.Cascade);

        run
            .HasMany(r => r.Snapshots)
            .WithOne()
            .HasForeignKey(s => s.RunId)
            .HasPrincipalKey(r => r.Id)
            .OnDelete(DeleteBehavior.Cascade);

        var failure = model.Entity<TvRunFailureEntity>();
        failure.ToTable("TvRunFailures");

        failure.HasKey(f => new
        {
            f.RunId,
            f.Position,
        });

        failure
            .Property(f => f.Source)
            .HasMaxLength(100);

        failure
            .Property(f => f.Severity)
            .IsRequired()
            .HasMaxLength(20);

        var snapshot = model.Entity<TvSnapshotEntity>();
        snapshot.ToTable("TvSnapshots");

        snapshot.HasKey(s => new
        {
            s.RunId,
            s.SonarrId,
        });

        snapshot
            .Property(s => s.SonarrId)
            .ValueGeneratedNever();

        snapshot
            .Property(s => s.Title)
            .HasMaxLength(500);

        snapshot
            .Property(s => s.ImdbId)
            .HasMaxLength(30);

        snapshot
            .Property(s => s.Lifecycle)
            .HasMaxLength(30);

        snapshot
            .HasMany(s => s.Findings)
            .WithOne()
            .HasForeignKey(f => new
            {
                f.RunId,
                f.SonarrId,
            })
            .OnDelete(DeleteBehavior.Cascade);

        snapshot
            .HasMany(s => s.Contributions)
            .WithOne()
            .HasForeignKey(c => new
            {
                c.RunId,
                c.SonarrId,
            })
            .OnDelete(DeleteBehavior.Cascade);

        snapshot
            .HasMany(s => s.Credits)
            .WithOne()
            .HasForeignKey(c => new
            {
                c.RunId,
                c.SonarrId,
            })
            .OnDelete(DeleteBehavior.Cascade);

        snapshot
            .HasMany(s => s.SourceTimestamps)
            .WithOne()
            .HasForeignKey(t => new
            {
                t.RunId,
                t.SonarrId,
            })
            .OnDelete(DeleteBehavior.Cascade);

        var finding = model.Entity<TvSnapshotFindingEntity>();
        finding.ToTable("TvSnapshotFindings");

        finding.HasKey(f => new
        {
            f.RunId,
            f.SonarrId,
            f.Stage,
            f.Position,
        });

        finding
            .Property(f => f.Stage)
            .HasMaxLength(30);

        finding
            .Property(f => f.Code)
            .HasMaxLength(100);

        var contribution = model.Entity<TvSnapshotContributionEntity>();
        contribution.ToTable("TvSnapshotContributions");

        contribution.HasKey(c => new
        {
            c.RunId,
            c.SonarrId,
            c.Position,
        });

        contribution
            .Property(c => c.RuleId)
            .HasMaxLength(100);

        contribution
            .Property(c => c.DisplayName)
            .HasMaxLength(200);

        var credit = model.Entity<TvSnapshotCreditEntity>();
        credit.ToTable("TvSnapshotCredits");

        credit.HasKey(c => new
        {
            c.RunId,
            c.SonarrId,
            c.Position,
        });

        credit
            .Property(c => c.Name)
            .HasMaxLength(500);

        credit
            .Property(c => c.Role)
            .HasMaxLength(30);

        var timestamp = model.Entity<TvSnapshotTimestampEntity>();
        timestamp.ToTable("TvSnapshotSourceTimestamps");

        timestamp.HasKey(t => new
        {
            t.RunId,
            t.SonarrId,
            t.Source,
        });

        timestamp
            .Property(t => t.Source)
            .HasMaxLength(100);

        var mapping = model.Entity<TvIdentityMappingEntity>();
        mapping.ToTable("TvIdentityMappings");

        mapping.HasKey(m => new
        {
            m.SourceInstance,
            m.SourceKey,
        });

        mapping
            .Property(m => m.SourceInstance)
            .HasMaxLength(500);

        mapping
            .Property(m => m.SourceKey)
            .HasMaxLength(200);

        var metadata = model.Entity<TvMetadataEntity>();
        metadata.ToTable("TvMetadata");
        metadata.HasKey(m => m.TmdbId);

        metadata
            .Property(m => m.TmdbId)
            .ValueGeneratedNever();

        metadata
            .Property(m => m.ImdbId)
            .HasMaxLength(30);

        metadata
            .HasMany(m => m.Credits)
            .WithOne()
            .HasForeignKey(c => c.TmdbId)
            .OnDelete(DeleteBehavior.Cascade);

        metadata
            .HasMany(m => m.Companies)
            .WithOne()
            .HasForeignKey(c => c.TmdbId)
            .OnDelete(DeleteBehavior.Cascade);

        var metadataCredit = model.Entity<TvMetadataCreditEntity>();
        metadataCredit.ToTable("TvMetadataCredits");

        metadataCredit.HasKey(c => new
        {
            c.TmdbId,
            c.Position,
        });

        metadataCredit
            .Property(c => c.Name)
            .HasMaxLength(500);

        metadataCredit
            .Property(c => c.Role)
            .HasMaxLength(30);

        var company = model.Entity<TvMetadataCompanyEntity>();
        company.ToTable("TvMetadataCompanies");

        company.HasKey(c => new
        {
            c.TmdbId,
            c.Position,
        });

        company
            .Property(c => c.Name)
            .HasMaxLength(500);
    }
}
