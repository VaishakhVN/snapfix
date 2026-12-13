using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class M9ApprovalCloseReason : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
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
        }
    }
}
