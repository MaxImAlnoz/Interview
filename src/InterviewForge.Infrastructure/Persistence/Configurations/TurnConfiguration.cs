using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class TurnConfiguration : IEntityTypeConfiguration<Turn>
{
    public void Configure(EntityTypeBuilder<Turn> b)
    {
        b.ToTable("turn", t =>
        {
            t.HasCheckConstraint("ck_turn_1", "seq > 0");
            t.HasCheckConstraint("ck_turn_2", "status IN ('generating','awaiting_answer','routing','completed','failed','abandoned')");
            t.HasCheckConstraint("ck_turn_3", "action IN ('new','follow_up')");
            t.HasCheckConstraint("ck_turn_4", "question_source IN ('ai','fallback')");
            t.HasCheckConstraint("ck_turn_5", "status NOT IN ('awaiting_answer','routing') OR question_text IS NOT NULL");
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.Seq).HasColumnName("seq");
        b.Property(x => x.Status).HasColumnName("status").IsRequired();
        b.Property(x => x.CriterionId).HasColumnName("criterion_id");
        b.Property(x => x.Action).HasColumnName("action");
        b.Property(x => x.QuestionText).HasColumnName("question_text");
        b.Property(x => x.QuestionSource).HasColumnName("question_source");
        b.Property(x => x.PlanningSnapshot).HasColumnName("planning_snapshot").HasColumnType("jsonb");
        b.Property(x => x.RoutingSkipped).HasColumnName("routing_skipped").HasDefaultValueSql("false").HasSentinel(false);
        b.Property(x => x.RoutingCovered).HasColumnName("routing_covered");
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => new { x.InterviewId, x.Seq }).IsUnique();
        b.HasIndex(x => x.InterviewId, "ux_turn_one_open").IsUnique().HasFilter("status IN ('generating','awaiting_answer','routing')");
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Criterion>().WithMany().HasForeignKey(x => x.CriterionId).OnDelete(DeleteBehavior.NoAction);
    }
}
