using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class InterviewReportConfiguration : IEntityTypeConfiguration<InterviewReport>
{
    public void Configure(EntityTypeBuilder<InterviewReport> b)
    {
        b.ToTable("interview_report", t =>
        {
            t.HasCheckConstraint("ck_interview_report_1", "report_version > 0");
            t.HasCheckConstraint("ck_interview_report_2", "narrative_status IN ('pending','ready','unavailable')");
        });
        b.HasKey(x => new { x.InterviewId, x.ReportVersion });
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.ReportVersion).HasColumnName("report_version");
        b.Property(x => x.Snapshot).HasColumnName("snapshot").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Narrative).HasColumnName("narrative");
        b.Property(x => x.NarrativeStatus).HasColumnName("narrative_status").HasDefaultValueSql("'pending'").IsRequired();
        b.Property(x => x.NarrativeError).HasColumnName("narrative_error");
        b.Property(x => x.DeterministicReadyAt).HasColumnName("deterministic_ready_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.Property(x => x.NarrativeReadyAt).HasColumnName("narrative_ready_at").HasColumnType("timestamp with time zone");
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.NoAction);
    }
}
