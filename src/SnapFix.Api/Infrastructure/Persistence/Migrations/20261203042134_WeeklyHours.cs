using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class WeeklyHours : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "shop_schedules",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_shop_schedules", x => x.tenant_id);
                    table.CheckConstraint("ck_shop_schedules_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_shop_schedules_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "opening_periods",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    weekday = table.Column<int>(type: "integer", nullable: false),
                    opens_minute = table.Column<int>(type: "integer", nullable: false),
                    closes_minute = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_opening_periods", x => new { x.tenant_id, x.weekday, x.opens_minute });
                    table.CheckConstraint("ck_opening_periods_minutes", "opens_minute BETWEEN 0 AND 1439 AND closes_minute BETWEEN 1 AND 1440 AND opens_minute < closes_minute");
                    table.CheckConstraint("ck_opening_periods_weekday", "weekday BETWEEN 1 AND 7");
                    table.ForeignKey(
                        name: "fk_opening_periods_shop_schedules_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "shop_schedules",
                        principalColumn: "tenant_id",
                        onDelete: ReferentialAction.Restrict);
                });

            // Every existing shop gets a header. This must come before row-level security is enabled:
            // with no tenant set, the policy would reject the insert. Inactive shops are included.
            migrationBuilder.Sql("INSERT INTO shop_schedules (tenant_id, version) SELECT id, 1 FROM tenants;");

            migrationBuilder.EnableTenantRls("shop_schedules");
            migrationBuilder.EnableTenantRls("opening_periods");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "opening_periods");

            migrationBuilder.DropTable(
                name: "shop_schedules");
        }
    }
}
