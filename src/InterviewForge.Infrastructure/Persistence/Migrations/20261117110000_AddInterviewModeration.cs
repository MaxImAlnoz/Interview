using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InterviewForgeDbContext))]
[Migration("20261117110000_AddInterviewModeration")]
public sealed class AddInterviewModeration : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE interview_moderation (
            interview_id uuid PRIMARY KEY REFERENCES interview(id) ON DELETE CASCADE,
            moderator_user_id uuid NOT NULL REFERENCES app_user(id),
            verdict text NOT NULL CHECK (verdict IN ('approved','flagged')),
            comment text NOT NULL DEFAULT '' CHECK (length(comment) <= 2000),
            created_at timestamptz NOT NULL DEFAULT now()
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE IF EXISTS interview_moderation;");
}
