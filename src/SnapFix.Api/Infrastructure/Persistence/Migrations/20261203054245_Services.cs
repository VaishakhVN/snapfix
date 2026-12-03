using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Services : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "services",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    duration_minutes = table.Column<int>(type: "integer", nullable: false),
                    price_min = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    price_max = table.Column<decimal>(type: "numeric(12,3)", precision: 12, scale: 3, nullable: true),
                    price_currency = table.Column<string>(type: "character(3)", fixedLength: true, maxLength: 3, nullable: true),
                    version = table.Column<int>(type: "integer", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_services", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_services_duration", "duration_minutes BETWEEN 1 AND 1440");
                    table.CheckConstraint("ck_services_price", "(price_min IS NULL AND price_max IS NULL AND price_currency IS NULL) OR (price_min IS NOT NULL AND price_max IS NOT NULL AND price_currency IS NOT NULL AND price_min >= 0 AND price_min <= price_max AND price_max <= 999999999.999)");
                    table.CheckConstraint("ck_services_version", "version >= 1");
                    table.ForeignKey(
                        name: "fk_services_tenants_tenant_id",
                        column: x => x.tenant_id,
                        principalTable: "tenants",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_shop_profiles_tenant_id_currency",
                table: "shop_profiles",
                columns: new[] { "tenant_id", "currency" },
                unique: true);

            // Every price is in the shop's currency, whichever of the two changes first. No ON UPDATE
            // CASCADE: a currency change must be refused, never applied to existing amounts. Unpriced
            // services have no price_currency and are not checked.
            migrationBuilder.Sql(
                """
                ALTER TABLE services ADD CONSTRAINT fk_services_shop_currency
                  FOREIGN KEY (tenant_id, price_currency) REFERENCES shop_profiles (tenant_id, currency)
                  ON UPDATE NO ACTION ON DELETE NO ACTION;
                """);

            migrationBuilder.EnableTenantRls("services");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "services");

            migrationBuilder.DropIndex(
                name: "ix_shop_profiles_tenant_id_currency",
                table: "shop_profiles");
        }
    }
}
