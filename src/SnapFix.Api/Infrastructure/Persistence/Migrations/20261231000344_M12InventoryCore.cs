using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M12InventoryCore : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "parts",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sku = table.Column<string>(type: "character varying(40)", maxLength: 40, nullable: false),
                    name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    reorder_level = table.Column<int>(type: "integer", nullable: true),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    archived_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_parts", x => x.id);
                    table.UniqueConstraint("ak_parts_tenant_id_id", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_parts_name", "char_length(name) BETWEEN 1 AND 120");
                    table.CheckConstraint("ck_parts_reorder", "reorder_level IS NULL OR reorder_level >= 0");
                    table.CheckConstraint("ck_parts_sku", "sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$'");
                    table.CheckConstraint("ck_parts_version", "version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "stock_balances",
                columns: table => new
                {
                    part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    on_hand = table.Column<int>(type: "integer", nullable: false),
                    reserved = table.Column<int>(type: "integer", nullable: false),
                    value = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_balances", x => x.part_id);
                    table.CheckConstraint("ck_stock_balances_on_hand", "on_hand >= 0");
                    table.CheckConstraint("ck_stock_balances_reserved", "reserved >= 0 AND reserved <= on_hand");
                    table.CheckConstraint("ck_stock_balances_value", "value >= 0 AND (on_hand > 0 OR value = 0)");
                    table.CheckConstraint("ck_stock_balances_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_stock_balances_parts_tenant_id_part_id",
                        columns: x => new { x.tenant_id, x.part_id },
                        principalTable: "parts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "stock_movements",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    part_id = table.Column<Guid>(type: "uuid", nullable: false),
                    kind = table.Column<string>(type: "character varying(16)", maxLength: 16, nullable: false),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    unit_cost = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: true),
                    value_delta = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    value_after = table.Column<decimal>(type: "numeric(18,4)", precision: 18, scale: 4, nullable: false),
                    on_hand_after = table.Column<int>(type: "integer", nullable: false),
                    reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_stock_movements", x => x.id);
                    table.CheckConstraint("ck_stock_movements_after", "on_hand_after >= 0 AND value_after >= 0");
                    table.CheckConstraint("ck_stock_movements_cost", "(kind = 'Receipt' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NULL) OR (kind = 'AdjustIn' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL) OR (kind IN ('AdjustOut', 'WriteOff') AND unit_cost IS NULL AND value_delta <= 0 AND reason IS NOT NULL)");
                    table.CheckConstraint("ck_stock_movements_kind", "kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff')");
                    table.CheckConstraint("ck_stock_movements_quantity", "quantity > 0");
                    table.CheckConstraint("ck_stock_movements_reason", "reason IS NULL OR char_length(reason) BETWEEN 1 AND 200");
                    table.ForeignKey(
                        name: "fk_stock_movements_parts_tenant_id_part_id",
                        columns: x => new { x.tenant_id, x.part_id },
                        principalTable: "parts",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_stock_balances_tenant_id_part_id",
                table: "stock_balances",
                columns: new[] { "tenant_id", "part_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_part_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "part_id" });

            // Every tenant-owned table is isolated by row-level security (ADR 0002 and DatabaseRoleTests).
            migrationBuilder.EnableTenantRls("parts");
            migrationBuilder.EnableTenantRls("stock_balances");
            migrationBuilder.EnableTenantRls("stock_movements");

            // A SKU is unique within a shop, ignoring case (ADR 0027, decision 1). The database enforces it, not only the API.
            migrationBuilder.Sql("CREATE UNIQUE INDEX ux_parts_sku_ci ON parts (tenant_id, lower(sku));");

            // Movements are append-only (ADR 0027, decision 3): no change and no removal, not even by truncation. The application role
            // has no TRUNCATE privilege either, as for the other append-only tables.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_stock_movement_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'stock movements are append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER stock_movements_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON stock_movements
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_stock_movement_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The table drops its trigger, and only then can the function go.
            migrationBuilder.DropTable(
                name: "stock_movements");
            migrationBuilder.Sql("DROP FUNCTION refuse_stock_movement_change();");

            migrationBuilder.DropTable(
                name: "stock_balances");

            migrationBuilder.DropTable(
                name: "parts");
        }
    }
}
