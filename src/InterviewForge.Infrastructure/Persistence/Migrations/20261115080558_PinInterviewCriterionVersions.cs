using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InterviewForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PinInterviewCriterionVersions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "criterion_version_id",
                table: "turn_criterion",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "criterion_version_id",
                table: "interview_criterion_coverage",
                type: "uuid",
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE interview_criterion_coverage ic
                SET criterion_version_id = (
                  SELECT cv.id FROM criterion_version cv
                  WHERE cv.criterion_id=ic.criterion_id
                  ORDER BY (cv.status='approved') DESC, cv.version DESC LIMIT 1
                );

                INSERT INTO interview_criterion_coverage(interview_id,criterion_id,criterion_version_id,required)
                SELECT i.id,c.id,cv.id,false
                FROM interview i
                JOIN test_profile p ON p.id=i.profile_id
                JOIN criterion c ON c.level IN (p.target_level, CASE p.target_level WHEN 'Senior' THEN 'Middle' WHEN 'Middle' THEN 'Junior' ELSE 'Junior' END)
                JOIN competency comp ON comp.id=c.competency_id
                JOIN LATERAL (
                  SELECT id FROM criterion_version
                  WHERE criterion_id=c.id AND status='approved' ORDER BY version DESC LIMIT 1
                ) cv ON true
                WHERE i.status='active'
                  AND (NOT EXISTS (SELECT 1 FROM criterion_role cr WHERE cr.criterion_id=c.id)
                       OR EXISTS (SELECT 1 FROM criterion_role cr WHERE cr.criterion_id=c.id AND cr.role_key=lower(trim(p.role))))
                  AND (NOT EXISTS (SELECT 1 FROM criterion_technology ct WHERE ct.criterion_id=c.id)
                       OR EXISTS (SELECT 1 FROM criterion_technology ct JOIN profile_technology pt ON pt.technology_id=ct.technology_id
                                  WHERE ct.criterion_id=c.id AND pt.profile_id=p.id))
                ON CONFLICT(interview_id,criterion_id) DO NOTHING;

                UPDATE turn_criterion tc
                SET criterion_version_id = COALESCE(
                  (SELECT r.criterion_version_id
                   FROM evaluation_result r JOIN answer a ON a.id=r.answer_id
                   WHERE a.turn_id=tc.turn_id AND r.criterion_id=tc.criterion_id
                   ORDER BY a.accepted_at DESC LIMIT 1),
                  (SELECT ic.criterion_version_id
                   FROM interview_criterion_coverage ic JOIN turn t ON t.interview_id=ic.interview_id
                   WHERE t.id=tc.turn_id AND ic.criterion_id=tc.criterion_id),
                  (SELECT cv.id FROM criterion_version cv
                   WHERE cv.criterion_id=tc.criterion_id
                   ORDER BY (cv.status='approved') DESC, cv.version DESC LIMIT 1)
                );
                """);

            migrationBuilder.AlterColumn<Guid>(name: "criterion_version_id", table: "turn_criterion", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);
            migrationBuilder.AlterColumn<Guid>(name: "criterion_version_id", table: "interview_criterion_coverage", type: "uuid", nullable: false, oldClrType: typeof(Guid), oldType: "uuid", oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_turn_criterion_criterion_version_id",
                table: "turn_criterion",
                column: "criterion_version_id");

            migrationBuilder.CreateIndex(
                name: "IX_interview_criterion_coverage_criterion_version_id",
                table: "interview_criterion_coverage",
                column: "criterion_version_id");

            migrationBuilder.AddForeignKey(
                name: "FK_interview_criterion_coverage_criterion_version_criterion_ve~",
                table: "interview_criterion_coverage",
                column: "criterion_version_id",
                principalTable: "criterion_version",
                principalColumn: "id");

            migrationBuilder.AddForeignKey(
                name: "FK_turn_criterion_criterion_version_criterion_version_id",
                table: "turn_criterion",
                column: "criterion_version_id",
                principalTable: "criterion_version",
                principalColumn: "id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_interview_criterion_coverage_criterion_version_criterion_ve~",
                table: "interview_criterion_coverage");

            migrationBuilder.DropForeignKey(
                name: "FK_turn_criterion_criterion_version_criterion_version_id",
                table: "turn_criterion");

            migrationBuilder.DropIndex(
                name: "IX_turn_criterion_criterion_version_id",
                table: "turn_criterion");

            migrationBuilder.DropIndex(
                name: "IX_interview_criterion_coverage_criterion_version_id",
                table: "interview_criterion_coverage");

            migrationBuilder.DropColumn(
                name: "criterion_version_id",
                table: "turn_criterion");

            migrationBuilder.DropColumn(
                name: "criterion_version_id",
                table: "interview_criterion_coverage");
        }
    }
}
