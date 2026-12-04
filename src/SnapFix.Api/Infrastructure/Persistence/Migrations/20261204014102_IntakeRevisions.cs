using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class IntakeRevisions : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "intake_revisions",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    conversation_id = table.Column<Guid>(type: "uuid", nullable: false),
                    sequence = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityAlwaysColumn),
                    field = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    value = table.Column<string>(type: "character varying(1000)", maxLength: 1000, nullable: true),
                    author = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: false),
                    staff_user_id = table.Column<Guid>(type: "uuid", nullable: true),
                    recorded_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_intake_revisions", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_intake_revisions_author", "(author = 'Assistant' AND staff_user_id IS NULL AND value IS NOT NULL) OR (author = 'Staff' AND staff_user_id IS NOT NULL)");
                    table.CheckConstraint("ck_intake_revisions_field", "field IN ('Device', 'Symptoms', 'PhotoObservation')");
                    table.CheckConstraint("ck_intake_revisions_value", "value <> ''");
                    table.ForeignKey(
                        name: "fk_intake_revisions_conversations_tenant_id_conversation_id",
                        columns: x => new { x.tenant_id, x.conversation_id },
                        principalTable: "conversations",
                        principalColumns: new[] { "tenant_id", "id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "ix_intake_revisions_tenant_id_conversation_id_sequence",
                table: "intake_revisions",
                columns: new[] { "tenant_id", "conversation_id", "sequence" },
                unique: true);

            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_intake_revision_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'intake_revisions is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER intake_revisions_append_only
                  BEFORE UPDATE OR DELETE OR TRUNCATE ON intake_revisions
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_intake_revision_change();
                """);

            migrationBuilder.EnableTenantRls("intake_revisions");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "intake_revisions");

            migrationBuilder.Sql("DROP FUNCTION refuse_intake_revision_change();");
        }
    }
}
