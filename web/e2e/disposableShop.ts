import { execFileSync } from "node:child_process";
import { randomUUID } from "node:crypto";
import { fileURLToPath } from "node:url";

/** The password of every disposable account: the seeded owner's, whose hash is copied. */
export const password = requiredEnv("SEED_OWNER_PASSWORD");

export interface DisposableShop {
  readonly id: string;
  readonly name: string;
  readonly ownerEmail: string;
  readonly staffEmail: string;
  /** The shop's counter tablet: an account that reaches the counter only (ADR 0013). */
  readonly counterEmail: string;
}

const repository = fileURLToPath(new URL("../..", import.meta.url));

/**
 * A new, unconfigured shop in Chicago with an owner, a staff member and a counter device, for one test that writes. The
 * seeded shops stay as they are, and tests can run in parallel or again.
 *
 * It goes straight into the database because no onboarding endpoint exists yet. The accounts exist only in
 * the named Compose project, so a test cannot sign in to, or change, any other stack.
 */
export function createDisposableShop(): DisposableShop {
  const id = randomUUID();
  const shop = {
    id,
    name: `E2E ${id}`,
    ownerEmail: `owner-${id}@e2e.test`,
    staffEmail: `staff-${id}@e2e.test`,
    counterEmail: `counter-${id}@e2e.test`,
  };
  const output = psql(`
    BEGIN;
    INSERT INTO tenants (id, created_at, is_active) VALUES ('${id}', now(), true);
    INSERT INTO shop_profiles (id, tenant_id, name, time_zone, currency, locale)
    VALUES (gen_random_uuid(), '${id}', '${shop.name}', 'America/Chicago', 'USD', 'en-US');
    INSERT INTO shop_schedules (tenant_id, version) VALUES ('${id}', 1);
    INSERT INTO channel_endpoints (id, tenant_id, channel, address)
    VALUES (gen_random_uuid(), '${id}', 'Simulated', 'sim-${id}');
    ${accountSql(id, shop.ownerEmail, "Owner")}
    ${accountSql(id, shop.staffEmail, "Staff")}
    ${accountSql(id, shop.counterEmail, "Counter")}
    COMMIT;
    SELECT count(*) FROM users JOIN user_roles ON user_id = users.id WHERE tenant_id = '${id}';`);
  if (output !== "3") {
    throw new Error(`Expected 3 accounts in the disposable shop but found "${output}". Is the stack seeded?`);
  }
  return shop;
}

/**
 * The SQL that makes an account of the shop with the given role. Its password is the seeded owner's, whose hash it copies.
 * Every value is generated or given by the caller, so there is nothing to escape.
 */
function accountSql(tenant: string, email: string, role: string): string {
  return `
    WITH account AS (
      INSERT INTO users (id, tenant_id, user_name, normalized_user_name, email, normalized_email, email_confirmed,
        password_hash, security_stamp, concurrency_stamp, phone_number_confirmed, two_factor_enabled,
        lockout_enabled, access_failed_count)
      SELECT gen_random_uuid(), '${tenant}', '${email}', upper('${email}'), '${email}', upper('${email}'), true,
        password_hash, gen_random_uuid(), gen_random_uuid(), false, false, true, 0
      FROM users WHERE normalized_email = 'OWNER@NORTHSIDE.TEST'
      RETURNING id)
    INSERT INTO user_roles (user_id, role_id)
    SELECT account.id, roles.id FROM account, roles WHERE roles.name = '${role}';`;
}

/**
 * A second staff member of the disposable shop: not the assignee of its work orders unless someone assigns them (ADR 0025).
 * Returns the email. The password is the shop's.
 */
export function addStaffMember(shop: DisposableShop): string {
  const email = `colleague-${shop.id}@e2e.test`;
  psql(`
    BEGIN;
    ${accountSql(shop.id, email, "Staff")}
    COMMIT;`);
  return email;
}

/**
 * Gives the shop a conversation with one photo, and returns the API path that serves it. Straight into the database and the
 * API's photo folder (ADR 0022), written as the API's own user, because no upload route exists yet. The photo is never
 * processed here: any image will do.
 */
export function addPhoto(shop: DisposableShop, image: Buffer): string {
  const [customer, contact, conversation, message, photo] = Array.from({ length: 5 }, () => randomUUID());
  // Both names are generated here, so there is nothing to escape.
  execFileSync("docker", ["compose", "-p", composeProject(), "exec", "-T", "api", "sh", "-c",
    `umask 077 && mkdir -p ${photoRoot}/${shop.id} && cat > ${photoRoot}/${shop.id}/${photo}`], {
    cwd: repository,
    input: image,
  });
  psql(`
    BEGIN;
    INSERT INTO customers (id, tenant_id, created_at) VALUES ('${customer}', '${shop.id}', now());
    INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
    VALUES ('${contact}', '${shop.id}', '${customer}', 'Simulated', '+15550100');
    INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at)
    VALUES ('${conversation}', '${shop.id}', '${contact}', now());
    INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, received_at)
    VALUES ('${message}', '${shop.id}', '${conversation}', 'Simulated', 'Inbound', '${message}', now());
    INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
    VALUES ('${photo}', '${shop.id}', '${message}', 0, 'image/png', 2, 1);
    COMMIT;`);
  return `/api/conversations/${conversation}/photos/${photo}`;
}

/** The API's photo folder in docker-compose.yml. */
export const photoRoot = "/var/lib/snapfix/photos";

/** Open around the clock, with three benches and one service at 50 to 90 dollars. */
export function openForBusiness(shop: DisposableShop): void {
  psql(`
    BEGIN;
    INSERT INTO opening_periods (tenant_id, weekday, opens_minute, closes_minute)
    SELECT '${shop.id}', weekday, 0, 1440 FROM generate_series(1, 7) AS weekday;
    UPDATE shop_profiles SET capacity = 3 WHERE tenant_id = '${shop.id}';
    INSERT INTO services (id, tenant_id, name, duration_minutes, price_min, price_max, price_currency, version)
    VALUES (gen_random_uuid(), '${shop.id}', 'Screen repair', 60, 50, 90, 'USD', 1);
    COMMIT;`);
}

/** As another person's edit would, while a page is open. */
export function setPrice(shop: DisposableShop, max: number): void {
  psql(`UPDATE services SET price_max = ${max}, version = version + 1 WHERE tenant_id = '${shop.id}';`);
}

/** A task of the shop that failed after every attempt (ADR 0020). Returns its ID. */
export function addDeadJob(shop: DisposableShop, kind: "delete-unreferenced-photo" | "deliver-reply"): string {
  const id = randomUUID();
  psql(`
    INSERT INTO jobs (id, tenant_id, kind, subject_id, status, attempts, created_at, available_at, finished_at)
    VALUES ('${id}', '${shop.id}', '${kind}', gen_random_uuid(), 'Dead', 5, now() - interval '1 hour',
            now() - interval '5 minutes', now() - interval '5 minutes');`);
  return id;
}

/** A job's status, attempts and resolution, as "status|attempts|resolution". */
export function jobState(id: string): string {
  return psql(`SELECT concat_ws('|', status, attempts, coalesce(resolution, '-')) FROM jobs WHERE id = '${id}';`).trim();
}

/** Runs a shop-computer admin command in the running API container (README, "Shops and accounts"). Returns its output. */
export function admin(...args: string[]): string {
  return compose(["exec", "-T", "api", "dotnet", "SnapFix.Api.dll", "admin", ...args]);
}

/** As if a customer had written this many messages, oldest first, in the shop's only conversation. */
export function addInboundMessages(shop: DisposableShop, count: number): void {
  psql(`
    BEGIN;
    SELECT set_config('app.tenant_id', '${shop.id}', true);
    INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, text, received_at)
    SELECT gen_random_uuid(), '${shop.id}', c.id, 'Simulated', 'Inbound', 'bulk-' || n, 'Bulk ' || n,
           now() - interval '1 day' + n * interval '1 second'
    FROM conversations c, generate_series(1, ${count}) n WHERE c.tenant_id = '${shop.id}';
    COMMIT;`);
}

/** Everything the stack has logged. */
export const stackLogs = (): string => compose(["logs", "--no-color"]);

function psql(sql: string): string {
  const command = ["psql", "-U", "postgres", "-d", "snapfix", "-v", "ON_ERROR_STOP=1", "-qAt"];
  return compose(["exec", "-T", "postgres", ...command], sql).trim();
}

const compose = (args: string[], input?: string): string =>
  execFileSync("docker", ["compose", "-p", composeProject(), ...args], {
    cwd: repository,
    input,
    encoding: "utf8",
    maxBuffer: 64 * 1024 * 1024,
  });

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
