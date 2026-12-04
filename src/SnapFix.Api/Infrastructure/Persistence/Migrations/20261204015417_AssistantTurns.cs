using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AssistantTurns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations");

            migrationBuilder.AddCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations",
                sql: "(handled_by = 'Assistant' AND handling_reason IS NULL) OR (handled_by = 'Staff' AND handling_reason IS NOT NULL AND handling_reason IN ('StaffReply', 'Handoff', 'ProposalRejected'))");

            migrationBuilder.AddColumn<int>(
                name: "handling_period",
                table: "conversations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateTable(
                name: "assistant_settings",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    enabled = table.Column<bool>(type: "boolean", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assistant_settings", x => x.tenant_id);
                    table.ForeignKey(
                        name: "fk_assistant_settings_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "assistant_turns",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    handling_period = table.Column<int>(type: "integer", nullable: false),
                    consent_sequence = table.Column<long>(type: "bigint", nullable: false),
                    settings_version = table.Column<int>(type: "integer", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    started_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    handoff_reason = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    ended_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_assistant_turns", x => new { x.tenant_id, x.message_id });
                    table.CheckConstraint("ck_assistant_turns_outcome", "(outcome IS NULL AND ended_at IS NULL AND handoff_reason IS NULL) OR (outcome IS NOT NULL AND outcome IN ('Replied', 'HandedOff', 'Discarded') AND ended_at IS NOT NULL AND (outcome = 'HandedOff') = (handoff_reason IS NOT NULL))");
                    table.ForeignKey(
                        name: "fk_assistant_turns_conversations_tenant_id_conversation_id",
                        columns: x => new { x.tenant_id, x.conversation_id },
                        principalTable: "conversations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_assistant_turns_messages_tenant_id_message_id",
                        columns: x => new { x.tenant_id, x.message_id },
                        principalTable: "messages",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_assistant_turns_tenant_id_conversation_id_sequence",
                table: "assistant_turns",
                columns: new[] { "tenant_id", "conversation_id", "sequence" },
                unique: true);

            migrationBuilder.EnableTenantRls("assistant_turns");
            migrationBuilder.EnableTenantRls("assistant_settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations");

            // Fails, and so undoes nothing, while the assistant handles a conversation that needs attention.
            migrationBuilder.AddCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations",
                sql: "(handled_by = 'Assistant' AND handling_reason IS NULL AND NOT needs_attention) OR (handled_by = 'Staff' AND handling_reason IS NOT NULL AND handling_reason IN ('StaffReply', 'Handoff', 'ProposalRejected'))");

            migrationBuilder.DropTable(
                name: "assistant_settings");

            migrationBuilder.DropTable(
                name: "assistant_turns");

            migrationBuilder.DropColumn(
                name: "handling_period",
                table: "conversations");
        }
    }
}
