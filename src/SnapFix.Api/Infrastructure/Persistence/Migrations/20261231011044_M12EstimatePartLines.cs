using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M12EstimatePartLines : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_lines_kind",
                table: "estimate_lines");

            migrationBuilder.AddColumn<int>(
                name: "digest_version",
                table: "estimates",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<Guid>(
                name: "part_id",
                table: "estimate_lines",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "part_sku",
                table: "estimate_lines",
                type: "character varying(40)",
                maxLength: 40,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimates_digest_version",
                table: "estimates",
                sql: "digest_version IN (1, 2)");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_lines_tenant_id_part_id",
                table: "estimate_lines",
                columns: new[] { "tenant_id", "part_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_lines_kind",
                table: "estimate_lines",
                sql: "kind IN ('Labour', 'Other', 'Part')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines",
                sql: "(kind = 'Part') = (part_id IS NOT NULL AND part_sku IS NOT NULL) AND (part_sku IS NULL OR part_sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$')");

            migrationBuilder.AddForeignKey(
                name: "fk_estimate_lines_parts_tenant_id_part_id",
                table: "estimate_lines",
                columns: new[] { "tenant_id", "part_id" },
                principalTable: "parts",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_estimate_lines_parts_tenant_id_part_id",
                table: "estimate_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimates_digest_version",
                table: "estimates");

            migrationBuilder.DropIndex(
                name: "ix_estimate_lines_tenant_id_part_id",
                table: "estimate_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_lines_kind",
                table: "estimate_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines");

            // The release before this one renders the first digest format only, so an estimate confirmed in the second could never be verified
            // again. This refuses the undo while there is one, and goes with the column. A query would see no row: row-level security hides
            // them all from the migrator.
            migrationBuilder.Sql("ALTER TABLE estimates ADD CONSTRAINT ck_estimates_first_digest CHECK (digest_version = 1);");

            migrationBuilder.DropColumn(
                name: "digest_version",
                table: "estimates");

            migrationBuilder.DropColumn(
                name: "part_id",
                table: "estimate_lines");

            migrationBuilder.DropColumn(
                name: "part_sku",
                table: "estimate_lines");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_lines_kind",
                table: "estimate_lines",
                sql: "kind IN ('Labour', 'Other')");
        }
    }
}
