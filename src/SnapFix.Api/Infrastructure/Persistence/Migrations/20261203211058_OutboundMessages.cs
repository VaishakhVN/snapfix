using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class OutboundMessages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<string>(
                name: "provider_message_id",
                table: "messages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200);

            migrationBuilder.AddColumn<Guid>(
                name: "client_message_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "direction",
                table: "messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Inbound");

            // Every message so far is a customer's. From now on each insert must say.
            migrationBuilder.Sql("ALTER TABLE messages ALTER COLUMN direction DROP DEFAULT;");

            migrationBuilder.AddColumn<Guid>(
                name: "sender_user_id",
                table: "messages",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "status",
                table: "messages",
                type: "character varying(20)",
                maxLength: 20,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "simulated_deliveries",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    delivered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_simulated_deliveries", x => new { x.tenant_id, x.message_id });
                    table.ForeignKey(
                        name: "fk_simulated_deliveries_messages_tenant_id_message_id",
                        columns: x => new { x.tenant_id, x.message_id },
                        principalTable: "messages",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_messages_tenant_id_client_message_id",
                table: "messages",
                columns: new[] { "tenant_id", "client_message_id" },
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_messages_direction",
                table: "messages",
                sql: "(direction = 'Inbound' AND provider_message_id IS NOT NULL\n  AND client_message_id IS NULL AND sender_user_id IS NULL AND status IS NULL)\nOR (direction = 'Outbound' AND provider_message_id IS NULL\n  AND client_message_id IS NOT NULL AND sender_user_id IS NOT NULL\n  AND status IS NOT NULL AND status IN ('Queued', 'Sent', 'Failed', 'Blocked')\n  AND text IS NOT NULL AND length(text) <= 2000)");

            migrationBuilder.CreateIndex(
                name: "ix_conversations_tenant_id_last_activity_at_id",
                table: "conversations",
                columns: new[] { "tenant_id", "last_activity_at", "id" });

            migrationBuilder.EnableTenantRls("simulated_deliveries");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "simulated_deliveries");

            migrationBuilder.DropIndex(
                name: "ix_messages_tenant_id_client_message_id",
                table: "messages");

            migrationBuilder.DropCheckConstraint(
                name: "ck_messages_direction",
                table: "messages");

            migrationBuilder.DropIndex(
                name: "ix_conversations_tenant_id_last_activity_at_id",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "client_message_id",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "direction",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "sender_user_id",
                table: "messages");

            migrationBuilder.DropColumn(
                name: "status",
                table: "messages");

            migrationBuilder.AlterColumn<string>(
                name: "provider_message_id",
                table: "messages",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "",
                oldClrType: typeof(string),
                oldType: "character varying(200)",
                oldMaxLength: 200,
                oldNullable: true);
        }
    }
}
