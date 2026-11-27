using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CompetencyMasteryCacheConfiguration : IEntityTypeConfiguration<CompetencyMasteryCache>
{
    public void Configure(EntityTypeBuilder<CompetencyMasteryCache> b)
    {
        b.ToTable("competency_mastery_cache", t =>
        {
            t.HasCheckConstraint("ck_competency_mastery_cache_1", "dimension IN ('K','P','E','A')");
            t.HasCheckConstraint("ck_competency_mastery_cache_2", "level IN ('Junior','Middle','Senior')");
            t.HasCheckConstraint("ck_competency_mastery_cache_3", "distinct_sessions >= 0");
        });
        b.HasKey(x => new { x.ProfileId, x.CompetencyId, x.Dimension, x.Level });
        b.Property(x => x.ProfileId).HasColumnName("profile_id");
        b.Property(x => x.CompetencyId).HasColumnName("competency_id");
        b.Property(x => x.Dimension).HasColumnName("dimension").IsRequired();
        b.Property(x => x.Level).HasColumnName("level").IsRequired();
        b.Property(x => x.Alpha).HasColumnName("alpha");
        b.Property(x => x.Beta).HasColumnName("beta");
        b.Property(x => x.AsOf).HasColumnName("as_of").HasColumnType("timestamp with time zone");
        b.Property(x => x.LastAppliedEventId).HasColumnName("last_applied_event_id");
        b.Property(x => x.CalculationVersion).HasColumnName("calculation_version").IsRequired();
        b.Property(x => x.LastRecalculatedAt).HasColumnName("last_recalculated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.DistinctSessions).HasColumnName("distinct_sessions").HasDefaultValueSql("0");
        b.HasOne<TestProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Competency>().WithMany().HasForeignKey(x => x.CompetencyId).OnDelete(DeleteBehavior.NoAction);
    }
}
