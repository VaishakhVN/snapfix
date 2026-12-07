using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class JobOperations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "resolution",
                table: "jobs",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "resolved_at",
                table: "jobs",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "resolved_by",
                table: "jobs",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_jobs_finished_at",
                table: "jobs",
                column: "finished_at",
                filter: "status IN ('Succeeded', 'Dead')");

            migrationBuilder.CreateIndex(
                name: "ix_jobs_tenant_id_finished_at",
                table: "jobs",
                columns: new[] { "tenant_id", "finished_at" },
                filter: "status = 'Dead'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_jobs_resolution",
                table: "jobs",
                sql: "resolution IN ('Retried', 'Handled') AND resolved_at IS NOT NULL AND resolved_by IS NOT NULL OR resolution IS NULL AND resolved_at IS NULL AND resolved_by IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_jobs_finished_at",
                table: "jobs");

            migrationBuilder.DropIndex(
                name: "ix_jobs_tenant_id_finished_at",
                table: "jobs");

            migrationBuilder.DropCheckConstraint(
                name: "ck_jobs_resolution",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "resolution",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "resolved_at",
                table: "jobs");

            migrationBuilder.DropColumn(
                name: "resolved_by",
                table: "jobs");
        }
    }
}
