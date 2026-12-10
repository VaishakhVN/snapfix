using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ClosureChanges : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "closure_changes",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    closure_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    occurred_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    before_first_date = table.Column<DateOnly>(type: "date", nullable: true),
                    before_last_date = table.Column<DateOnly>(type: "date", nullable: true),
                    before_start_minute = table.Column<int>(type: "integer", nullable: true),
                    before_end_minute = table.Column<int>(type: "integer", nullable: true),
                    before_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true),
                    after_first_date = table.Column<DateOnly>(type: "date", nullable: true),
                    after_last_date = table.Column<DateOnly>(type: "date", nullable: true),
                    after_start_minute = table.Column<int>(type: "integer", nullable: true),
                    after_end_minute = table.Column<int>(type: "integer", nullable: true),
                    after_reason = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_closure_changes", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_closure_changes_action", "action IN ('Created', 'Updated', 'Deleted')");
                    table.CheckConstraint("ck_closure_changes_values", "(action = 'Created' AND before_first_date IS NULL AND after_first_date IS NOT NULL) OR (action = 'Updated' AND before_first_date IS NOT NULL AND after_first_date IS NOT NULL) OR (action = 'Deleted' AND before_first_date IS NOT NULL AND after_first_date IS NULL)");
                    table.ForeignKey(
                        name: "fk_closure_changes_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_closure_changes_tenant_id_closure_id_occurred_at",
                table: "closure_changes",
                columns: new[] { "tenant_id", "closure_id", "occurred_at" });

            // The audit of closure changes (ADR 0006, decision 10) is append-only, as consent_events is.
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_closure_change_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'closure_changes is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER closure_changes_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON closure_changes
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_closure_change_change();
                """);

            migrationBuilder.EnableTenantRls("closure_changes");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "closure_changes");

            migrationBuilder.Sql("DROP FUNCTION refuse_closure_change_change();");
        }
    }
}
