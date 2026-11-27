using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class BackgroundJobConfiguration : IEntityTypeConfiguration<BackgroundJob>
{
    public void Configure(EntityTypeBuilder<BackgroundJob> b)
    {
        b.ToTable("background_job", t =>
        {
            t.HasCheckConstraint("ck_background_job_1", "job_type IN ('generate_turn','route_answer','evaluate_answer','finalize_interview','build_report')");
            t.HasCheckConstraint("ck_background_job_2", "status IN ('pending','running','succeeded','dead')");
            t.HasCheckConstraint("ck_background_job_3", "attempts >= 0");
            t.HasCheckConstraint("ck_background_job_4", "max_attempts > 0");
            t.HasCheckConstraint("ck_background_job_5", "defer_count >= 0");
            t.HasCheckConstraint("ck_background_job_6", "recovery_count >= 0");
            t.HasCheckConstraint("ck_background_job_7", "attempts <= max_attempts");
            t.HasCheckConstraint("ck_background_job_8", "status <> 'running' OR (locked_by IS NOT NULL AND locked_until IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.JobType).HasColumnName("job_type").IsRequired();
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb").HasDefaultValueSql("'{}'").IsRequired();
        b.Property(x => x.Status).HasColumnName("status").HasDefaultValueSql("'pending'").IsRequired();
        b.Property(x => x.DedupeKey).HasColumnName("dedupe_key").IsRequired();
        b.Property(x => x.Attempts).HasColumnName("attempts").HasDefaultValueSql("0");
        b.Property(x => x.MaxAttempts).HasColumnName("max_attempts");
        b.Property(x => x.DeferCount).HasColumnName("defer_count").HasDefaultValueSql("0");
        b.Property(x => x.RecoveryCount).HasColumnName("recovery_count").HasDefaultValueSql("0");
        b.Property(x => x.RunAfter).HasColumnName("run_after").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.LockedBy).HasColumnName("locked_by");
        b.Property(x => x.LockedUntil).HasColumnName("locked_until").HasColumnType("timestamp with time zone");
        b.Property(x => x.LeaseToken).HasColumnName("lease_token").HasDefaultValueSql("0");
        b.Property(x => x.LastError).HasColumnName("last_error");
        b.Property(x => x.HandledAt).HasColumnName("handled_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.UpdatedAt).HasColumnName("updated_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => x.DedupeKey).IsUnique();
        b.HasIndex(x => x.RunAfter, "ix_job_pending").HasFilter("status = 'pending'");
        b.HasIndex(x => x.LockedUntil, "ix_job_running").HasFilter("status = 'running'");
        b.HasIndex(x => x.JobType, "ix_job_dead_unhandled").HasFilter("status = 'dead' AND handled_at IS NULL");
        b.HasIndex(x => new { x.InterviewId, x.JobType }, "ix_job_interview");
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.NoAction);
    }
}
