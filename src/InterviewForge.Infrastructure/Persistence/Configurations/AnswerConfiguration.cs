using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class AnswerConfiguration : IEntityTypeConfiguration<Answer>
{
    public void Configure(EntityTypeBuilder<Answer> b)
    {
        b.ToTable("answer", t =>
        {
        });
        b.HasKey(x => x.Id);
        b.Property(x => x.Id).HasColumnName("id").HasDefaultValueSql("gen_random_uuid()");
        b.Property(x => x.InterviewId).HasColumnName("interview_id");
        b.Property(x => x.TurnId).HasColumnName("turn_id");
        b.Property(x => x.ClientMessageId).HasColumnName("client_message_id");
        b.Property(x => x.Text).HasColumnName("text").IsRequired();
        b.Property(x => x.TextNormalized).HasColumnName("text_normalized").IsRequired();
        b.Property(x => x.AcceptedAt).HasColumnName("accepted_at").HasColumnType("timestamp with time zone").HasDefaultValueSql("now()");
        b.HasIndex(x => x.TurnId).IsUnique();
        b.HasIndex(x => new { x.InterviewId, x.ClientMessageId }).IsUnique();
        b.HasOne<Interview>().WithMany().HasForeignKey(x => x.InterviewId).OnDelete(DeleteBehavior.Cascade);
        b.HasOne<Turn>().WithMany().HasForeignKey(x => x.TurnId).OnDelete(DeleteBehavior.NoAction);
    }
}
