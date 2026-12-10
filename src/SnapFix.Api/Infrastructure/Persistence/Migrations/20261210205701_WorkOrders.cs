using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WorkOrders : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "work_orders",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    appointment_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    customer_id = table.Column<Guid>(type: "uuid", nullable: false),
                    reviewed_through_sequence = table.Column<long>(type: "bigint", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    checked_in_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    checked_in_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_orders", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_work_orders_reviewed", "reviewed_through_sequence >= 0");
                    table.CheckConstraint("ck_work_orders_status", "status IN ('Intake')");
                    table.ForeignKey(
                        name: "fk_work_orders_appointments_tenant_id_appointment_id",
                        columns: x => new { x.tenant_id, x.appointment_id },
                        principalTable: "appointments",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_orders_conversations_tenant_id_conversation_id",
                        columns: x => new { x.tenant_id, x.conversation_id },
                        principalTable: "conversations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_orders_customers_tenant_id_customer_id",
                        columns: x => new { x.tenant_id, x.customer_id },
                        principalTable: "customers",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "work_order_photos",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    work_order_id = table.Column<Guid>(type: "uuid", nullable: false),
                    photo_id = table.Column<Guid>(type: "uuid", nullable: false),
                    position = table.Column<int>(type: "integer", nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    height = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_work_order_photos", x => new { x.tenant_id, x.work_order_id, x.photo_id });
                    table.CheckConstraint("ck_work_order_photos_position", "position >= 0");
                    table.CheckConstraint("ck_work_order_photos_size", "width > 0 AND height > 0");
                    table.ForeignKey(
                        name: "fk_work_order_photos_message_photos_tenant_id_photo_id",
                        columns: x => new { x.tenant_id, x.photo_id },
                        principalTable: "message_photos",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_work_order_photos_work_orders_tenant_id_work_order_id",
                        columns: x => new { x.tenant_id, x.work_order_id },
                        principalTable: "work_orders",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_work_order_photos_tenant_id_photo_id",
                table: "work_order_photos",
                columns: new[] { "tenant_id", "photo_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_order_photos_tenant_id_work_order_id_position",
                table: "work_order_photos",
                columns: new[] { "tenant_id", "work_order_id", "position" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_appointment_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "appointment_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_checked_in_at_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "checked_in_at", "id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_conversation_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_work_orders_tenant_id_customer_id",
                table: "work_orders",
                columns: new[] { "tenant_id", "customer_id" });

            migrationBuilder.EnableTenantRls("work_orders");
            migrationBuilder.EnableTenantRls("work_order_photos");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "work_order_photos");

            migrationBuilder.DropTable(
                name: "work_orders");
        }
    }
}
