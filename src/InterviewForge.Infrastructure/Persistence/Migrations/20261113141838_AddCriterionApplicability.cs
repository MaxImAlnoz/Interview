using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace InterviewForge.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddCriterionApplicability : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "criterion_role",
                columns: table => new
                {
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    role_key = table.Column<string>(type: "text", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_criterion_role", x => new { x.criterion_id, x.role_key });
                    table.CheckConstraint("ck_criterion_role_key", "length(trim(role_key)) > 0");
                    table.ForeignKey(
                        name: "FK_criterion_role_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "criterion_technology",
                columns: table => new
                {
                    criterion_id = table.Column<Guid>(type: "uuid", nullable: false),
                    technology_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_criterion_technology", x => new { x.criterion_id, x.technology_id });
                    table.ForeignKey(
                        name: "FK_criterion_technology_criterion_criterion_id",
                        column: x => x.criterion_id,
                        principalTable: "criterion",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_criterion_technology_technology_technology_id",
                        column: x => x.technology_id,
                        principalTable: "technology",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_criterion_role_key",
                table: "criterion_role",
                columns: new[] { "role_key", "criterion_id" });

            migrationBuilder.CreateIndex(
                name: "ix_criterion_technology_technology",
                table: "criterion_technology",
                columns: new[] { "technology_id", "criterion_id" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "criterion_role");

            migrationBuilder.DropTable(
                name: "criterion_technology");
        }
    }
}
