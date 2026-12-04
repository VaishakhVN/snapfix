using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class CounterChannel : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_channel",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_intake_revisions_author",
                table: "intake_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contacts_address",
                table: "customer_contacts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contacts_channel",
                table: "customer_contacts");

            migrationBuilder.CreateTable(
                name: "counter_deliveries",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_counter_deliveries", x => new { x.tenant_id, x.message_id });
                    table.ForeignKey(
                        name: "fk_counter_deliveries_messages_tenant_id_message_id",
                        columns: x => new { x.tenant_id, x.message_id },
                        principalTable: "messages",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "counter_sessions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    device_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reference = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    opened_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    last_activity_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    closed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    close_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: true),
                    intake_completed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    handoff_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    submission_id = table.Column<Guid>(type: "uuid", nullable: true),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: true),
                    submitted_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_counter_sessions", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_counter_sessions_closed", "(closed_at IS NULL AND close_reason IS NULL) OR (closed_at IS NOT NULL AND close_reason IN ('Closed', 'Replaced'))");
                    table.CheckConstraint("ck_counter_sessions_handoff", "handoff_reason IS NULL OR handoff_reason IN ('UrgentHazard', 'BatteryHazard', 'LiquidHazard', 'UncheckedHazard')");
                    table.CheckConstraint("ck_counter_sessions_intake", "(intake_completed_at IS NULL AND conversation_id IS NULL AND handoff_reason IS NULL) OR (intake_completed_at IS NOT NULL AND conversation_id IS NOT NULL)");
                    table.CheckConstraint("ck_counter_sessions_reference", "reference ~ '^K-[0-9A-Z]{8}$'");
                    table.CheckConstraint("ck_counter_sessions_submission", "(submission_id IS NULL AND proposal_id IS NULL AND submitted_at IS NULL) OR (submission_id IS NOT NULL AND proposal_id IS NOT NULL AND submitted_at IS NOT NULL AND intake_completed_at IS NOT NULL AND handoff_reason IS NULL)");
                    table.ForeignKey(
                        name: "fk_counter_sessions_asp_net_users_device_user_id",
                        column: x => x.device_user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_counter_sessions_conversations_tenant_id_conversation_id",
                        columns: x => new { x.tenant_id, x.conversation_id },
                        principalTable: "conversations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_counter_sessions_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_channel",
                table: "messages",
                sql: "channel IN ('Simulated', 'Counter')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_intake_revisions_author",
                table: "intake_revisions",
                sql: "(author = 'Assistant' AND staff_user_id IS NULL AND value IS NOT NULL) OR (author = 'Staff' AND staff_user_id IS NOT NULL) OR (author = 'Customer' AND staff_user_id IS NULL AND value IS NOT NULL AND field IN ('Device', 'Symptoms'))");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contacts_address",
                table: "customer_contacts",
                sql: "(channel <> 'Simulated' OR address ~ '^\\+[1-9][0-9]{1,14}$') AND (channel <> 'Counter' OR address ~ '^K-[0-9A-Z]{8}$')");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contacts_channel",
                table: "customer_contacts",
                sql: "channel IN ('Simulated', 'Counter')");

            migrationBuilder.CreateIndex(
                name: "ix_counter_sessions_device_user_id",
                table: "counter_sessions",
                column: "device_user_id");

            migrationBuilder.CreateIndex(
                name: "ix_counter_sessions_tenant_id_conversation_id",
                table: "counter_sessions",
                columns: new[] { "tenant_id", "conversation_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_counter_sessions_tenant_id_device_user_id",
                table: "counter_sessions",
                columns: new[] { "tenant_id", "device_user_id" },
                unique: true,
                filter: "closed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_counter_sessions_tenant_id_reference",
                table: "counter_sessions",
                columns: new[] { "tenant_id", "reference" },
                unique: true);

            migrationBuilder.EnableTenantRls("counter_sessions");
            migrationBuilder.EnableTenantRls("counter_deliveries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "counter_deliveries");

            migrationBuilder.DropTable(
                name: "counter_sessions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_channel",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_intake_revisions_author",
                table: "intake_revisions");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contacts_address",
                table: "customer_contacts");

            migrationBuilder.DropCheckConstraint(
                name: "ck_customer_contacts_channel",
                table: "customer_contacts");

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_channel",
                table: "messages",
                sql: "channel = 'Simulated'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_intake_revisions_author",
                table: "intake_revisions",
                sql: "(author = 'Assistant' AND staff_user_id IS NULL AND value IS NOT NULL) OR (author = 'Staff' AND staff_user_id IS NOT NULL)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contacts_address",
                table: "customer_contacts",
                sql: "address ~ '^\\+[1-9][0-9]{1,14}$'");

            migrationBuilder.AddCheckConstraint(
                name: "ck_customer_contacts_channel",
                table: "customer_contacts",
                sql: "channel = 'Simulated'");
        }
    }
}
