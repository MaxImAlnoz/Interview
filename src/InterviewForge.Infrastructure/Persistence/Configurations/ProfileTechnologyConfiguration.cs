using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class ProfileTechnologyConfiguration : IEntityTypeConfiguration<ProfileTechnology>
{
    public void Configure(EntityTypeBuilder<ProfileTechnology> b)
    {
        b.ToTable("profile_technology", t =>
        {
        });
        b.HasKey(x => new { x.ProfileId, x.TechnologyId });
        b.Property(x => x.ProfileId).HasColumnName("profile_id");
        b.Property(x => x.TechnologyId).HasColumnName("technology_id");
        b.HasOne<TestProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Technology>().WithMany().HasForeignKey(x => x.TechnologyId).OnDelete(DeleteBehavior.NoAction);
    }
}
