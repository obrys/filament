using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Filament.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddProjectPlates : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_print_project_types_print_projects_ProjectId",
                table: "print_project_types");

            migrationBuilder.RenameColumn(
                name: "ProjectId",
                table: "print_project_types",
                newName: "PlateId");

            migrationBuilder.RenameIndex(
                name: "IX_print_project_types_ProjectId_FilamentTypeId",
                table: "print_project_types",
                newName: "IX_print_project_types_PlateId_FilamentTypeId");

            migrationBuilder.CreateTable(
                name: "project_plates",
                columns: table => new
                {
                    Id = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    ProjectId = table.Column<string>(type: "varchar(36)", maxLength: 36, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Name = table.Column<string>(type: "varchar(256)", maxLength: 256, nullable: false)
                        .Annotation("MySql:CharSet", "utf8mb4"),
                    Position = table.Column<int>(type: "int", nullable: false),
                    IsArchived = table.Column<bool>(type: "tinyint(1)", nullable: false, defaultValue: false),
                    CreatedAt = table.Column<DateTimeOffset>(type: "datetime(6)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_project_plates", x => x.Id);
                    table.ForeignKey(
                        name: "FK_project_plates_print_projects_ProjectId",
                        column: x => x.ProjectId,
                        principalTable: "print_projects",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                })
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_project_plates_ProjectId_Position",
                table: "project_plates",
                columns: new[] { "ProjectId", "Position" });

            // Data migration: every existing project gets one plate "Plate 1" that REUSES THE
            // PROJECT'S OWN ID as its id (deterministic; ids are opaque). The type lines already
            // reference that id: the ProjectId column was renamed to PlateId above, so they now
            // belong to the plate. Existing prints are linked to it below.
            migrationBuilder.Sql(@"
                INSERT INTO project_plates (Id, ProjectId, Name, Position, IsArchived, CreatedAt)
                SELECT Id, Id, 'Plate 1', 0, 0, CreatedAt FROM print_projects;");

            migrationBuilder.AddColumn<string>(
                name: "PlateId",
                table: "project_prints",
                type: "varchar(36)",
                maxLength: 36,
                nullable: true)
                .Annotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.Sql("UPDATE project_prints SET PlateId = ProjectId;");

            migrationBuilder.AlterColumn<string>(
                name: "PlateId",
                table: "project_prints",
                type: "varchar(36)",
                maxLength: 36,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "varchar(36)",
                oldMaxLength: 36,
                oldNullable: true)
                .Annotation("MySql:CharSet", "utf8mb4")
                .OldAnnotation("MySql:CharSet", "utf8mb4");

            migrationBuilder.CreateIndex(
                name: "IX_project_prints_PlateId",
                table: "project_prints",
                column: "PlateId");

            migrationBuilder.AddForeignKey(
                name: "FK_print_project_types_project_plates_PlateId",
                table: "print_project_types",
                column: "PlateId",
                principalTable: "project_plates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_project_prints_project_plates_PlateId",
                table: "project_prints",
                column: "PlateId",
                principalTable: "project_plates",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_print_project_types_project_plates_PlateId",
                table: "print_project_types");

            migrationBuilder.DropForeignKey(
                name: "FK_project_prints_project_plates_PlateId",
                table: "project_prints");

            // Best-effort rollback: a project's type lines come from its FIRST plate (lowest
            // Position); the type lines of further plates, and the plate structure itself, are
            // lost. Faithful only for single-plate projects — restore a backup otherwise.
            migrationBuilder.Sql(@"
                DELETE t FROM print_project_types t
                JOIN project_plates pl ON pl.Id = t.PlateId
                WHERE pl.Id <> (
                    SELECT p2.Id FROM project_plates p2
                    WHERE p2.ProjectId = pl.ProjectId
                    ORDER BY p2.Position, p2.Id LIMIT 1);");
            migrationBuilder.Sql(@"
                UPDATE print_project_types t
                JOIN project_plates pl ON pl.Id = t.PlateId
                SET t.PlateId = pl.ProjectId;");

            migrationBuilder.DropTable(
                name: "project_plates");

            migrationBuilder.DropIndex(
                name: "IX_project_prints_PlateId",
                table: "project_prints");

            migrationBuilder.DropColumn(
                name: "PlateId",
                table: "project_prints");

            migrationBuilder.RenameColumn(
                name: "PlateId",
                table: "print_project_types",
                newName: "ProjectId");

            migrationBuilder.RenameIndex(
                name: "IX_print_project_types_PlateId_FilamentTypeId",
                table: "print_project_types",
                newName: "IX_print_project_types_ProjectId_FilamentTypeId");

            migrationBuilder.AddForeignKey(
                name: "FK_print_project_types_print_projects_ProjectId",
                table: "print_project_types",
                column: "ProjectId",
                principalTable: "print_projects",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
