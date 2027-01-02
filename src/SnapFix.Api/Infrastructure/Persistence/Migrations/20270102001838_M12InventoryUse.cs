using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <summary>
    /// Uses, returns and waivers of parts (ADR 0027). Every change is a new column, key or constraint: no row is rewritten, and the
    /// constraints are checked against the rows that exist. The undo restores the narrower checks, so it is refused while a shop has used,
    /// returned or waived anything.
    /// </summary>
    public partial class M12InventoryUse : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_link",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ux_estimate_part_demands_open",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_part_demands_released",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_part_demands_reserved",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines");

            migrationBuilder.AddColumn<Guid>(
                name: "part_movement_id",
                table: "work_order_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "consumption_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "estimate_line_id",
                table: "stock_movements",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "consumed_total",
                table: "estimate_part_demands",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<long>(
                name: "version",
                table: "estimate_part_demands",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<int>(
                name: "waived_total",
                table: "estimate_part_demands",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_stock_movements_tenant_id_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_stock_movements_tenant_id_id_part_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "id", "part_id" });

            migrationBuilder.AddUniqueConstraint(
                name: "ak_estimate_lines_tenant_id_id_estimate_id",
                table: "estimate_lines",
                columns: new[] { "tenant_id", "id", "estimate_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_order_events_tenant_id_part_movement_id",
                table: "work_order_events",
                columns: new[] { "tenant_id", "part_movement_id" });

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events",
                sql: "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged', 'EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded', 'EstimateConfirmed', 'EstimateApproved', 'EstimateDeclined', 'EstimateWithdrawn', 'ApprovalSent', 'ApprovalClosed', 'PartsUsed', 'PartsReturned', 'ShortfallWaived')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_part_movement",
                table: "work_order_events",
                sql: "(kind IN ('PartsUsed', 'PartsReturned', 'ShortfallWaived')) = (part_movement_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status AND (estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL OR estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND (to_status = 'Closed' OR (to_status = 'ReadyForCollection' AND outcome = 'NotRepaired')))) OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateConfirmed' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateWithdrawn' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateApproved' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('PartsUsed', 'PartsReturned', 'ShortfallWaived') AND version >= 2 AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_consumption_id_part_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "consumption_id", "part_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_estimate_id_work_order_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "estimate_id", "work_order_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_tenant_id_estimate_line_id_estimate_id",
                table: "stock_movements",
                columns: new[] { "tenant_id", "estimate_line_id", "estimate_id" });

            migrationBuilder.CreateIndex(
                name: "ix_stock_movements_work_order",
                table: "stock_movements",
                columns: new[] { "tenant_id", "work_order_id", "occurred_at" },
                filter: "work_order_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_actor",
                table: "stock_movements",
                sql: "kind = 'Reserve' OR actor_user_id IS NOT NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements",
                sql: "(kind = 'Receipt' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NULL) OR (kind = 'AdjustIn' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL) OR (kind IN ('AdjustOut', 'WriteOff') AND unit_cost IS NULL AND value_delta <= 0 AND reason IS NOT NULL) OR (kind IN ('Reserve', 'Release') AND unit_cost IS NULL AND value_delta = 0 AND reason IS NULL) OR (kind = 'Consume' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta <= 0 AND reason IS NULL) OR (kind = 'Return' AND unit_cost IS NOT NULL AND unit_cost >= 0 AND value_delta >= 0 AND reason IS NOT NULL) OR (kind = 'Waive' AND unit_cost IS NULL AND value_delta = 0 AND reason IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements",
                sql: "kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff', 'Reserve', 'Release', 'Waive', 'Consume', 'Return')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_stock_movements_link",
                table: "stock_movements",
                sql: "(kind IN ('Receipt', 'AdjustIn', 'AdjustOut', 'WriteOff') AND work_order_id IS NULL AND estimate_id IS NULL AND estimate_line_id IS NULL AND consumption_id IS NULL) OR (kind IN ('Reserve', 'Release', 'Waive') AND work_order_id IS NOT NULL AND estimate_id IS NOT NULL AND estimate_line_id IS NULL AND consumption_id IS NULL) OR (kind = 'Consume' AND work_order_id IS NOT NULL AND estimate_id IS NOT NULL AND estimate_line_id IS NOT NULL AND consumption_id IS NULL) OR (kind = 'Return' AND work_order_id IS NOT NULL AND estimate_id IS NOT NULL AND estimate_line_id IS NOT NULL AND consumption_id IS NOT NULL)");

            migrationBuilder.CreateIndex(
                name: "ux_estimate_part_demands_work_order_part",
                table: "estimate_part_demands",
                columns: new[] { "tenant_id", "work_order_id", "part_id" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_part_demands_released",
                table: "estimate_part_demands",
                sql: "released_at IS NULL OR (reserved_total = 0 AND waived_total = 0)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_part_demands_totals",
                table: "estimate_part_demands",
                sql: "reserved_total >= 0 AND consumed_total >= 0 AND waived_total >= 0 AND reserved_total + consumed_total + waived_total <= approved_total");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_part_demands_version",
                table: "estimate_part_demands",
                sql: "version >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines",
                sql: "(kind = 'Part') = (part_id IS NOT NULL) AND (kind = 'Part') = (part_sku IS NOT NULL) AND (part_sku IS NULL OR part_sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$')");

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movements_estimate_lines_tenant_id_estimate_line_id_e",
                table: "stock_movements",
                columns: new[] { "tenant_id", "estimate_line_id", "estimate_id" },
                principalTable: "estimate_lines",
                principalColumns: new[] { "tenant_id", "id", "estimate_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movements_estimates_tenant_id_estimate_id_work_order_",
                table: "stock_movements",
                columns: new[] { "tenant_id", "estimate_id", "work_order_id" },
                principalTable: "estimates",
                principalColumns: new[] { "tenant_id", "id", "work_order_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_stock_movements_stock_movements_tenant_id_consumption_id_pa",
                table: "stock_movements",
                columns: new[] { "tenant_id", "consumption_id", "part_id" },
                principalTable: "stock_movements",
                principalColumns: new[] { "tenant_id", "id", "part_id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_work_order_events_stock_movements_tenant_id_part_movement_id",
                table: "work_order_events",
                columns: new[] { "tenant_id", "part_movement_id" },
                principalTable: "stock_movements",
                principalColumns: new[] { "tenant_id", "id" },
                onDelete: ReferentialAction.Restrict);

            // The guard of an estimate (M9EstimatesCore) names the columns that stay as they are while its status changes, so it does not know
            // the digest's version. That is set once, with the digest, when a draft is confirmed (ADR 0027, R6).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_estimate_digest_version_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF NEW.digest_version IS DISTINCT FROM OLD.digest_version AND NOT (OLD.status = 'Draft' AND NEW.status = 'Confirmed') THEN
                    RAISE EXCEPTION 'the digest version of an estimate is set once, at its confirmation' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER estimates_digest_version_guard
                  BEFORE UPDATE OF digest_version ON estimates
                  FOR EACH ROW EXECUTE FUNCTION refuse_estimate_digest_version_change();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                DROP TRIGGER estimates_digest_version_guard ON estimates;
                DROP FUNCTION refuse_estimate_digest_version_change();
                """);

            migrationBuilder.DropForeignKey(
                name: "fk_stock_movements_estimate_lines_tenant_id_estimate_line_id_e",
                table: "stock_movements");

            migrationBuilder.DropForeignKey(
                name: "fk_stock_movements_estimates_tenant_id_estimate_id_work_order_",
                table: "stock_movements");

            migrationBuilder.DropForeignKey(
                name: "fk_stock_movements_stock_movements_tenant_id_consumption_id_pa",
                table: "stock_movements");

            migrationBuilder.DropForeignKey(
                name: "fk_work_order_events_stock_movements_tenant_id_part_movement_id",
                table: "work_order_events");

            migrationBuilder.DropIndex(
                name: "ix_work_order_events_tenant_id_part_movement_id",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_part_movement",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_stock_movements_tenant_id_id",
                table: "stock_movements");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_stock_movements_tenant_id_id_part_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_id_consumption_id_part_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_id_estimate_id_work_order_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_tenant_id_estimate_line_id_estimate_id",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ix_stock_movements_work_order",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_actor",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_cost",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_kind",
                table: "stock_movements");

            migrationBuilder.DropCheckConstraint(
                name: "ck_stock_movements_link",
                table: "stock_movements");

            migrationBuilder.DropIndex(
                name: "ux_estimate_part_demands_work_order_part",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_part_demands_released",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_part_demands_totals",
                table: "estimate_part_demands");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_part_demands_version",
                table: "estimate_part_demands");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_estimate_lines_tenant_id_id_estimate_id",
                table: "estimate_lines");

            migrationBuilder.DropCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines");

            migrationBuilder.DropColumn(
                name: "part_movement_id",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "consumption_id",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "estimate_line_id",
                table: "stock_movements");

            migrationBuilder.DropColumn(
                name: "consumed_total",
                table: "estimate_part_demands");

            migrationBuilder.DropColumn(
                name: "version",
                table: "estimate_part_demands");

            migrationBuilder.DropColumn(
                name: "waived_total",
                table: "estimate_part_demands");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events",
                sql: "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged', 'EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded', 'EstimateConfirmed', 'EstimateApproved', 'EstimateDeclined', 'EstimateWithdrawn', 'ApprovalSent', 'ApprovalClosed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status AND (estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL OR estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND (to_status = 'Closed' OR (to_status = 'ReadyForCollection' AND outcome = 'NotRepaired')))) OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateConfirmed' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateWithdrawn' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateApproved' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL)");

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
                name: "ux_estimate_part_demands_open",
                table: "estimate_part_demands",
                columns: new[] { "tenant_id", "work_order_id", "part_id" },
                unique: true,
                filter: "released_at IS NULL");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_part_demands_released",
                table: "estimate_part_demands",
                sql: "released_at IS NULL OR reserved_total = 0");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_part_demands_reserved",
                table: "estimate_part_demands",
                sql: "reserved_total >= 0 AND reserved_total <= approved_total");

            migrationBuilder.AddCheckConstraint(
                name: "ck_estimate_lines_part",
                table: "estimate_lines",
                sql: "(kind = 'Part') = (part_id IS NOT NULL AND part_sku IS NOT NULL) AND (part_sku IS NULL OR part_sku ~ '^[A-Za-z0-9][A-Za-z0-9-]{0,39}$')");
        }
    }
}
