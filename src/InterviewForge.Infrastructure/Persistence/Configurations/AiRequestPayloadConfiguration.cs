using InterviewForge.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace InterviewForge.Infrastructure.Persistence.Configurations;

public class AiRequestPayloadConfiguration : IEntityTypeConfiguration<AiRequestPayload>
{
    public void Configure(EntityTypeBuilder<AiRequestPayload> b)
    {
        b.ToTable("ai_request_payload", t =>
        {
        });
        b.HasKey(x => x.RequestId);
        b.Property(x => x.RequestId).HasColumnName("request_id");
        b.Property(x => x.Request).HasColumnName("request").HasColumnType("jsonb").IsRequired();
        b.Property(x => x.Response).HasColumnName("response").HasColumnType("jsonb");
        b.HasOne<AiRequestLog>().WithMany().HasForeignKey(x => x.RequestId).OnDelete(DeleteBehavior.Cascade);
    }
}
