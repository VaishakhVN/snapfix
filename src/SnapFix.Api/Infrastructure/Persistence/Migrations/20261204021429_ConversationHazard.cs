using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ConversationHazard : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "hazard_needs_attention",
                table: "conversations",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "hazard_reported_at",
                table: "conversations",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddCheckConstraint(
                name: "ck_conversations_hazard",
                table: "conversations",
                sql: "NOT hazard_needs_attention OR (needs_attention AND hazard_reported_at IS NOT NULL)");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_conversations_hazard",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "hazard_needs_attention",
                table: "conversations");

            migrationBuilder.DropColumn(
                name: "hazard_reported_at",
                table: "conversations");
        }
    }
}
