using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class UserCompetencyConfiguration : IEntityTypeConfiguration<UserCompetency>
{
    public void Configure(EntityTypeBuilder<UserCompetency> b)
    {
        b.ToTable("user_competency", t =>
        {
        });
        b.HasKey(x => new { x.ProfileId, x.CompetencyId });
        b.Property(x => x.ProfileId).HasColumnName("profile_id");
        b.Property(x => x.CompetencyId).HasColumnName("competency_id");
        b.Property(x => x.Summary).HasColumnName("summary").HasColumnType("jsonb").HasDefaultValueSql("'{}'").IsRequired();
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasOne<TestProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Competency>().WithMany().HasForeignKey(x => x.CompetencyId).OnDelete(DeleteBehavior.NoAction);
    }
}
