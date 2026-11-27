using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class TurnCriterionConfiguration : IEntityTypeConfiguration<TurnCriterion>
{
    public void Configure(EntityTypeBuilder<TurnCriterion> b)
    {
        b.ToTable("turn_criterion", t =>
        {
        });
        b.HasKey(x => new { x.TurnId, x.CriterionId });
        b.Property(x => x.TurnId).HasColumnName("turn_id");
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.CriterionVersionId).HasColumnName("criterion_version_id");
        b.HasOne<Turn>().WithMany().HasForeignKey(x => x.TurnId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<CriterionVersion>().WithMany().HasForeignKey(x => x.CriterionVersionId).OnDelete(DeleteBehavior.NoAction);
    }
}
