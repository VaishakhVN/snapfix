using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// The one-time ID of a receipt, a count or a write-off (ADR 0027, C1). No row is rewritten: a movement from before has no ID. The undo
    /// loses the IDs, which only protect requests that are still being repeated, and nothing of the stock history.
    /// </summary>
    public partial class M12StockSubmissions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "submission_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ux_stock_movements_submission",
                table: "stock_movements",
                columns: new[] { "tenant_id", "submission_id" },
                unique: true,
                filter: "submission_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_submission",
                table: "stock_movements",
                sql: "submission_id IS NULL OR kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff')");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ux_stock_movements_submission",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_submission",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "submission_id",
                table: "stock_movements");
        }
    }
}
