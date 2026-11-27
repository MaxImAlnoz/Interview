using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class EvaluationErrorConfiguration : IEntityTypeConfiguration<EvaluationError>
{
    public void Configure(EntityTypeBuilder<EvaluationError> b)
    {
        b.ToTable("evaluation_error", t =>
        {
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.AnswerId).HasColumnName("answer_id");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.Attempt).HasColumnName("attempt");
        b.Property(x => x.Code).HasColumnName("code").IsRequired();
        b.Property(x => x.Details).HasColumnName("details").HasColumnType("jsonb");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasOne<Answer>().WithMany().HasForeignKey(x => x.AnswerId).OnDelete(DeleteBehavior.NoAction);
    }
}
