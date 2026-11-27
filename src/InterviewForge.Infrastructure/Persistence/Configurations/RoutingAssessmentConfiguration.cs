using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class RoutingAssessmentConfiguration : IEntityTypeConfiguration<RoutingAssessment>
{
    public void Configure(EntityTypeBuilder<RoutingAssessment> b)
    {
        b.ToTable("routing_assessment", t =>
        {
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.AnswerId).HasColumnName("answer_id");
        b.Property(x => x.Result).HasColumnName("result").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => x.AnswerId).IsUnique();
        b.HasOne<Answer>().WithMany().HasForeignKey(x => x.AnswerId).OnDelete(DeleteBehavior.NoAction);
    }
}
