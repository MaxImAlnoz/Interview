using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CriterionConfiguration : IEntityTypeConfiguration<Criterion>
{
    public void Configure(EntityTypeBuilder<Criterion> b)
    {
        b.ToTable("criterion", t =>
        {
            t.HasCheckConstraint("ck_criterion_1", "level IN ('Junior','Middle','Senior')");
            t.HasCheckConstraint("ck_criterion_2", "dimension IN ('K','P','E','A')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.CompetencyId).HasColumnName("competency_id");
        b.Property(x => x.Level).HasColumnName("level").IsRequired();
        b.Property(x => x.Dimension).HasColumnName("dimension").IsRequired();
        b.Property(x => x.BundleGroup).HasColumnName("bundle_group");
        b.HasOne<Competency>().WithMany().HasForeignKey(x => x.CompetencyId).OnDelete(DeleteBehavior.NoAction);
    }
}
