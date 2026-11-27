using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class CriterionRoleConfiguration : IEntityTypeConfiguration<CriterionRole>
{
    public void Configure(EntityTypeBuilder<CriterionRole> b)
    {
        b.ToTable("criterion_role", t => t.HasCheckConstraint("ck_criterion_role_key", "length(trim(role_key)) > 0"));
        b.HasKey(x => new { x.CriterionId, x.RoleKey });
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.RoleKey).HasColumnName("role_key").IsRequired();
        b.HasIndex(x => new { x.RoleKey, x.CriterionId }, "ix_criterion_role_key");
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.Cascade);
    }
}
