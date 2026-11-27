using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class InterviewEventConfiguration : IEntityTypeConfiguration<InterviewEvent>
{
    public void Configure(EntityTypeBuilder<InterviewEvent> b)
    {
        b.ToTable("interview_event", t =>
        {
        });
        b.HasKey(x => new { x.InterviewId, x.Seq });
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.Seq).HasColumnName("seq");
        b.Property(x => x.Type).HasColumnName("type").IsRequired();
        b.Property(x => x.Payload).HasColumnName("payload").HasColumnType("jsonb").HasDefaultValueSql("'{}'").IsRequired();
        b.Property(x => x.CreatedAt).HasColumnName("created_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.Cascade);
    }
}
