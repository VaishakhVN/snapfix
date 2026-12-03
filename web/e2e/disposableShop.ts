import { execFileSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { fileURLToPath } from "node:url";

/** The password of every disposable account: the seeded owner's, whose hash is copied. */
export const password = requiredEnv("SEED_OWNER_PASSWORD");

export interface DisposableShop {
  readonly name: string;
  readonly ownerEmail: string;
  readonly staffEmail: string;
}

const repository = fileURLToPath(new URL("../..", import.meta.url));

/**
 * A new, unconfigured shop in Chicago with an owner and a staff member, for one test that writes. The
 * seeded shops stay as they are, and tests can run in parallel or again.
 *
 * It goes straight into the database because no onboarding endpoint exists yet. The accounts exist only in
 * the named Compose project, so a test cannot sign in to, or change, any other stack.
 */
export function createDisposableShop(): DisposableShop {
  const id = randomUUID();
  const shop = {
    name: `E2E ${id}`,
    ownerEmail: `owner-${id}@e2e.test`,
    staffEmail: `staff-${id}@e2e.test`,
  };
  // Every value is generated here, so there is nothing to escape.
  const account = (email: string, role: string) => `
    WITH account AS (
      INSERT INTO users (id, tenant_id, user_name, normalized_user_name, email, normalized_email, email_confirmed,
        password_hash, security_stamp, concurrency_stamp, phone_number_confirmed, two_factor_enabled,
        lockout_enabled, access_failed_count)
      SELECT gen_random_uuid(), '${id}', '${email}', upper('${email}'), '${email}', upper('${email}'), true,
        password_hash, gen_random_uuid(), gen_random_uuid(), false, false, true, 0
      FROM users WHERE normalized_email = 'OWNER@NORTHSIDE.TEST'
      RETURNING id)
    INSERT INTO user_roles (user_id, role_id)
    SELECT account.id, roles.id FROM account, roles WHERE roles.name = '${role}';`;
  const output = psql(`
    BEGIN;
    INSERT INTO tenants (id, created_at, is_active) VALUES ('${id}', now(), true);
    INSERT INTO shop_profiles (id, tenant_id, name, time_zone, currency, locale)
    VALUES (gen_random_uuid(), '${id}', '${shop.name}', 'America/Chicago', 'USD', 'en-US');
    INSERT INTO shop_schedules (tenant_id, version) VALUES ('${id}', 1);
    INSERT INTO channel_endpoints (id, tenant_id, channel, address)
    VALUES (gen_random_uuid(), '${id}', 'Simulated', 'sim-${id}');
    ${account(shop.ownerEmail, "Owner")}
    ${account(shop.staffEmail, "Staff")}
    COMMIT;
    SELECT count(*) FROM users JOIN user_roles ON user_id = users.id WHERE tenant_id = '${id}';`);
  if (output !== "2") {
    throw new Error(`Expected 2 accounts in the disposable shop but found "${output}". Is the stack seeded?`);
  }
  return shop;
}

function psql(sql: string): string {
  return execFileSync(
    "docker",
    // prettier-ignore
    ["compose", "-p", composeProject(), "exec", "-T", "postgres",
      "psql", "-U", "postgres", "-d", "snapfix", "-v", "ON_ERROR_STOP=1", "-qAt"],
    { cwd: repository, input: sql, encoding: "utf8" },
  ).trim();
}

/** Never a default: the everyday stack keeps its data. */
function composeProject(): string {
  const project = requiredEnv("COMPOSE_PROJECT_NAME");
  if (project === "snapfix") {
    throw new Error("Tests that write must not use the everyday stack. Set COMPOSE_PROJECT_NAME=snapfix-e2e.");
  }
  return project;
}

function requiredEnv(name: string): string {
  const value = process.env[name];
  if (!value) {
    throw new Error(`${name} is not set. See "Tests" in README.md.`);
  }
  return value;
}
