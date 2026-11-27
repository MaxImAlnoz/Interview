using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InterviewForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddReviewerIdentity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_criterion_review_criterion_version_id",
                table: "criterion_review");

            migrationBuilder.AddColumn<Guid>(
                name: "reviewer_user_id",
                table: "criterion_review",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddForeignKey(
                name: "FK_criterion_review_app_user_reviewer_user_id",
                table: "criterion_review",
                column: "reviewer_user_id",
                principalTable: "app_user",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.CreateIndex(
                name: "IX_criterion_review_criterion_version_id_reviewer_user_id",
                table: "criterion_review",
                columns: new[] { "criterion_version_id", "reviewer_user_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_criterion_review_app_user_reviewer_user_id",
                table: "criterion_review");
            migrationBuilder.DropIndex(
                name: "IX_criterion_review_criterion_version_id_reviewer_user_id",
                table: "criterion_review");

            migrationBuilder.DropColumn(
                name: "reviewer_user_id",
                table: "criterion_review");

            migrationBuilder.CreateIndex(
                name: "IX_criterion_review_criterion_version_id",
                table: "criterion_review",
                column: "criterion_version_id");
        }
    }
}
