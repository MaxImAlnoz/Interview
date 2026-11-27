using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CriterionTechnologyConfiguration : IEntityTypeConfiguration<CriterionTechnology>
{
    public void Configure(EntityTypeBuilder<CriterionTechnology> b)
    {
        b.ToTable("criterion_technology");
        b.HasKey(x => new { x.CriterionId, x.TechnologyId });
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.TechnologyId).HasColumnName("technology_id");
        b.HasIndex(x => new { x.TechnologyId, x.CriterionId }, "ix_criterion_technology_technology");
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Technology>().WithMany().HasForeignKey(x => x.TechnologyId).OnDelete(DeleteBehavior.Cascade);
    }
}
