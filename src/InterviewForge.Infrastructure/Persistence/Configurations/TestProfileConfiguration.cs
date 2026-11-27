using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class TestProfileConfiguration : IEntityTypeConfiguration<TestProfile>
{
    public void Configure(EntityTypeBuilder<TestProfile> b)
    {
        b.ToTable("test_profile", t =>
        {
            t.HasCheckConstraint("ck_test_profile_1", "target_level IN ('Junior','Middle','Senior')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.Name).HasColumnName("name").IsRequired();
        b.Property(x => x.Role).HasColumnName("role").IsRequired();
        b.Property(x => x.TargetLevel).HasColumnName("target_level").IsRequired();
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
    }
}
