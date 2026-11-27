using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CriterionReviewConfiguration : IEntityTypeConfiguration<CriterionReview>
{
    public void Configure(EntityTypeBuilder<CriterionReview> b)
    {
        b.ToTable("criterion_review", t =>
        {
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.CriterionVersionId).HasColumnName("criterion_version_id");
        b.Property(x => x.ReviewerUserId).HasColumnName("reviewer_user_id");
        b.Property(x => x.Reviewer).HasColumnName("reviewer").IsRequired();
        b.Property(x => x.Verdict).HasColumnName("verdict").IsRequired();
        b.Property(x => x.Comment).HasColumnName("comment");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasOne<CriterionVersion>().WithMany().HasForeignKey(x => x.CriterionVersionId).OnDelete(DeleteBehavior.NoAction);
        b.HasIndex(x => new { x.CriterionVersionId, x.ReviewerUserId }).IsUnique();
    }
}
