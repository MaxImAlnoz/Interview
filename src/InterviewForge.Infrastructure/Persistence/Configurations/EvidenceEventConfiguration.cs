using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class EvidenceEventConfiguration : IEntityTypeConfiguration<EvidenceEvent>
{
    public void Configure(EntityTypeBuilder<EvidenceEvent> b)
    {
        b.ToTable("evidence_event", t =>
        {
            t.HasCheckConstraint("ck_evidence_event_1", "dimension IN ('K','P','E','A')");
            t.HasCheckConstraint("ck_evidence_event_2", "level IN ('Junior','Middle','Senior')");
            t.HasCheckConstraint("ck_evidence_event_3", "s_eff BETWEEN 0 AND 1");
            t.HasCheckConstraint("ck_evidence_event_4", "k > 0");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").UseIdentityAlwaysColumn();
        b.Property(x => x.ResultId).HasColumnName("result_id");
        b.Property(x => x.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
        b.Property(x => x.ProfileId).HasColumnName("profile_id");
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.CriterionVersionId).HasColumnName("criterion_version_id");
        b.Property(x => x.CompetencyId).HasColumnName("competency_id");
        b.Property(x => x.Dimension).HasColumnName("dimension").IsRequired();
        b.Property(x => x.Level).HasColumnName("level").IsRequired();
        b.Property(x => x.SRaw).HasColumnName("s_raw").HasColumnType("numeric(3,2)");
        b.Property(x => x.SEff).HasColumnName("s_eff").HasColumnType("numeric(4,3)");
        b.Property(x => x.K).HasColumnName("k").HasColumnType("numeric(8,5)");
        b.Property(x => x.CalculationVersion).HasColumnName("calculation_version").IsRequired();
        b.Property(x => x.State).HasColumnName("state").HasDefaultValueSql("'applied'").IsRequired();
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => x.ResultId).IsUnique();
        b.HasIndex(x => x.IdempotencyKey).IsUnique();
        b.HasIndex(x => new { x.ProfileId, x.CompetencyId, x.Dimension, x.Level }, "ix_evidence_group");
        b.HasOne<EvaluationResult>().WithMany().HasForeignKey(x => x.ResultId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<TestProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<CriterionVersion>().WithMany().HasForeignKey(x => x.CriterionVersionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Competency>().WithMany().HasForeignKey(x => x.CompetencyId).OnDelete(DeleteBehavior.NoAction);
    }
}
