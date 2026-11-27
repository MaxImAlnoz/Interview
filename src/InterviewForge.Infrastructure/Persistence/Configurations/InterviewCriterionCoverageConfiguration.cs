using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class InterviewCriterionCoverageConfiguration : IEntityTypeConfiguration<InterviewCriterionCoverage>
{
    public void Configure(EntityTypeBuilder<InterviewCriterionCoverage> b)
    {
        b.ToTable("interview_criterion_coverage", t =>
        {
            t.HasCheckConstraint("ck_interview_criterion_coverage_1", "followups_used BETWEEN 0 AND 2");
        });
        b.HasKey(x => new { x.InterviewId, x.CriterionId });
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.CriterionVersionId).HasColumnName("criterion_version_id");
        b.Property(x => x.Required).HasColumnName("required").HasDefaultValueSql("true").HasSentinel(true);
        b.Property(x => x.FollowupsUsed).HasColumnName("followups_used").HasDefaultValueSql("0");
        b.Property(x => x.RoutingCovered).HasColumnName("routing_covered").HasDefaultValueSql("false").HasSentinel(false);
        b.Property(x => x.FinalCovered).HasColumnName("final_covered");
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<CriterionVersion>().WithMany().HasForeignKey(x => x.CriterionVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}
