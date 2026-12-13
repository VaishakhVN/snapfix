using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrderLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_status",
                table: "work_orders");

            // Every existing work order is version 1 at Intake, as the check-in made it (ADR 0025). The defaults are only for
            // the rows that exist now, so they are dropped again: the application sets the values.
            migrationBuilder.AddColumn<long>(
                name: "version",
                table: "work_orders",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);
            migrationBuilder.Sql("ALTER TABLE work_orders ALTER COLUMN version DROP DEFAULT;");

            migrationBuilder.AddColumn<long>(
                name: "status_version",
                table: "work_orders",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);
            migrationBuilder.Sql("ALTER TABLE work_orders ALTER COLUMN status_version DROP DEFAULT;");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_changed_at",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "technician_user_id",
                table: "work_orders",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "outcome",
                table: "work_orders",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "collected_by_name",
                table: "work_orders",
                type: "character varying(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "collected_at",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "work_order_events",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(30)", maxLength: 30, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    from_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    to_status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    technician_before = table.Column<Guid>(type: "uuid", nullable: true),
                    technician_after = table.Column<Guid>(type: "uuid", nullable: true),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    note_id = table.Column<Guid>(type: "uuid", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_order_events", x => new { x.tenant_id, x.work_order_id, x.version });
                    table.CheckConstraint("ck_work_order_events_kind", "kind IN ('CheckedIn', 'TechnicianAssigned', 'NoteAdded', 'StatusChanged')");
                    table.CheckConstraint("ck_work_order_events_outcome", "outcome IS NULL OR outcome IN ('Repaired', 'NotRepaired')");
                    table.CheckConstraint("ck_work_order_events_shape", "(kind = 'CheckedIn' AND version = 1 AND from_status IS NULL AND to_status = 'Intake') OR (kind = 'TechnicianAssigned' AND version >= 2 AND technician_before IS DISTINCT FROM technician_after) OR (kind = 'NoteAdded' AND version >= 2 AND note_id IS NOT NULL) OR (kind = 'StatusChanged' AND version >= 2 AND from_status IS NOT NULL AND to_status IS NOT NULL AND from_status <> to_status)");
                    table.CheckConstraint("ck_work_order_events_statuses", "(from_status IS NULL OR from_status IN ('Intake', 'Diagnosing', 'InRepair', 'ReadyForCollection', 'Collected', 'Closed')) AND (to_status IS NULL OR to_status IN ('Intake', 'Diagnosing', 'InRepair', 'ReadyForCollection', 'Collected', 'Closed'))");
                    table.ForeignKey(
                        name: "fk_work_order_events_asp_net_users_actor_user_id",
                        column: x => x.actor_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_order_events_work_orders_tenant_id_work_order_id",
                        columns: x => new { x.tenant_id, x.work_order_id },
                        principalTable: "work_orders",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_order_notes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<long>(type: "bigint", nullable: false),
                    kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    body = table.Column<string>(type: "character varying(2000)", maxLength: 2000, nullable: false),
                    author_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_order_notes", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_work_order_notes_body", "char_length(body) BETWEEN 1 AND 2000");
                    table.CheckConstraint("ck_work_order_notes_kind", "kind IN ('Diagnosis', 'Repair', 'General')");
                    table.CheckConstraint("ck_work_order_notes_version", "version >= 2");
                    table.ForeignKey(
                        name: "fk_work_order_notes_asp_net_users_author_user_id",
                        column: x => x.author_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_order_notes_work_orders_tenant_id_work_order_id",
                        columns: x => new { x.tenant_id, x.work_order_id },
                        principalTable: "work_orders",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_technician_user_id",
                table: "work_orders",
                column: "technician_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_status_checked_in_at_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "status", "checked_in_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_technician_user_id_checked_in_at_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "technician_user_id", "checked_in_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_order_events_actor_user_id",
                table: "work_order_events",
                column: "actor_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_order_notes_author_user_id",
                table: "work_order_notes",
                column: "author_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_work_order_notes_tenant_id_work_order_id_version",
                table: "work_order_notes",
                columns: new[] { "tenant_id", "work_order_id", "version" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_work_orders_asp_net_users_technician_user_id",
                table: "work_orders",
                column: "technician_user_id",
                principalTable: "users",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Existing rows are backfilled one shop at a time. Under FORCE row-level security, a statement without a shop set
            // reads and writes nothing, and fails silently. So the shop is set for each one, transaction-locally, as the app does.
            migrationBuilder.Sql(
                """
                DO $$
                DECLARE
                  shop RECORD;
                BEGIN
                  FOR shop IN SELECT id FROM tenants LOOP
                    PERFORM set_config('app.tenant_id', shop.id::text, true);

                    UPDATE work_orders SET last_changed_at = checked_in_at;

                    INSERT INTO work_order_events (tenant_id, work_order_id, version, kind, actor_user_id, occurred_at, to_status)
                    SELECT tenant_id, id, 1, 'CheckedIn', checked_in_by_user_id, checked_in_at, 'Intake'
                    FROM work_orders;
                  END LOOP;
                  PERFORM set_config('app.tenant_id', '', true);
                END $$;
                """);

            migrationBuilder.AlterColumn<DateTimeOffset>(
                name: "last_changed_at",
                table: "work_orders",
                type: "timestamp with time zone",
                nullable: false,
                oldClrType: typeof(DateTimeOffset),
                oldType: "timestamp with time zone",
                oldNullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_status",
                table: "work_orders",
                sql: "status IN ('Intake', 'Diagnosing', 'InRepair', 'ReadyForCollection', 'Collected', 'Closed')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_versions",
                table: "work_orders",
                sql: "version >= 1 AND status_version >= 1 AND status_version <= version");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_outcome",
                table: "work_orders",
                sql: "outcome IS NULL OR outcome IN ('Repaired', 'NotRepaired')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_outcome_finished",
                table: "work_orders",
                sql: "(status IN ('ReadyForCollection', 'Collected', 'Closed')) = (outcome IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_collected",
                table: "work_orders",
                sql: "(status IN ('Collected', 'Closed')) = (collected_by_name IS NOT NULL AND collected_at IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_collector_name",
                table: "work_orders",
                sql: "collected_by_name IS NULL OR char_length(collected_by_name) BETWEEN 1 AND 100");

            // Both are append-only, as consent_events and closure_changes are (ADR 0025, decision 8).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_work_order_event_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'work_order_events is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER work_order_events_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON work_order_events
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_work_order_event_change();

                CREATE FUNCTION refuse_work_order_note_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'work_order_notes is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER work_order_notes_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON work_order_notes
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_work_order_note_change();
                """);

            migrationBuilder.EnableTenantRls("work_order_events");
            migrationBuilder.EnableTenantRls("work_order_notes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The tables go first: their append-only triggers use these functions, and PostgreSQL refuses to drop a
            // function that a trigger still depends on.
            migrationBuilder.DropTable(
                name: "work_order_notes");

            migrationBuilder.DropTable(
                name: "work_order_events");

            migrationBuilder.Sql("DROP FUNCTION refuse_work_order_note_change();");
            migrationBuilder.Sql("DROP FUNCTION refuse_work_order_event_change();");

            migrationBuilder.DropForeignKey(
                name: "fk_work_orders_asp_net_users_technician_user_id",
                table: "work_orders");

            migrationBuilder.DropIndex(
                name: "ix_work_orders_tenant_id_technician_user_id_checked_in_at_id",
                table: "work_orders");

            migrationBuilder.DropIndex(
                name: "ix_work_orders_tenant_id_status_checked_in_at_id",
                table: "work_orders");

            migrationBuilder.DropIndex(
                name: "ix_work_orders_technician_user_id",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_collector_name",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_collected",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_outcome_finished",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_outcome",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_versions",
                table: "work_orders");

            migrationBuilder.DropCheckConstraint(
                name: "ck_work_orders_status",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "collected_at",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "collected_by_name",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "outcome",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "technician_user_id",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "last_changed_at",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "status_version",
                table: "work_orders");

            migrationBuilder.DropColumn(
                name: "version",
                table: "work_orders");

            // Refused while any work order has moved past Intake: a rollback keeps no history it cannot represent.
            migrationBuilder.AddCheckConstraint(
                name: "ck_work_orders_status",
                table: "work_orders",
                sql: "status IN ('Intake')");
        }
    }
}
