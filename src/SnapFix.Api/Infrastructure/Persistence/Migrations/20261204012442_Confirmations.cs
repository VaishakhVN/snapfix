using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Confirmations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_direction",
                table: "messages");

            migrationBuilder.AddColumn<Guid>(
                name: "appointment_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "delivery_attempted_at",
                table: "messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "origin",
                table: "messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "withdrawn_at",
                table: "messages",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "handled_by",
                table: "conversations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Assistant");

            migrationBuilder.AddColumn<string>(
                name: "handling_reason",
                table: "conversations",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "needs_attention",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<bool>(
                name: "no_message",
                table: "appointments",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddUniqueConstraint(
                name: "ak_appointment_tenant_id_id_conversation_id",
                table: "appointments",
                columns: new[] { "tenant_id", "id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_messages_tenant_id_appointment_id",
                table: "messages",
                columns: new[] { "tenant_id", "appointment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_messages_tenant_id_appointment_id_conversation_id",
                table: "messages",
                columns: new[] { "tenant_id", "appointment_id", "conversation_id" });

            // Until now every outbound message was a staff reply. An UPDATE would silently change nothing, because forced
            // row-level security hides every row from the migrator; a rewrite of the table is not subject to it. The check
            // below fails the migration if a row was missed.
            migrationBuilder.Sql(
                """
                ALTER TABLE messages ALTER COLUMN origin TYPE character varying(20)
                  USING (CASE WHEN direction = 'Outbound' THEN 'Staff' END)::character varying(20);
                """);

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_direction",
                table: "messages",
                sql: "(direction = 'Inbound' AND provider_message_id IS NOT NULL\n  AND client_message_id IS NULL AND sender_user_id IS NULL AND status IS NULL\n  AND origin IS NULL AND appointment_id IS NULL AND delivery_attempted_at IS NULL AND withdrawn_at IS NULL)\nOR (direction = 'Outbound' AND provider_message_id IS NULL AND origin IS NOT NULL\n  AND ((origin = 'Staff' AND client_message_id IS NOT NULL AND sender_user_id IS NOT NULL AND appointment_id IS NULL)\n    OR (origin = 'Assistant' AND client_message_id IS NULL AND sender_user_id IS NULL AND appointment_id IS NULL)\n    OR (origin = 'Confirmation' AND client_message_id IS NULL AND sender_user_id IS NOT NULL AND appointment_id IS NOT NULL))\n  AND status IS NOT NULL AND status IN ('Queued', 'Sent', 'Failed', 'Blocked', 'Cancelled')\n  AND (status <> 'Cancelled' OR withdrawn_at IS NOT NULL)\n  AND text IS NOT NULL AND length(text) <= 2000)");

            migrationBuilder.AddCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations",
                sql: "(handled_by = 'Assistant' AND handling_reason IS NULL AND NOT needs_attention) OR (handled_by = 'Staff' AND handling_reason IS NOT NULL AND handling_reason IN ('StaffReply', 'Handoff', 'ProposalRejected'))");

            migrationBuilder.AddForeignKey(
                name: "fk_messages_appointment_tenant_id_appointment_id_conversation_",
                table: "messages",
                columns: new[] { "tenant_id", "appointment_id", "conversation_id" },
                principalTable: "appointments",
                principalColumns: new[] { "tenant_id", "id", "conversation_id" },
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_messages_appointment_tenant_id_appointment_id_conversation_",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "ix_messages_tenant_id_appointment_id",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "ix_messages_tenant_id_appointment_id_conversation_id",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_direction",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_conversations_handling",
                table: "conversations");

            migrationBuilder.DropUniqueConstraint(
                name: "ak_appointment_tenant_id_id_conversation_id",
                table: "appointments");

            migrationBuilder.DropColumn(
                name: "appointment_id",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "delivery_attempted_at",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "origin",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "withdrawn_at",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "handled_by",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "handling_reason",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "needs_attention",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "no_message",
                table: "appointments");

            // Fails, and so undoes nothing, while there is a message that the old schema cannot describe.
            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_direction",
                table: "messages",
                sql: "(direction = 'Inbound' AND provider_message_id IS NOT NULL\n  AND client_message_id IS NULL AND sender_user_id IS NULL AND status IS NULL)\nOR (direction = 'Outbound' AND provider_message_id IS NULL\n  AND client_message_id IS NOT NULL AND sender_user_id IS NOT NULL\n  AND status IS NOT NULL AND status IN ('Queued', 'Sent', 'Failed', 'Blocked')\n  AND text IS NOT NULL AND length(text) <= 2000)");
        }
    }
}
