using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModelUsage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "model_invocations",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    message_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_id = table.Column<Guid>(type: "uuid", nullable: false),
                    job_attempt = table.Column<int>(type: "integer", nullable: false),
                    lease_token = table.Column<Guid>(type: "uuid", nullable: false),
                    number = table.Column<int>(type: "integer", nullable: false),
                    prompt_version = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    provider = table.Column<string>(type: "character varying(50)", maxLength: 50, nullable: false),
                    model = table.Column<string>(type: "character varying(100)", maxLength: 100, nullable: false),
                    day = table.Column<DateOnly>(type: "date", nullable: false),
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    reserved_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    reserved_input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    reserved_output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    reserved_micros = table.Column<long>(type: "bigint", nullable: false),
                    charged_input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    charged_output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    charged_micros = table.Column<long>(type: "bigint", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: true),
                    output_tokens = table.Column<long>(type: "bigint", nullable: true),
                    usage_source = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    settled_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    latency_ms = table.Column<int>(type: "integer", nullable: true),
                    outcome = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    output_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    tool_counts = table.Column<string>(type: "jsonb", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_invocations", x => new { x.tenant_id, x.id });
                    table.CheckConstraint("ck_model_invocations_charge", "charged_input_tokens >= 0 AND charged_output_tokens >= 0 AND charged_micros >= 0 AND reserved_input_tokens >= 0 AND reserved_output_tokens >= 0 AND reserved_micros >= 0");
                    table.CheckConstraint("ck_model_invocations_settled", "(settled_at IS NULL) = (outcome IS NULL) AND (usage_source IS NULL OR settled_at IS NOT NULL)");
                    table.ForeignKey(
                        name: "fk_model_invocations_assistant_turns_tenant_id_message_id",
                        columns: x => new { x.tenant_id, x.message_id },
                        principalTable: "assistant_turns",
                        principalColumns: new[] { "tenant_id", "message_id" },
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "model_usage_counters",
                columns: table => new
                {
                    tenant_id = table.Column<Guid>(type: "uuid", nullable: false),
                    period = table.Column<string>(type: "character varying(10)", maxLength: 10, nullable: false),
                    starts_on = table.Column<DateOnly>(type: "date", nullable: false),
                    input_tokens = table.Column<long>(type: "bigint", nullable: false),
                    output_tokens = table.Column<long>(type: "bigint", nullable: false),
                    micros = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_model_usage_counters", x => new { x.tenant_id, x.period, x.starts_on });
                    table.CheckConstraint("ck_model_usage_counters_amounts", "input_tokens >= 0 AND output_tokens >= 0 AND micros >= 0");
                });

            migrationBuilder.CreateTable(
                name: "platform_model_spend",
                columns: table => new
                {
                    month = table.Column<DateOnly>(type: "date", nullable: false),
                    micros = table.Column<long>(type: "bigint", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_platform_model_spend", x => x.month);
                    table.CheckConstraint("ck_platform_model_spend_micros", "micros >= 0");
                });

            migrationBuilder.CreateIndex(
                name: "ix_model_invocations_job_id_job_attempt_number",
                table: "model_invocations",
                columns: new[] { "job_id", "job_attempt", "number" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_model_invocations_tenant_id_message_id",
                table: "model_invocations",
                columns: new[] { "tenant_id", "message_id" });

            migrationBuilder.CreateIndex(
                name: "ix_model_invocations_tenant_id_settled_at",
                table: "model_invocations",
                columns: new[] { "tenant_id", "settled_at" });

            // Only a settlement may change a row, and only while it is open or unresolved: the reservation, identity and
            // periods never change, and nothing is deleted (ADR 0009).
            migrationBuilder.Sql(
                """
                CREATE FUNCTION refuse_model_invocation_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP <> 'UPDATE'
                     OR (OLD.settled_at IS NOT NULL AND OLD.outcome <> 'Unresolved')
                     OR (NEW.tenant_id, NEW.id, NEW.message_id, NEW.job_id, NEW.job_attempt, NEW.lease_token, NEW.number,
                         NEW.prompt_version, NEW.provider, NEW.model, NEW.day, NEW.month, NEW.reserved_at,
                         NEW.reserved_input_tokens, NEW.reserved_output_tokens, NEW.reserved_micros)
                        IS DISTINCT FROM
                        (OLD.tenant_id, OLD.id, OLD.message_id, OLD.job_id, OLD.job_attempt, OLD.lease_token, OLD.number,
                         OLD.prompt_version, OLD.provider, OLD.model, OLD.day, OLD.month, OLD.reserved_at,
                         OLD.reserved_input_tokens, OLD.reserved_output_tokens, OLD.reserved_micros)
                  THEN
                    RAISE EXCEPTION 'model_invocations can only be settled' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  RETURN NEW;
                END $$;
                CREATE TRIGGER model_invocations_settle_only
                  BEFORE UPDATE OR DELETE ON model_invocations
                  FOR EACH ROW EXECUTE FUNCTION refuse_model_invocation_change();
                CREATE FUNCTION refuse_model_invocation_truncate() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  RAISE EXCEPTION 'model_invocations is append-only' USING ERRCODE = 'insufficient_privilege';
                END $$;
                CREATE TRIGGER model_invocations_no_truncate
                  BEFORE TRUNCATE ON model_invocations
                  FOR EACH STATEMENT EXECUTE FUNCTION refuse_model_invocation_truncate();
                """);

            migrationBuilder.EnableTenantRls("model_invocations");
            migrationBuilder.EnableTenantRls("model_usage_counters");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "model_invocations");

            migrationBuilder.DropTable(
                name: "model_usage_counters");

            migrationBuilder.DropTable(
                name: "platform_model_spend");

            migrationBuilder.Sql("DROP FUNCTION refuse_model_invocation_change();");
            migrationBuilder.Sql("DROP FUNCTION refuse_model_invocation_truncate();");
        }
    }
}
