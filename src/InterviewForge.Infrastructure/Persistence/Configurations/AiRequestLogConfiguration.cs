using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class AiRequestLogConfiguration : IEntityTypeConfiguration<AiRequestLog>
{
    public void Configure(EntityTypeBuilder<AiRequestLog> b)
    {
        b.ToTable("ai_request_log", t =>
        {
            t.HasCheckConstraint("ck_ai_request_log_1", "purpose IN ('routing','interview','evaluation','task_generation','report')");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.JobId).HasColumnName("job_id");
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.Purpose).HasColumnName("purpose").IsRequired();
        b.Property(x => x.Provider).HasColumnName("provider").IsRequired();
        b.Property(x => x.Model).HasColumnName("model").IsRequired();
        b.Property(x => x.PromptVersion).HasColumnName("prompt_version").IsRequired();
        b.Property(x => x.Status).HasColumnName("status").IsRequired();
        b.Property(x => x.TokensInput).HasColumnName("tokens_input");
        b.Property(x => x.TokensOutput).HasColumnName("tokens_output");
        b.Property(x => x.Cost).HasColumnName("cost").HasColumnType("numeric(12,6)");
        b.Property(x => x.DurationMs).HasColumnName("duration_ms");
        b.Property(x => x.ErrorCode).HasColumnName("error_code");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamp with time zone");
        b.HasOne<BackgroundJob>().WithMany().HasForeignKey(x => x.JobId).OnDelete(DeleteBehavior.NoAction);
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.NoAction);
    }
}
