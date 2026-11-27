using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class InterviewConfiguration : IEntityTypeConfiguration<Interview>
{
    public void Configure(EntityTypeBuilder<Interview> b)
    {
        b.ToTable("interview", t =>
        {
            t.HasCheckConstraint("ck_interview_1", "status IN ('active','finishing','completed','failed')");
            t.HasCheckConstraint("ck_interview_2", "finish_reason IN ('coverage_reached','max_turns','user_requested', 'generation_failed','routing_failed','idle')");
            t.HasCheckConstraint("ck_interview_3", "last_event_seq >= 0");
            t.HasCheckConstraint("ck_interview_4", "status <> 'finishing' OR (finish_reason IS NOT NULL AND finalize_deadline_at IS NOT NULL)");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.ProfileId).HasColumnName("profile_id");
        b.Property(x => x.ClientRequestId).HasColumnName("client_request_id");
        b.Property(x => x.AccessTokenHash).HasColumnName("access_token_hash").HasColumnType("bytea");
        b.Property(x => x.Status).HasColumnName("status").HasDefaultValueSql("'active'").IsRequired();
        b.Property(x => x.FinishReason).HasColumnName("finish_reason");
        b.Property(x => x.FailureReason).HasColumnName("failure_reason");
        b.Property(x => x.ProfileSnapshot).HasColumnName("profile_snapshot").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.ConfigSnapshot).HasColumnName("config_snapshot").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.LastActivityAt).HasColumnName("last_activity_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.LastEventSeq).HasColumnName("last_event_seq").HasDefaultValueSql("0");
        b.Property(x => x.FinishingSince).HasColumnName("finishing_since").HasColumnType("timestamp with time zone");
        b.Property(x => x.FinalizeDeadlineAt).HasColumnName("finalize_deadline_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.CompletedAt).HasColumnName("completed_at").HasColumnType("timestamp with time zone");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => new { x.ProfileId, x.ClientRequestId }).IsUnique();
        b.HasIndex(x => new { x.Status, x.LastActivityAt }, "ix_interview_status_activity");
        b.HasOne<TestProfile>().WithMany().HasForeignKey(x => x.ProfileId).OnDelete(DeleteBehavior.NoAction);
    }
}
