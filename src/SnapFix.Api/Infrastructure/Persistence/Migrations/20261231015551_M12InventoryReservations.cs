using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M12InventoryReservations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_user_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true,
                oldClrType: typeof(Guid),
                oldType: "uuid");

            migrationBuilder.AddColumn<Guid>(
                name: "estimate_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "work_order_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "estimate_part_demands",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    estimate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    approved_total = table.Column<int>(type: "integer", nullable: false),
                    reserved_total = table.Column<int>(type: "integer", nullable: false),
                    approved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    released_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_estimate_part_demands", x => x.id);
                    table.CheckConstraint("ck_estimate_part_demands_approved", "approved_total >= 1");
                    table.CheckConstraint("ck_estimate_part_demands_released", "released_at IS NULL OR reserved_total = 0");
                    table.CheckConstraint("ck_estimate_part_demands_reserved", "reserved_total >= 0 AND reserved_total <= approved_total");
                    table.ForeignKey(
                        name: "fk_estimate_part_demands_estimates_tenant_id_estimate_id_work_",
                        columns: x => new { x.tenant_id, x.estimate_id, x.work_order_id },
                        principalTable: "estimates",
                        principalColumns: new[] { "tenant_id", "id", "work_order_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimate_part_demands_parts_tenant_id_part_id",
                        columns: x => new { x.tenant_id, x.part_id },
                        principalTable: "parts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements",
                sql: "(kind = 'Receipt' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NULL) OR (kind = 'AdjustIn' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL) OR (kind IN ('AdjustOut', 'WriteOff') AND unit_cost IS NULL AND value_delta <= 0 AND reason IS NOT NULL) OR (kind IN ('Reserve', 'Release') AND unit_cost IS NULL AND value_delta = 0 AND reason IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements",
                sql: "kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff', 'Reserve', 'Release')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_link",
                table: "stock_movements",
                sql: "(kind IN ('Reserve', 'Release') AND work_order_id IS NOT NULL AND estimate_id IS NOT NULL) OR (kind NOT IN ('Reserve', 'Release') AND work_order_id IS NULL AND estimate_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_part_demands_part_open",
                table: "estimate_part_demands",
                columns: new[] { "tenant_id", "part_id", "approved_at" },
                filter: "released_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_part_demands_tenant_id_estimate_id_work_order_id",
                table: "estimate_part_demands",
                columns: new[] { "tenant_id", "estimate_id", "work_order_id" });

            migrationBuilder.CreateIndex(
                name: "ux_estimate_part_demands_open",
                table: "estimate_part_demands",
                columns: new[] { "tenant_id", "work_order_id", "part_id" },
                unique: true,
                filter: "released_at IS NULL");

            migrationBuilder.EnableTenantRls("estimate_part_demands");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_link",
                table: "stock_movements");

            // Stock movements are append-only, so this undo cannot rewrite history: it refuses while any reservation, release or
            // fill-made movement exists, and while any movement has no actor. Restoring NOT NULL without a default avoids the UPDATE
            // that a default would make, and the append-only trigger refuses that UPDATE even on an empty table.
            migrationBuilder.Sql(
                """
                DO $$
                BEGIN
                    IF EXISTS (SELECT 1 FROM stock_movements WHERE kind IN ('Reserve', 'Release') OR actor_user_id IS NULL) THEN
                        RAISE EXCEPTION 'Undo refused: stock movements record reservations or fills, which are append-only.';
                    END IF;
                END
                $$;
                """);

            migrationBuilder.DropColumn(
                name: "estimate_id",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "work_order_id",
                table: "stock_movements");

            migrationBuilder.AlterColumn<Guid>(
                name: "actor_user_id",
                table: "stock_movements",
                type: "uuid",
                nullable: false,
                oldClrType: typeof(Guid),
                oldType: "uuid",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements",
                sql: "(kind = 'Receipt' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NULL) OR (kind = 'AdjustIn' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL) OR (kind IN ('AdjustOut', 'WriteOff') AND unit_cost IS NULL AND value_delta <= 0 AND reason IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements",
                sql: "kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff')");
        }
    }
}
