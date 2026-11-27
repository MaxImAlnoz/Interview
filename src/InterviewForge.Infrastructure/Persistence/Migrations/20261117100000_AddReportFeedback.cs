using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace InterviewForge.Infrastructure.Persistence.Migrations;

[DbContext(typeof(InterviewForgeDbContext))]
[Migration("20261117100000_AddReportFeedback")]
public sealed class AddReportFeedback : Migration
{
    protected override void Up(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("""
        CREATE TABLE report_feedback (
            id uuid PRIMARY KEY DEFAULT gen_random_uuid(),
            interview_id uuid NOT NULL REFERENCES interview(id) ON DELETE CASCADE,
            user_id uuid NOT NULL REFERENCES app_user(id) ON DELETE CASCADE,
            kind text NOT NULL CHECK (kind IN ('accurate','inaccurate','other')),
            message text NOT NULL DEFAULT '' CHECK (length(message) <= 2000),
            created_at timestamptz NOT NULL DEFAULT now(),
            UNIQUE(interview_id,user_id)
        );
        """);

    protected override void Down(MigrationBuilder migrationBuilder) => migrationBuilder.Sql("DROP TABLE IF EXISTS report_feedback;");
}
