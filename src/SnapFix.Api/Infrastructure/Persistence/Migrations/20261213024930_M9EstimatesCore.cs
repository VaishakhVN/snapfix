using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M9EstimatesCore : Migration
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

            migrationBuilder.AddColumn<Guid>(
                name: "counter_device_user_id",
                table: "work_order_events",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "estimate_currency",
                table: "work_order_events",
                type: "character(3)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "estimate_number",
                table: "work_order_events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "estimate_payable_max",
                table: "work_order_events",
                type: "numeric(14,2)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "estimate_superseded_number",
                table: "work_order_events",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "estimate_version",
                table: "work_order_events",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "estimates",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    charge_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    no_charge_reason = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    no_charge_note = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    currency = table.Column<string>(type: "character(3)", nullable: true),
                    pricing_version = table.Column<int>(type: "integer", nullable: true),
                    tax_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    tax_rate_basis_points = table.Column<int>(type: "integer", nullable: true),
                    tax_label = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    subtotal_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    subtotal_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    tax_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    tax_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    payable_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    payable_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    valid_until = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    digest = table.Column<string>(type: "character(64)", nullable: true),
                    created_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    superseded_by_estimate_id = table.Column<Guid>(type: "uuid", nullable: true),
                    withdrawn_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_estimates", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_estimates_tenant_id_id_work_order_id", x => new { x.tenant_id, x.id, x.work_order_id });
                    table.CheckConstraint("ck_estimates_amount_caps", "(subtotal_max IS NULL OR subtotal_max <= 999999999999.99) AND (tax_max IS NULL OR tax_max <= 999999999999.99) AND (payable_max IS NULL OR payable_max <= 999999999999.99)");
                    table.CheckConstraint("ck_estimates_charge", "charge_mode IN ('Charge', 'NoCharge') AND (no_charge_reason IS NULL OR no_charge_reason IN ('Warranty', 'Goodwill', 'Other'))");
                    table.CheckConstraint("ck_estimates_charge_reason", "(charge_mode = 'Charge') = (no_charge_reason IS NULL)");
                    table.CheckConstraint("ck_estimates_charge_total", "status IN ('Draft', 'Discarded') OR (charge_mode = 'Charge') = (payable_max > 0)");
                    table.CheckConstraint("ck_estimates_confirmed_has_terms", "status IN ('Draft', 'Discarded') OR (currency IS NOT NULL AND pricing_version IS NOT NULL AND tax_mode IS NOT NULL AND tax_rate_basis_points IS NOT NULL AND tax_label IS NOT NULL AND subtotal_min IS NOT NULL AND subtotal_max IS NOT NULL AND tax_min IS NOT NULL AND tax_max IS NOT NULL AND payable_min IS NOT NULL AND payable_max IS NOT NULL AND valid_until IS NOT NULL AND digest IS NOT NULL AND confirmed_by_user_id IS NOT NULL AND confirmed_at IS NOT NULL)");
                    table.CheckConstraint("ck_estimates_currency", "currency IS NULL OR currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_estimates_digest", "digest IS NULL OR digest ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_estimates_draft_has_no_terms", "status NOT IN ('Draft', 'Discarded') OR (currency IS NULL AND pricing_version IS NULL AND tax_mode IS NULL AND tax_rate_basis_points IS NULL AND tax_label IS NULL AND subtotal_min IS NULL AND subtotal_max IS NULL AND tax_min IS NULL AND tax_max IS NULL AND payable_min IS NULL AND payable_max IS NULL AND valid_until IS NULL AND digest IS NULL AND confirmed_by_user_id IS NULL AND confirmed_at IS NULL)");
                    table.CheckConstraint("ck_estimates_ended", "(ended_at IS NULL) = (status IN ('Draft', 'Confirmed', 'Approved'))");
                    table.CheckConstraint("ck_estimates_no_charge_note", "(no_charge_reason IS NOT DISTINCT FROM 'Other') = (no_charge_note IS NOT NULL) AND (no_charge_note IS NULL OR char_length(no_charge_note) BETWEEN 1 AND 200)");
                    table.CheckConstraint("ck_estimates_numbers", "number >= 1 AND version >= 1");
                    table.CheckConstraint("ck_estimates_pricing_terms", "(tax_mode IS NULL OR tax_mode IN ('Exclusive', 'Inclusive', 'None')) AND (tax_rate_basis_points IS NULL OR tax_rate_basis_points BETWEEN 0 AND 10000) AND (tax_label IS NULL OR char_length(tax_label) BETWEEN 1 AND 20) AND (tax_mode IS NULL OR tax_mode <> 'None' OR tax_rate_basis_points = 0) AND (pricing_version IS NULL OR pricing_version >= 1)");
                    table.CheckConstraint("ck_estimates_status", "status IN ('Draft', 'Confirmed', 'Approved', 'Declined', 'Superseded', 'Withdrawn', 'Discarded', 'Completed')");
                    table.CheckConstraint("ck_estimates_superseded", "(status = 'Superseded') = (superseded_by_estimate_id IS NOT NULL)");
                    table.CheckConstraint("ck_estimates_totals", "(subtotal_min IS NULL OR (subtotal_min >= 0 AND subtotal_min <= subtotal_max)) AND (tax_min IS NULL OR (tax_min >= 0 AND tax_min <= tax_max)) AND (payable_min IS NULL OR (payable_min >= 0 AND payable_min <= payable_max))");
                    table.CheckConstraint("ck_estimates_validity", "valid_until IS NULL OR confirmed_at IS NULL OR valid_until > confirmed_at");
                    table.CheckConstraint("ck_estimates_withdrawn", "(status = 'Withdrawn') = (withdrawn_reason IS NOT NULL) AND (withdrawn_reason IS NULL OR char_length(withdrawn_reason) BETWEEN 1 AND 200)");
                    table.ForeignKey(
                        name: "fk_estimates_asp_net_users_confirmed_by_user_id",
                        column: x => x.confirmed_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimates_asp_net_users_created_by_user_id",
                        column: x => x.created_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimates_estimates_tenant_id_superseded_by_estimate_id",
                        columns: x => new { x.tenant_id, x.superseded_by_estimate_id },
                        principalTable: "estimates",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimates_work_orders_tenant_id_work_order_id",
                        columns: x => new { x.tenant_id, x.work_order_id },
                        principalTable: "work_orders",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "shop_pricing_terms",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    tax_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    tax_rate_basis_points = table.Column<int>(type: "integer", nullable: false),
                    tax_label = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    pricing_version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shop_pricing_terms", x => x.tenant_id);
                    table.CheckConstraint("ck_shop_pricing_terms_label", "char_length(tax_label) BETWEEN 1 AND 20");
                    table.CheckConstraint("ck_shop_pricing_terms_mode", "tax_mode IN ('Exclusive', 'Inclusive', 'None')");
                    table.CheckConstraint("ck_shop_pricing_terms_none", "tax_mode <> 'None' OR tax_rate_basis_points = 0");
                    table.CheckConstraint("ck_shop_pricing_terms_rate", "tax_rate_basis_points BETWEEN 0 AND 10000");
                    table.CheckConstraint("ck_shop_pricing_terms_version", "pricing_version >= 1");
                });

            migrationBuilder.CreateTable(
                name: "shop_pricing_terms_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    pricing_version = table.Column<int>(type: "integer", nullable: false),
                    before_tax_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: true),
                    before_tax_rate_basis_points = table.Column<int>(type: "integer", nullable: true),
                    before_tax_label = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    after_tax_mode = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    after_tax_rate_basis_points = table.Column<int>(type: "integer", nullable: false),
                    after_tax_label = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shop_pricing_terms_changes", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_shop_pricing_terms_changes_action", "action IN ('Created', 'Updated')");
                    table.CheckConstraint("ck_shop_pricing_terms_changes_after", "after_tax_mode IN ('Exclusive', 'Inclusive', 'None') AND after_tax_rate_basis_points BETWEEN 0 AND 10000 AND char_length(after_tax_label) BETWEEN 1 AND 20");
                    table.CheckConstraint("ck_shop_pricing_terms_changes_before", "(action = 'Created') = (before_tax_mode IS NULL AND before_tax_rate_basis_points IS NULL AND before_tax_label IS NULL) AND (before_tax_rate_basis_points IS NULL OR before_tax_rate_basis_points BETWEEN 0 AND 10000) AND (before_tax_label IS NULL OR char_length(before_tax_label) BETWEEN 1 AND 20)");
                    table.CheckConstraint("ck_shop_pricing_terms_changes_version", "pricing_version >= 1");
                    table.ForeignKey(
                        name: "fk_shop_pricing_terms_changes_asp_net_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "estimate_lines",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    estimate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    kind = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    description = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: true),
                    quantity = table.Column<int>(type: "integer", nullable: false),
                    unit_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    unit_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    line_min = table.Column<decimal>(type: "numeric(14,2)", nullable: true),
                    line_max = table.Column<decimal>(type: "numeric(14,2)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_estimate_lines", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_estimate_lines_amounts", "(unit_min IS NULL) = (unit_max IS NULL) AND (unit_min IS NULL OR (unit_min >= 0 AND unit_min <= unit_max AND unit_max <= 999999999999.99))");
                    table.CheckConstraint("ck_estimate_lines_description", "char_length(description) BETWEEN 1 AND 200");
                    table.CheckConstraint("ck_estimate_lines_kind", "kind IN ('Labour', 'Other')");
                    table.CheckConstraint("ck_estimate_lines_position", "position BETWEEN 1 AND 50");
                    table.CheckConstraint("ck_estimate_lines_quantity", "quantity BETWEEN 1 AND 99");
                    table.CheckConstraint("ck_estimate_lines_service", "(kind = 'Labour') = (service_id IS NOT NULL)");
                    table.CheckConstraint("ck_estimate_lines_totals", "(line_min IS NULL) = (unit_min IS NULL) AND (line_max IS NULL) = (unit_max IS NULL) AND (line_min IS NULL OR (line_min = quantity * unit_min AND line_max = quantity * unit_max AND line_max <= 999999999999.99))");
                    table.ForeignKey(
                        name: "fk_estimate_lines_estimates_tenant_id_estimate_id",
                        columns: x => new { x.tenant_id, x.estimate_id },
                        principalTable: "estimates",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimate_lines_services_tenant_id_service_id",
                        columns: x => new { x.tenant_id, x.service_id },
                        principalTable: "services",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_order_events_counter_device_user_id",
                table: "work_order_events",
                column: "counter_device_user_id");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_estimate_currency",
                table: "work_order_events",
                sql: "estimate_currency IS NULL OR estimate_currency ~ '^[A-Z]{3}$'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_estimate_number",
                table: "work_order_events",
                sql: "estimate_number IS NULL OR estimate_number >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_estimate_payable",
                table: "work_order_events",
                sql: "estimate_payable_max IS NULL OR (estimate_payable_max >= 0 AND estimate_payable_max <= 999999999999.99)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_estimate_version",
                table: "work_order_events",
                sql: "estimate_version IS NULL OR estimate_version >= 1");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events",
                sql: "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged', 'EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded', 'EstimateConfirmed', 'EstimateApproved', 'EstimateDeclined', 'EstimateWithdrawn', 'ApprovalSent', 'ApprovalClosed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateConfirmed' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateWithdrawn' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateApproved' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_superseded",
                table: "work_order_events",
                sql: "estimate_superseded_number IS NULL OR estimate_superseded_number >= 1");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_lines_tenant_id_estimate_id_position",
                table: "estimate_lines",
                columns: new[] { "tenant_id", "estimate_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_estimate_lines_tenant_id_service_id",
                table: "estimate_lines",
                columns: new[] { "tenant_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "ix_estimates_confirmed_by_user_id",
                table: "estimates",
                column: "confirmed_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_estimates_created_by_user_id",
                table: "estimates",
                column: "created_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_estimates_tenant_id_superseded_by_estimate_id",
                table: "estimates",
                columns: new[] { "tenant_id", "superseded_by_estimate_id" });

            migrationBuilder.CreateIndex(
                name: "ux_estimates_one_approved",
                table: "estimates",
                columns: new[] { "tenant_id", "work_order_id" },
                unique: true,
                filter: "status = 'Approved'");

            // EF Core keeps one index per column list, so the Draft and Confirmed indexes (ADR 0026, section 6) are created in SQL,
            // on the same columns and with their filters.
            migrationBuilder.Sql(
                """
                CREATE UNIQUE INDEX ux_estimates_one_draft ON estimates (tenant_id, work_order_id) WHERE status = 'Draft';
                CREATE UNIQUE INDEX ux_estimates_one_confirmed ON estimates (tenant_id, work_order_id) WHERE status = 'Confirmed';
                """);

            migrationBuilder.CreateIndex(
                name: "ux_estimates_work_order_number",
                table: "estimates",
                columns: new[] { "tenant_id", "work_order_id", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_shop_pricing_terms_changes_actor_user_id",
                table: "shop_pricing_terms_changes",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_shop_pricing_terms_changes_tenant_id_occurred_at",
                table: "shop_pricing_terms_changes",
                columns: new[] { "tenant_id", "occurred_at" });

            migrationBuilder.AddForeignKey(
                name: "fk_work_order_events_asp_net_users_counter_device_user_id",
                table: "work_order_events",
                column: "counter_device_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // An estimate's header changes only along ADR 0026, section 6. The database refuses every other change (section 13).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_estimate_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'estimates are never deleted' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF TG_OP = 'INSERT' THEN
                    IF NEW.status <> 'Draft' OR NEW.version <> 1 THEN
                      RAISE EXCEPTION 'an estimate begins as a draft at version 1' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                  END IF;
                  IF NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.id IS DISTINCT FROM OLD.id
                     OR NEW.work_order_id IS DISTINCT FROM OLD.work_order_id OR NEW.number IS DISTINCT FROM OLD.number
                     OR NEW.created_by_user_id IS DISTINCT FROM OLD.created_by_user_id OR NEW.created_at IS DISTINCT FROM OLD.created_at THEN
                    RAISE EXCEPTION 'an estimate''s identity never changes' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF NEW.status IS DISTINCT FROM OLD.status THEN
                    IF (OLD.status, NEW.status) NOT IN (
                      ('Draft', 'Confirmed'), ('Draft', 'Discarded'),
                      ('Confirmed', 'Approved'), ('Confirmed', 'Declined'), ('Confirmed', 'Withdrawn'), ('Confirmed', 'Superseded'),
                      ('Approved', 'Superseded'), ('Approved', 'Withdrawn'), ('Approved', 'Completed')) THEN
                      RAISE EXCEPTION 'an estimate cannot move from % to %', OLD.status, NEW.status USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF (OLD.status, NEW.status) = ('Draft', 'Confirmed') THEN
                      -- Confirmation fixes the version and the charge. The terms, the totals and the digest are set once, here.
                      IF (NEW.version, NEW.charge_mode, NEW.no_charge_reason, NEW.no_charge_note)
                         IS DISTINCT FROM (OLD.version, OLD.charge_mode, OLD.no_charge_reason, OLD.no_charge_note) THEN
                        RAISE EXCEPTION 'confirmation keeps the version and the charge' USING ERRCODE = 'insufficient_privilege';
                      END IF;
                      RETURN NEW;
                    END IF;
                    -- Every other change of status changes only its end fields.
                    IF (NEW.version, NEW.charge_mode, NEW.no_charge_reason, NEW.no_charge_note, NEW.currency, NEW.pricing_version,
                        NEW.tax_mode, NEW.tax_rate_basis_points, NEW.tax_label, NEW.valid_until, NEW.digest,
                        NEW.subtotal_min, NEW.subtotal_max, NEW.tax_min, NEW.tax_max, NEW.payable_min, NEW.payable_max,
                        NEW.confirmed_by_user_id, NEW.confirmed_at)
                       IS DISTINCT FROM (OLD.version, OLD.charge_mode, OLD.no_charge_reason, OLD.no_charge_note, OLD.currency,
                        OLD.pricing_version, OLD.tax_mode, OLD.tax_rate_basis_points, OLD.tax_label, OLD.valid_until, OLD.digest,
                        OLD.subtotal_min, OLD.subtotal_max, OLD.tax_min, OLD.tax_max, OLD.payable_min, OLD.payable_max,
                        OLD.confirmed_by_user_id, OLD.confirmed_at) THEN
                      RAISE EXCEPTION 'an estimate that has left Draft keeps its terms, lines and version'
                        USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.withdrawn_reason IS DISTINCT FROM OLD.withdrawn_reason AND NEW.status <> 'Withdrawn' THEN
                      RAISE EXCEPTION 'only a withdrawal gives a reason' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF NEW.superseded_by_estimate_id IS DISTINCT FROM OLD.superseded_by_estimate_id AND NEW.status <> 'Superseded' THEN
                      RAISE EXCEPTION 'only a supersession names its replacement' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                  END IF;
                  IF OLD.status = 'Draft' THEN
                    -- A draft edit adds one to the version and changes only its charge. Its lines are a separate table.
                    IF NEW.version IS DISTINCT FROM OLD.version + 1 THEN
                      RAISE EXCEPTION 'each draft edit adds one to the version' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    IF (NEW.currency, NEW.pricing_version, NEW.tax_mode, NEW.tax_rate_basis_points, NEW.tax_label, NEW.valid_until,
                        NEW.digest, NEW.subtotal_min, NEW.subtotal_max, NEW.tax_min, NEW.tax_max, NEW.payable_min, NEW.payable_max,
                        NEW.confirmed_by_user_id, NEW.confirmed_at, NEW.ended_at, NEW.withdrawn_reason, NEW.superseded_by_estimate_id)
                       IS DISTINCT FROM (OLD.currency, OLD.pricing_version, OLD.tax_mode, OLD.tax_rate_basis_points, OLD.tax_label,
                        OLD.valid_until, OLD.digest, OLD.subtotal_min, OLD.subtotal_max, OLD.tax_min, OLD.tax_max, OLD.payable_min,
                        OLD.payable_max, OLD.confirmed_by_user_id, OLD.confirmed_at, OLD.ended_at, OLD.withdrawn_reason,
                        OLD.superseded_by_estimate_id) THEN
                      RAISE EXCEPTION 'a draft edit changes only its charge' USING ERRCODE = 'insufficient_privilege';
                    END IF;
                    RETURN NEW;
                  END IF;
                  -- An estimate that has left Draft does not change while its status stays the same.
                  IF NEW IS DISTINCT FROM OLD THEN
                    RAISE EXCEPTION 'an estimate that has left Draft never changes' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER estimates_guard
                  BEFORE INSERT OR UPDATE OR DELETE ON estimates
                  FOR EACH ROW EXECUTE FUNCTION refuse_estimate_change();
                """);

            // An estimate's lines are written only while its estimate is a draft, and never move to another estimate (section 13).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_estimate_line_change() RETURNS trigger LANGUAGE plpgsql AS $$
                DECLARE
                  owner_tenant uuid;
                  owner_estimate uuid;
                  parent_status text;
                BEGIN
                  IF TG_OP = 'UPDATE' AND (NEW.tenant_id IS DISTINCT FROM OLD.tenant_id OR NEW.estimate_id IS DISTINCT FROM OLD.estimate_id) THEN
                    RAISE EXCEPTION 'an estimate line never moves to another estimate' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF TG_OP = 'DELETE' THEN
                    owner_tenant := OLD.tenant_id;
                    owner_estimate := OLD.estimate_id;
                  ELSE
                    owner_tenant := NEW.tenant_id;
                    owner_estimate := NEW.estimate_id;
                  END IF;
                  SELECT e.status INTO parent_status FROM estimates e
                    WHERE e.tenant_id = owner_tenant AND e.id = owner_estimate;
                  IF parent_status IS DISTINCT FROM 'Draft' THEN
                    RAISE EXCEPTION 'an estimate''s lines change only while it is a draft' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF TG_OP = 'DELETE' THEN
                    RETURN OLD;
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER estimate_lines_guard
                  BEFORE INSERT OR UPDATE OR DELETE ON estimate_lines
                  FOR EACH ROW EXECUTE FUNCTION refuse_estimate_line_change();
                """);

            // The pricing terms' change record is append-only, as the closure record is (ADR 0026, section 4).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_shop_pricing_terms_change_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'shop_pricing_terms_changes is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER shop_pricing_terms_changes_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON shop_pricing_terms_changes
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_shop_pricing_terms_change_change();
                """);

            migrationBuilder.EnableTenantRls("shop_pricing_terms");
            migrationBuilder.EnableTenantRls("shop_pricing_terms_changes");
            migrationBuilder.EnableTenantRls("estimates");
            migrationBuilder.EnableTenantRls("estimate_lines");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_work_order_events_asp_net_users_counter_device_user_id",
                table: "work_order_events");

            migrationBuilder.DropTable(
                name: "estimate_lines");

            migrationBuilder.DropTable(
                name: "shop_pricing_terms");

            migrationBuilder.DropTable(
                name: "shop_pricing_terms_changes");

            migrationBuilder.Sql("DROP INDEX ux_estimates_one_draft; DROP INDEX ux_estimates_one_confirmed;");

            migrationBuilder.DropTable(
                name: "estimates");

            migrationBuilder.DropIndex(
                name: "ix_work_order_events_counter_device_user_id",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_estimate_currency",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_estimate_number",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_estimate_payable",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_estimate_version",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_superseded",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "counter_device_user_id",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "estimate_currency",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "estimate_number",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "estimate_payable_max",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "estimate_superseded_number",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "estimate_version",
                table: "work_order_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_kind",
                table: "work_order_events",
                sql: "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged')");

            // The tables above are dropped first, and that drops their triggers. Only then can the functions go.
            migrationBuilder.Sql("DROP FUNCTION refuse_estimate_line_change();");
            migrationBuilder.Sql("DROP FUNCTION refuse_estimate_change();");
            migrationBuilder.Sql("DROP FUNCTION refuse_shop_pricing_terms_change_change();");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake') OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status)");
        }
    }
}
