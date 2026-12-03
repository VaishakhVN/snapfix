using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ShopProfileCapacityAndVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "capacity",
                table: "shop_profiles",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "version",
                table: "shop_profiles",
                type: "integer",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddCheckConstraint(
                name: "ck_shop_profiles_capacity",
                table: "shop_profiles",
                sql: "capacity BETWEEN 1 AND 100");

            migrationBuilder.AddCheckConstraint(
                name: "ck_shop_profiles_version",
                table: "shop_profiles",
                sql: "version >= 1");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropCheckConstraint(
                name: "ck_shop_profiles_capacity",
                table: "shop_profiles");

            migrationBuilder.DropCheckConstraint(
                name: "ck_shop_profiles_version",
                table: "shop_profiles");

            migrationBuilder.DropColumn(
                name: "capacity",
                table: "shop_profiles");

            migrationBuilder.DropColumn(
                name: "version",
                table: "shop_profiles");
        }
    }
}
