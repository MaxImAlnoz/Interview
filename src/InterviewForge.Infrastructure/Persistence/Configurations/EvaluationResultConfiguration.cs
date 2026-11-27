using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class EvaluationResultConfiguration : IEntityTypeConfiguration<EvaluationResult>
{
    public void Configure(EntityTypeBuilder<EvaluationResult> b)
    {
        b.ToTable("evaluation_result", t =>
        {
            t.HasCheckConstraint("ck_evaluation_result_1", "coverage_status IN ('revealed','partial','not_revealed','skipped')");
            t.HasCheckConstraint("ck_evaluation_result_2", "s IN (0, 0.5, 1)");
            t.HasCheckConstraint("ck_evaluation_result_3", "state IN ('final')");
            t.HasCheckConstraint("ck_evaluation_result_4", "(coverage_status = 'skipped') = (s IS NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.AnswerId).HasColumnName("answer_id");
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.CriterionVersionId).HasColumnName("criterion_version_id");
        b.Property(x => x.CoverageStatus).HasColumnName("coverage_status").IsRequired();
        b.Property(x => x.S).HasColumnName("s").HasColumnType("numeric(3,2)");
        b.Property(x => x.FactualErrors).HasColumnName("factual_errors").HasColumnType("jsonb").HasDefaultValueSql("'[]'").IsRequired();
        b.Property(x => x.EvidenceFragments).HasColumnName("evidence_fragments").HasColumnType("jsonb").HasDefaultValueSql("'[]'").IsRequired();
        b.Property(x => x.Explanation).HasColumnName("explanation");
        b.Property(x => x.PromptVersion).HasColumnName("prompt_version").IsRequired();
        b.Property(x => x.State).HasColumnName("state").HasDefaultValueSql("'final'").IsRequired();
        b.Property(x => x.IsLate).HasColumnName("is_late").HasDefaultValueSql("false").HasSentinel(false);
        b.Property(x => x.AppliedAt).HasColumnName("applied_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => new { x.AnswerId, x.CriterionId }).IsUnique();
        b.HasOne<Answer>().WithMany().HasForeignKey(x => x.AnswerId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<CriterionVersion>().WithMany().HasForeignKey(x => x.CriterionVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}
