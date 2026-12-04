using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ModelImages : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "image_bytes",
                table: "model_invocations",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<int>(
                name: "image_count",
                table: "model_invocations",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddCheckConstraint(
                name: "ck_model_invocations_images",
                table: "model_invocations",
                sql: "image_count >= 0 AND image_bytes >= 0");

            // The images a call included are part of its reservation: settlement never changes them (ADR 0010).
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION refuse_model_invocation_change() RETURNS trigger LANGUAGE plpgsql AS $$
                BEGIN
                  IF TG_OP <> 'UPDATE'
                     OR (OLD.settled_at IS NOT NULL AND OLD.outcome <> 'Unresolved')
                     OR (NEW.tenant_id, NEW.id, NEW.message_id, NEW.job_id, NEW.job_attempt, NEW.lease_token, NEW.number,
                         NEW.prompt_version, NEW.provider, NEW.model, NEW.day, NEW.month, NEW.reserved_at,
                         NEW.reserved_input_tokens, NEW.reserved_output_tokens, NEW.reserved_micros, NEW.image_count, NEW.image_bytes)
                        IS DISTINCT FROM
                        (OLD.tenant_id, OLD.id, OLD.message_id, OLD.job_id, OLD.job_attempt, OLD.lease_token, OLD.number,
                         OLD.prompt_version, OLD.provider, OLD.model, OLD.day, OLD.month, OLD.reserved_at,
                         OLD.reserved_input_tokens, OLD.reserved_output_tokens, OLD.reserved_micros, OLD.image_count, OLD.image_bytes)
                  THEN
                    RAISE EXCEPTION 'model_invocations can only be settled' USING ERRCODE = 'insufficient_privilege';
                  END IF;
                  RETURN NEW;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(
                """
                CREATE OR REPLACE FUNCTION refuse_model_invocation_change() RETURNS trigger LANGUAGE plpgsql AS $$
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
                """);

            migrationBuilder.DropCheckConstraint(
                name: "ck_model_invocations_images",
                table: "model_invocations");

            migrationBuilder.DropColumn(
                name: "image_bytes",
                table: "model_invocations");

            migrationBuilder.DropColumn(
                name: "image_count",
                table: "model_invocations");
        }
    }
}
