using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M9CounterApprovals : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events");

            migrationBuilder.CreateTable(
                name: "counter_approval_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    counter_device_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    estimate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    idle_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    absolute_expires_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    closed_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_counter_approval_sessions", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_counter_approval_sessions_closed", "(closed_at IS NULL AND closed_reason IS NULL) OR (closed_at IS NOT NULL AND closed_reason IN ('Decided', 'Closed', 'Cancelled', 'Replaced', 'EstimateEnded'))");
                    table.CheckConstraint("ck_counter_approval_sessions_times", "idle_expires_at > started_at AND absolute_expires_at >= idle_expires_at");
                    table.ForeignKey(
                        name: "fk_counter_approval_sessions_asp_net_users_counter_device_user_id",
                        column: x => x.counter_device_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_counter_approval_sessions_asp_net_users_started_by_user_id",
                        column: x => x.started_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_counter_approval_sessions_estimates_tenant_id_estimate_id_w",
                        columns: x => new { x.tenant_id, x.estimate_id, x.work_order_id },
                        principalTable: "estimates",
                        principalColumns: new[] { "tenant_id", "id", "work_order_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "estimate_decisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    estimate_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    session_id = table.Column<Guid>(type: "uuid", nullable: false),
                    decision = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    submission_id = table.Column<Guid>(type: "uuid", nullable: false),
                    digest = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false),
                    counter_device_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    started_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    currency = table.Column<string>(type: "character varying(3)", maxLength: 3, nullable: false),
                    payable_max = table.Column<decimal>(type: "numeric(14,2)", precision: 14, scale: 2, nullable: false),
                    pricing_version = table.Column<int>(type: "integer", nullable: false),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_estimate_decisions", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_estimate_decisions_currency", "currency ~ '^[A-Z]{3}$'");
                    table.CheckConstraint("ck_estimate_decisions_decision", "decision IN ('Approve', 'Decline')");
                    table.CheckConstraint("ck_estimate_decisions_digest", "digest ~ '^[0-9a-f]{64}$'");
                    table.CheckConstraint("ck_estimate_decisions_payable", "payable_max >= 0 AND payable_max <= 999999999999.99");
                    table.CheckConstraint("ck_estimate_decisions_pricing_version", "pricing_version >= 1");
                    table.ForeignKey(
                        name: "fk_estimate_decisions_asp_net_users_counter_device_user_id",
                        column: x => x.counter_device_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimate_decisions_asp_net_users_started_by_user_id",
                        column: x => x.started_by_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimate_decisions_counter_approval_sessions_tenant_id_sess",
                        columns: x => new { x.tenant_id, x.session_id },
                        principalTable: "counter_approval_sessions",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_estimate_decisions_estimates_tenant_id_estimate_id_work_ord",
                        columns: x => new { x.tenant_id, x.estimate_id, x.work_order_id },
                        principalTable: "estimates",
                        principalColumns: new[] { "tenant_id", "id", "work_order_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status AND (estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL OR estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND (to_status = 'Closed' OR (to_status = 'ReadyForCollection' AND outcome = 'NotRepaired')))) OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateConfirmed' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateWithdrawn' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateApproved' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL)");

            migrationBuilder.CreateIndex(
                name: "ix_counter_approval_sessions_counter_device_user_id",
                table: "counter_approval_sessions",
                column: "counter_device_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_counter_approval_sessions_started_by_user_id",
                table: "counter_approval_sessions",
                column: "started_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_counter_approval_sessions_tenant_id_estimate_id_work_order_",
                table: "counter_approval_sessions",
                columns: new[] { "tenant_id", "estimate_id", "work_order_id" });

            migrationBuilder.CreateIndex(
                name: "ux_counter_approval_sessions_one_open_per_device",
                table: "counter_approval_sessions",
                columns: new[] { "tenant_id", "counter_device_user_id" },
                unique: true,
                filter: "closed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ux_counter_approval_sessions_one_open_per_estimate",
                table: "counter_approval_sessions",
                columns: new[] { "tenant_id", "estimate_id" },
                unique: true,
                filter: "closed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_decisions_counter_device_user_id",
                table: "estimate_decisions",
                column: "counter_device_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_decisions_started_by_user_id",
                table: "estimate_decisions",
                column: "started_by_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_estimate_decisions_tenant_id_estimate_id_work_order_id",
                table: "estimate_decisions",
                columns: new[] { "tenant_id", "estimate_id", "work_order_id" });

            migrationBuilder.CreateIndex(
                name: "ux_estimate_decisions_one_per_estimate",
                table: "estimate_decisions",
                columns: new[] { "tenant_id", "estimate_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ux_estimate_decisions_one_per_session",
                table: "estimate_decisions",
                columns: new[] { "tenant_id", "session_id" },
                unique: true);

            migrationBuilder.EnableTenantRls("counter_approval_sessions");
            migrationBuilder.EnableTenantRls("estimate_decisions");

            // A session is opened once and closed once. Its identity, times and estimate never change, and nothing deletes or truncates
            // it (ADR 0026, sections 10 and 13). A decision is never changed, deleted or truncated.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_approval_session_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP = 'DELETE' THEN
                    RAISE EXCEPTION 'counter_approval_sessions are never deleted' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF OLD.closed_at IS NOT NULL THEN
                    RAISE EXCEPTION 'a closed approval session never changes' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  IF ROW(NEW.tenant_id, NEW.id, NEW.counter_device_user_id, NEW.work_order_id, NEW.estimate_id,
                         NEW.started_by_user_id, NEW.started_at, NEW.idle_expires_at, NEW.absolute_expires_at)
                     IS DISTINCT FROM
                     ROW(OLD.tenant_id, OLD.id, OLD.counter_device_user_id, OLD.work_order_id, OLD.estimate_id,
                         OLD.started_by_user_id, OLD.started_at, OLD.idle_expires_at, OLD.absolute_expires_at) THEN
                    RAISE EXCEPTION 'an approval session''s identity and times never change' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER counter_approval_sessions_guard
                  BEFORE UPDATE OR DELETE ON counter_approval_sessions
                  FOR EACH ROW EXECUTE FUNCTION refuse_approval_session_change();
                CREATE FUNCTION refuse_approval_session_truncate() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'counter_approval_sessions are never truncated' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER counter_approval_sessions_no_truncate
                  BEFORE TRUNCATE ON counter_approval_sessions
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_approval_session_truncate();
                CREATE FUNCTION refuse_estimate_decision_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'estimate_decisions is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER estimate_decisions_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON estimate_decisions
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_estimate_decision_change();
                """);

            migrationBuilder.AddColumn<string>(
                name: "closed_reason",
                table: "work_order_events",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_closed_reason",
                table: "work_order_events",
                sql: "(kind = 'ApprovalClosed' AND closed_reason IS NOT NULL AND closed_reason IN ('Closed', 'Cancelled')) OR (kind <> 'ApprovalClosed' AND closed_reason IS NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_closed_reason",
                table: "work_order_events");

            migrationBuilder.DropColumn(
                name: "closed_reason",
                table: "work_order_events");

            migrationBuilder.DropTable(
                name: "estimate_decisions");

            migrationBuilder.DropTable(
                name: "counter_approval_sessions");

            migrationBuilder.Sql(
                """
                DROP FUNCTION refuse_estimate_decision_change();
                DROP FUNCTION refuse_approval_session_truncate();
                DROP FUNCTION refuse_approval_session_change();
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_order_events_shape",
                table: "work_order_events",
                sql: "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake' AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status AND estimate_number IS NULL AND estimate_version IS NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL) OR (kind IN ('EstimateDrafted', 'EstimateChanged', 'EstimateDiscarded') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NULL AND estimate_payable_max IS NULL AND estimate_superseded_number IS NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateConfirmed' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateWithdrawn' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind = 'EstimateApproved' AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL) OR (kind IN ('EstimateDeclined', 'ApprovalSent', 'ApprovalClosed') AND version >= 2 AND estimate_number IS NOT NULL AND estimate_version IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_payable_max IS NOT NULL AND counter_device_user_id IS NOT NULL AND estimate_superseded_number IS NULL AND from_status IS NULL AND to_status IS NULL AND technician_before IS NULL AND technician_after IS NULL AND outcome IS NULL AND note_id IS NULL)");
        }
    }
}
