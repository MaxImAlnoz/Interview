using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CriterionVersionConfiguration : IEntityTypeConfiguration<CriterionVersion>
{
    public void Configure(EntityTypeBuilder<CriterionVersion> b)
    {
        b.ToTable("criterion_version", t =>
        {
            t.HasCheckConstraint("ck_criterion_version_1", "version > 0");
            t.HasCheckConstraint("ck_criterion_version_2", "weight > 0");
            t.HasCheckConstraint("ck_criterion_version_3", "status IN ('draft','review','approved','deprecated','disputed')");
            t.HasCheckConstraint("ck_criterion_version_4", "review_status IN ('unreviewed','internally_reviewed','expert_reviewed')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.Version).HasColumnName("version");
        b.Property(x => x.Statement).HasColumnName("statement").IsRequired();
        b.Property(x => x.Weight).HasColumnName("weight").HasColumnType("numeric(6,3)");
        b.Property(x => x.IsCritical).HasColumnName("is_critical").HasDefaultValueSql("false").HasSentinel(false);
        b.Property(x => x.TypicalErrors).HasColumnName("typical_errors").HasColumnType("jsonb").HasDefaultValueSql("'[]'").IsRequired();
        b.Property(x => x.FallbackQuestion).HasColumnName("fallback_question");
        b.Property(x => x.Status).HasColumnName("status").IsRequired();
        b.Property(x => x.ReviewStatus).HasColumnName("review_status").HasDefaultValueSql("'unreviewed'").IsRequired();
        b.Property(x => x.GitCommit).HasColumnName("git_commit");
        b.Property(x => x.ContentHash).HasColumnName("content_hash");
        b.HasIndex(x => new { x.CriterionId, x.Version }).IsUnique();
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
    }
}
