using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Appointments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "archived_at",
                table: "services",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "offered_slots",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offered_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    service_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    estimate_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    estimate_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    estimate_max = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    estimate_min = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    end_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    start_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_offered_slots", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_offered_slot_tenant_id_id_conversation_id_service_id", x => new { x.tenant_id, x.id, x.conversation_id, x.service_id });
                    table.CheckConstraint("ck_offered_slots_estimate", "(estimate_kind = 'Unpriced' AND estimate_min IS NULL AND estimate_max IS NULL AND estimate_currency IS NULL) OR (estimate_kind = 'Priced' AND estimate_min IS NOT NULL AND estimate_max IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_min >= 0 AND estimate_min <= estimate_max AND estimate_max <= 999999999.999)");
                    table.CheckConstraint("ck_offered_slots_interval", "duration_minutes >= 1 AND EXTRACT(EPOCH FROM (ends_at - starts_at)) = duration_minutes * 60");
                    table.ForeignKey(
                        name: "fk_offered_slots_conversations_tenant_id_conversation_id",
                        columns: x => new { x.tenant_id, x.conversation_id },
                        principalTable: "conversations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_offered_slots_services_tenant_id_service_id",
                        columns: x => new { x.tenant_id, x.service_id },
                        principalTable: "services",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "appointment_proposals",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    offered_slot_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    decided_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    decided_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    service_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    estimate_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    estimate_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    estimate_max = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    estimate_min = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    end_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    start_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_appointment_proposals", x => new { x.tenant_id, x.id });
                    table.UniqueConstraint("ak_appointment_proposal_tenant_id_id_conversation_id", x => new { x.tenant_id, x.id, x.conversation_id });
                    table.CheckConstraint("ck_appointment_proposals_estimate", "(estimate_kind = 'Unpriced' AND estimate_min IS NULL AND estimate_max IS NULL AND estimate_currency IS NULL) OR (estimate_kind = 'Priced' AND estimate_min IS NOT NULL AND estimate_max IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_min >= 0 AND estimate_min <= estimate_max AND estimate_max <= 999999999.999)");
                    table.CheckConstraint("ck_appointment_proposals_interval", "duration_minutes >= 1 AND EXTRACT(EPOCH FROM (ends_at - starts_at)) = duration_minutes * 60");
                    table.CheckConstraint("ck_appointment_proposals_status", "(status = 'PendingStaffReview' AND decided_by_user_id IS NULL AND decided_at IS NULL) OR (status IN ('Confirmed', 'Rejected') AND decided_by_user_id IS NOT NULL AND decided_at IS NOT NULL) OR (status = 'Superseded' AND decided_by_user_id IS NULL AND decided_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_appointment_proposals_offered_slot_tenant_id_offered_slot_i",
                        columns: x => new { x.tenant_id, x.offered_slot_id, x.conversation_id, x.service_id },
                        principalTable: "offered_slots",
                        principalColumns: new[] { "tenant_id", "id", "conversation_id", "service_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "appointments",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    proposal_id = table.Column<Guid>(type: "uuid", nullable: false),
                    service_id = table.Column<Guid>(type: "uuid", nullable: false),
                    status = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    confirmed_by_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    confirmed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    cancelled_by_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    cancelled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    service_name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    estimate_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    estimate_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    estimate_max = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    estimate_min = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    end_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    ends_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    start_offset_seconds = table.Column<int>(type: "integer", nullable: false),
                    starts_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    time_zone = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_appointments", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_appointments_estimate", "(estimate_kind = 'Unpriced' AND estimate_min IS NULL AND estimate_max IS NULL AND estimate_currency IS NULL) OR (estimate_kind = 'Priced' AND estimate_min IS NOT NULL AND estimate_max IS NOT NULL AND estimate_currency IS NOT NULL AND estimate_min >= 0 AND estimate_min <= estimate_max AND estimate_max <= 999999999.999)");
                    table.CheckConstraint("ck_appointments_interval", "duration_minutes >= 1 AND EXTRACT(EPOCH FROM (ends_at - starts_at)) = duration_minutes * 60");
                    table.CheckConstraint("ck_appointments_status", "(status = 'Confirmed' AND cancelled_by_user_id IS NULL AND cancelled_at IS NULL) OR (status = 'Cancelled' AND cancelled_by_user_id IS NOT NULL AND cancelled_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_appointments_appointment_proposal_tenant_id_proposal_id_con",
                        columns: x => new { x.tenant_id, x.proposal_id, x.conversation_id },
                        principalTable: "appointment_proposals",
                        principalColumns: new[] { "tenant_id", "id", "conversation_id" },
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_appointments_services_tenant_id_service_id",
                        columns: x => new { x.tenant_id, x.service_id },
                        principalTable: "services",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.AddCheckConstraint(
                name: "ck_services_archived",
                table: "services",
                sql: "archived_at IS NULL OR price_min IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_appointment_proposals_tenant_id_conversation_id",
                table: "appointment_proposals",
                columns: new[] { "tenant_id", "conversation_id" },
                unique: true,
                filter: "status = 'PendingStaffReview'");

            migrationBuilder.CreateIndex(
                name: "ix_appointment_proposals_tenant_id_offered_slot_id_conversatio",
                table: "appointment_proposals",
                columns: new[] { "tenant_id", "offered_slot_id", "conversation_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "ix_appointments_tenant_id_proposal_id",
                table: "appointments",
                columns: new[] { "tenant_id", "proposal_id" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_appointments_tenant_id_proposal_id_conversation_id",
                table: "appointments",
                columns: new[] { "tenant_id", "proposal_id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_appointments_tenant_id_service_id",
                table: "appointments",
                columns: new[] { "tenant_id", "service_id" });

            migrationBuilder.CreateIndex(
                name: "ix_offered_slots_tenant_id_conversation_id",
                table: "offered_slots",
                columns: new[] { "tenant_id", "conversation_id" });

            migrationBuilder.CreateIndex(
                name: "ix_offered_slots_tenant_id_service_id",
                table: "offered_slots",
                columns: new[] { "tenant_id", "service_id" });

            migrationBuilder.EnableTenantRls("offered_slots");
            migrationBuilder.EnableTenantRls("appointment_proposals");
            migrationBuilder.EnableTenantRls("appointments");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "appointments");

            migrationBuilder.DropTable(
                name: "appointment_proposals");

            migrationBuilder.DropTable(
                name: "offered_slots");

            migrationBuilder.DropCheckConstraint(
                name: "ck_services_archived",
                table: "services");

            migrationBuilder.DropColumn(
                name: "archived_at",
                table: "services");
        }
    }
}
