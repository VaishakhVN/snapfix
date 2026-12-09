#!/usr/bin/env node
// Backup and restore test (M6 Part B, ADR 0015): the production stack in throwaway Compose projects, backed up and restored
// through the same host scripts a shop runs. Every project it uses is named snapfix-backup-test*, and all of them, with their
// volumes, are removed at the end. It never touches another project.
//
//   node scripts/backup-restore-test.mjs      (needs Docker and openssl; on Linux also bash and pwsh, on Windows PowerShell)
//   BACKUP_TEST_ONLY=<regex>                  runs only the checks whose names match; KEEP_BACKUP_TEST=1 keeps everything
//
// It checks that:
// - a backup is refused, before any downtime, without a destination or with a bad key;
// - during a backup the API is stopped and the database refuses the app's roles; afterwards, and after
//   a failed or killed backup, everything runs again and the database is open;
// - a failed or interrupted backup deletes nothing; retention keeps 7 daily and 4 weekly backups and the newest of all;
// - a backup holds only ciphertext;
// - a restore is refused, with nothing created and the running installation untouched, for a wrong key, a corrupted, truncated
//   or tampered backup, a backup from a newer version, another format or photo store, an older Azurite backup that records
//   photos, and an existing project;
// - an older Azurite backup without photos restores, and none of its store's files are written (ADR 0022);
// - a backup interrupted with Ctrl+C, through every shell (Windows PowerShell 5.1 on Windows), deletes nothing and leaves
//   SnapFix running;
// - a restore that fails or is interrupted with Ctrl+C after it began removes what it created, and the running installation
//   is untouched;
// - a backup from the previous database version is restored, brought up to date by the migrator, and keeps its data;
// - a restore into a fresh project brings back the same data, roles, grants, row-level security, append-only triggers and
//   photos, which the API serves again and owns; staff sign in with their passwords, and sign-ins from before the restore do not carry over.
import { randomBytes, randomUUID } from "node:crypto";
import { mkdirSync, mkdtempSync, readdirSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { hostScripts, shells, sleep, until } from "./lib/host-scripts.mjs";
import { Browser, certificateFolders, checks, expect, run, SHOP_HOST, strongPassword } from "./lib/production-test.mjs";

const LIVE = "snapfix-backup-test";
const restored = (n) => `${LIVE}-restored-${n}`;
const OLDER = `${LIVE}-older`;
const PROJECTS = [LIVE, OLDER, ...[1, 2, 3, 4, 5, 6, 7].map(restored)];
const TOOL_IMAGE = "snapfix/backup:local";
// This version's database versions (EF Core migrations, newest last).
const migrations = readdirSync(fileURLToPath(new URL("../src/SnapFix.Api/Infrastructure/Persistence/Migrations", import.meta.url)))
  .map((file) => /^(\d{14}_[A-Za-z0-9]+)\.cs$/.exec(file)?.[1]).filter(Boolean).sort();
const [previous, latest] = migrations.slice(-2);
const NAME_RE = /^snapfix-\d{8}T\d{6}Z\.age$/;

const root = fileURLToPath(new URL("..", import.meta.url));
const work = mkdtempSync(join(tmpdir(), "snapfix-backup-test-"));
const slash = (path) => path.replaceAll("\\", "/");
const ports = {
  live: { http: 18180, https: 18543 },
  restored: { http: 18181, https: 18544 },
};
const composeFile = join(root, "docker-compose.prod.yml");

// ---- Setup: the shop's secrets, a destination, and keys ----------------------------------------------------------------

// The shop's CA and HTTPS certificate, made by the real cert tool once the image is built. This computer only (127.0.0.1).
const folders = certificateFolders(work);
let ca;
const backups = join(work, "backups");
const elsewhere = join(work, "not-a-destination");
const bad = join(work, "bad");
const olderBackups = join(work, "older-backups");
for (const dir of [backups, elsewhere, bad, olderBackups, join(work, "key-a"), join(work, "key-b"), join(work, "key-c")]) mkdirSync(dir);
const identity = (name) => join(work, `key-${name}`, "snapfix-backup-identity.txt");
const envFile = join(work, "test.env");
const writeEnv = (recipients) => writeFileSync(envFile, [
  `SNAPFIX_PROJECT=${LIVE}`,
  `POSTGRES_PASSWORD=${strongPassword()}`,
  `SNAPFIX_MIGRATOR_PASSWORD=${appPasswords.migrator}`,
  `SNAPFIX_APP_PASSWORD=${appPasswords.app}`,
  `SNAPFIX_HOSTNAME=${SHOP_HOST}`,
  "SNAPFIX_LAN_IP=127.0.0.1",
  `SNAPFIX_HTTP_PORT=${ports.live.http}`,
  `SNAPFIX_HTTPS_PORT=${ports.live.https}`,
  `SNAPFIX_TLS_DIR=${slash(folders.tls)}`,
  `SNAPFIX_SIGNIN_KEY_PASSWORD=${appPasswords.signin}`,
  `SNAPFIX_BACKUP_DIR=${slash(backups)}`,
  `SNAPFIX_BACKUP_RECIPIENTS=${recipients}`,
  "",
].join("\n"));
const appPasswords = { migrator: strongPassword(), app: strongPassword(), signin: strongPassword() };

const composeEnv = (extra = {}) => ({ COMPOSE_FILE: composeFile, ...extra });
const compose = (project, args, { input, env } = {}) =>
  run("docker", ["compose", "--env-file", envFile, "-p", project, ...args], { cwd: root, input, env: composeEnv(env) });
function mustCompose(project, args, options) {
  const result = compose(project, args, options);
  if (result.status !== 0) {
    throw new Error(`docker compose -p ${project} ${args.join(" ")} failed (${result.status}):\n${result.stdout}\n${result.stderr}`);
  }
  return result.stdout;
}
const sql = (project, query) =>
  mustCompose(project, ["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-f", "-"],
    { input: query }).trim();
const sqlResult = (project, query) =>
  compose(project, ["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-f", "-"],
    { input: query });

/** Runs a shell command in the backup image, with the test's work directory at /w. For files that root owns. */
function tool(script) {
  const result = run("docker", ["run", "--rm", "-v", `${slash(work)}:/w`, "--entrypoint", "bash", TOOL_IMAGE, "-c", script]);
  if (result.status !== 0) throw new Error(`tool failed (${result.status}): ${result.stderr}`);
  return result.stdout;
}

// ---- The host scripts, as the shop runs them --------------------------------------------------------------------------

const scripts = hostScripts({ root, work, env: composeEnv({ SNAPFIX_ENV_FILE: envFile }) });
const runScript = (shell, script, options) => scripts.runScript(shell, `backup/${script}`, options);
const startScript = (shell, script, options) => scripts.startScript(shell, `backup/${script}`, options);

const restoreOptions = (backup, key, project, port) =>
  ({ backup, identity: key, project, "http-port": port, "https-port": ports.restored.https });
const restoreEnv = {};

// ---- Observations -----------------------------------------------------------------------------------------------------

const running = (project, service) =>
  compose(project, ["ps", "-q", "--status", "running", service]).stdout.trim() !== "";
const startedAt = (project) => {
  const id = compose(project, ["ps", "-q", "api"]).stdout.trim();
  return id ? run("docker", ["inspect", "-f", "{{.State.StartedAt}}", id]).stdout.trim() : "";
};
const toolContainers = (project, service) =>
  run("docker", ["ps", "-q", "--filter", `label=com.docker.compose.project=${project}`, "--filter", `label=com.docker.compose.service=${service}`])
    .stdout.trim().split(/\s+/).filter(Boolean);
const leftovers = (project) =>
  [
    ...run("docker", ["volume", "ls", "-q", "--filter", `label=com.docker.compose.project=${project}`]).stdout.trim().split(/\s+/),
    ...run("docker", ["ps", "-aq", "--filter", `label=com.docker.compose.project=${project}`]).stdout.trim().split(/\s+/),
  ].filter(Boolean);
const connectionLimit = () => sql(LIVE, "SELECT datconnlimit FROM pg_database WHERE datname = 'snapfix'");
const listing = () => tool("ls -1A /w/backups | sort").trim().split("\n").filter(Boolean);

/** The database as a restore must bring it back: every table's rows, and the catalog that protects them. */
const FINGERPRINT = String.raw`
SELECT format('SELECT %L, count(*), md5(coalesce(string_agg(x::text, E''\n'' ORDER BY x::text), '''')) FROM public.%I x', tablename, tablename)
  FROM pg_tables WHERE schemaname = 'public' ORDER BY tablename \gexec
SELECT relname, relkind, relrowsecurity, relforcerowsecurity, pg_get_userbyid(relowner), relacl::text FROM pg_class
  WHERE relnamespace = 'public'::regnamespace ORDER BY 1;
SELECT tablename, policyname, permissive, roles::text, cmd, qual, with_check FROM pg_policies ORDER BY 1, 2;
SELECT tgrelid::regclass::text, tgname, tgenabled, tgtype, tgfoid::regproc::text FROM pg_trigger WHERE NOT tgisinternal ORDER BY 1, 2;
SELECT pg_get_userbyid(defaclrole), defaclobjtype, defaclacl::text FROM pg_default_acl ORDER BY 1, 2;
SELECT nspname, pg_get_userbyid(nspowner), nspacl::text FROM pg_namespace WHERE nspname = 'public';
SELECT rolname, rolsuper, rolinherit, rolcreaterole, rolcreatedb, rolcanlogin, rolbypassrls FROM pg_roles
  WHERE rolname LIKE 'snapfix%' ORDER BY 1;
SELECT schemaname, sequencename, last_value FROM pg_sequences ORDER BY 1, 2;
SELECT proname, md5(prosrc) FROM pg_proc WHERE pronamespace = 'public'::regnamespace ORDER BY 1;
SELECT datconnlimit FROM pg_database WHERE datname = 'snapfix';
`;
const fingerprint = (project) => sql(project, FINGERPRINT);
const latestMigration = (project) => sql(project, "SELECT max(migration_id) FROM __ef_migrations_history");

// ---- Photos, as the API keeps them (ADR 0022) -----------------------------------------------------------------------

const PHOTO_ROOT = "/var/lib/snapfix/photos";
const LEGACY_STORE = "mcr.microsoft.com/azure-storage/azurite:3.38.0";

/** A photo in a new conversation of the shop: its row, and its file written as the API's own user. Returns its API path. */
let photoCount = 0;
function addPhoto(project, shop, bytes) {
  const address = `+1555010${String(photoCount++).padStart(4, "0")}`;
  const [customer, contact, conversation, message, photo] = Array.from({ length: 5 }, () => randomUUID());
  mustCompose(project, ["exec", "-T", "api", "sh", "-c",
    `umask 077 && mkdir -p ${PHOTO_ROOT}/${shop} && cat > ${PHOTO_ROOT}/${shop}/${photo}`], { input: bytes });
  sql(project, `
    BEGIN;
    INSERT INTO customers (id, tenant_id, created_at) VALUES ('${customer}', '${shop}', now());
    INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
    VALUES ('${contact}', '${shop}', '${customer}', 'Simulated', '${address}');
    INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('${conversation}', '${shop}', '${contact}', now());
    INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, received_at)
    VALUES ('${message}', '${shop}', '${conversation}', 'Simulated', 'Inbound', '${message}', now());
    INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
    VALUES ('${photo}', '${shop}', '${message}', 0, 'image/jpeg', 2, 1);
    COMMIT;`);
  return { path: `/api/conversations/${conversation}/photos/${photo}`, file: `${PHOTO_ROOT}/${shop}/${photo}` };
}

/** Each photo comes from the API intact, and its file and folder belong to the API's user alone. */
async function expectPhotos(project, browser, photos) {
  for (const [{ path, file }, bytes] of photos) {
    const response = await browser.request("GET", path);
    expect(response.status === 200 && response.bytes.equals(bytes), `The photo ${path} did not come back intact (${response.status}).`);
    const owners = mustCompose(project, ["exec", "-T", "api", "stat", "-c", "%u %a", file, file.slice(0, file.lastIndexOf("/"))]);
    expect(owners.trim().split(/\s+/).join(" ") === "1654 600 1654 700", `The photo's file is not the API's alone: ${owners.trim()}.`);
  }
}

// ---- Retention, written again here so that the tool's own is checked against it -----------------------------------------

function isoWeek(day) {
  const date = new Date(Date.UTC(+day.slice(0, 4), +day.slice(4, 6) - 1, +day.slice(6, 8)));
  date.setUTCDate(date.getUTCDate() - ((date.getUTCDay() + 6) % 7) + 3);
  const year = date.getUTCFullYear();
  const week = 1 + Math.floor((date - Date.UTC(year, 0, 1)) / 86_400_000 / 7);
  return `${year}-W${String(week).padStart(2, "0")}`;
}

function retentionDeletes(names, daily = 7, weekly = 4) {
  const sorted = [...new Set(names.filter((name) => NAME_RE.test(name)))].sort().reverse();
  if (sorted.length === 0) return [];
  const kept = new Set([sorted[0]]);
  const days = new Set();
  const weeks = new Set();
  for (const name of sorted) {
    const day = name.slice(8, 16);
    if (!days.has(day) && days.size < daily) { days.add(day); kept.add(name); }
    const week = isoWeek(day);
    if (!weeks.has(week) && weeks.size < weekly) { weeks.add(week); kept.add(name); }
  }
  return sorted.filter((name) => !kept.has(name)).sort();
}

const stamp = (date) => date.toISOString().replace(/[-:]/g, "").replace(/\.\d{3}Z$/, "Z");
const backupName = (date) => `snapfix-${stamp(date)}.age`;
const completeBackups = (files) => files.filter((f) => NAME_RE.test(f) && files.includes(`${f}.sha256`));

// ---- The checks -------------------------------------------------------------------------------------------------------

const report = checks();
// BACKUP_TEST_ONLY=<regex> runs only the matching checks (for mutation runs). Setup always runs.
const only = process.env.BACKUP_TEST_ONLY ? new RegExp(process.env.BACKUP_TEST_ONLY) : null;
const wanted = (name) => !only || only.test(name);
const check = (name, body) => (wanted(name) ? report.check(name, body) : Promise.resolve());

async function main() {
  for (const project of PROJECTS) compose(project, ["--profile", "tools", "down", "-v", "--remove-orphans"]);
  writeEnv("");
  console.log("Building the images…");
  mustCompose(LIVE, ["--profile", "tools", "build"]);

  const recipient = (name) => {
    const result = run("docker", ["run", "--rm", "-v", `${slash(join(work, `key-${name}`))}:/out`, TOOL_IMAGE, "keygen", "/out"]);
    expect(result.status === 0 && /^age1[0-9a-z]{58}$/.test(result.stdout.trim()), `keygen failed: ${result.stderr}`);
    return result.stdout.trim();
  };
  const [a, b] = [recipient("a"), recipient("b")];
  recipient("c");
  await check("keygen never overwrites an identity, and prints only the public key", async () => {
    const again = run("docker", ["run", "--rm", "-v", `${slash(join(work, "key-a"))}:/out`, TOOL_IMAGE, "keygen", "/out"]);
    expect(again.status !== 0 && /never overwritten/.test(again.stderr), "A second keygen did not refuse.");
    expect(!/AGE-SECRET-KEY/.test(again.stdout + again.stderr), "keygen printed a private key.");
  });
  writeEnv(`${a} ${b}`);

  console.log("Starting the production stack…");
  for (const command of ["init-ca", "issue", "signin-key"]) {
    mustCompose(LIVE, ["run", "--rm", "-T", "cert", command], { env: { SNAPFIX_CA_DIR: slash(folders.ca) } });
  }
  ca = readFileSync(join(folders.tls, "ca.crt"));
  mustCompose(LIVE, ["run", "--rm", "-T", "backup", "init-destination"]);
  // `up` never migrates (ADR 0017); a shop installs with the upgrade script, which scripts/upgrade-test.mjs tests.
  mustCompose(LIVE, ["run", "--rm", "-T", "migrate"]);
  // Before the API first prepares its photo folder, as an upgrade from the Azurite store backs up: an empty folder of a
  // database without photos. Made into an older Azurite backup below.
  const olderEnv = { SNAPFIX_BACKUP_DIR: slash(olderBackups) };
  mustCompose(LIVE, ["run", "--rm", "-T", "backup", "init-destination"], { env: olderEnv });
  const unprepared = mustCompose(LIVE, ["run", "--rm", "-T", "backup", "create"], { env: olderEnv }).trim().split("\n").pop();
  expect(NAME_RE.test(unprepared), `The backup before the API started is named ${unprepared}.`);
  // Made now: the older installation's backups below may retire this one (retention).
  tool(`set -e; t=$(mktemp -d); age -d -i /w/key-a/snapfix-backup-identity.txt /w/older-backups/${unprepared} | tar -xf - -C "$t"
    cd "$t"; sed -i 's|^photo_store=.*|photo_store=${LEGACY_STORE}|' manifest.txt
    mkdir -p photos/__blobstorage__; printf '{}' > photos/__azurite_db_blob__.json; printf 'x' > photos/__blobstorage__/blob
    sha256sum photos/__azurite_db_blob__.json photos/__blobstorage__/blob >> checksums.sha256
    tar -cf - manifest.txt checksums.sha256 database.dump photos | age -r ${a} > /w/bad/azurite-empty.age; chmod 0644 /w/bad/azurite-empty.age`);
mustCompose(LIVE, ["up", "-d", "--wait"]);

  // A shop: owner, staff, two services and two photos.
  const owner = { email: "owner@backup.test", password: strongPassword() };
  const staff = { email: "staff@backup.test", password: strongPassword() };
  const admin = (project, args, password, env) =>
    compose(project, ["run", "--rm", "--no-deps", "-T", "api", "admin", ...args], { input: `${password}\n`, env });
  /** A shop with an owner, a member of staff and two services; returns the shop's ID and the owner's browser. */
  async function makeShop(project, httpsPort, owner, staff, env) {
    const created = admin(project, ["create-shop", "--name", "Backup Repair", "--time-zone", "Europe/London", "--currency", "GBP",
      "--locale", "en-GB", "--owner-email", owner.email], owner.password, env);
    const id = /Created shop ([0-9a-f-]{36})/.exec(created.stdout)?.[1];
    expect(id, `create-shop failed: ${created.stderr}`);
    expect(admin(project, ["add-staff", "--shop", id, "--email", staff.email], staff.password, env).status === 0, "add-staff failed.");
    const browser = new Browser({ port: httpsPort, ca });
    expect((await browser.signIn(owner.email, owner.password)) === 200, "The owner could not sign in.");
    for (const [name, minutes] of [["Screen replacement", 60], ["Battery replacement", 45]]) {
      const response = await browser.write("POST", "/api/shop/services",
        { name, durationMinutes: minutes, priceMin: "49.90", priceMax: "89.90", currency: "GBP" });
      expect(response.status === 201, `Creating a service returned ${response.status}.`);
    }
    return { id, browser };
  }
  const { id: shopId, browser: liveBrowser } = await makeShop(LIVE, ports.live.https, owner, staff);
  const photos = [randomBytes(1_500_000), randomBytes(2_000)].map((bytes) => [addPhoto(LIVE, shopId, bytes), bytes]);
  await expectPhotos(LIVE, liveBrowser, photos);
  const before = fingerprint(LIVE);
  const liveStart = startedAt(LIVE);

  await check("a backup is refused before any downtime: no destination, or a private key given as recipient", async () => {
    let result = runScript(shells[0], "backup", { env: { SNAPFIX_BACKUP_DIR: slash(elsewhere) } });
    expect(result.status === 1 && /not set up, or not connected/.test(result.stderr), `Exit ${result.status}: ${result.stderr}`);
    const secret = `AGE-SECRET-KEY-1${"Q".repeat(58)}`;
    result = runScript(shells[0], "backup", { env: { SNAPFIX_BACKUP_RECIPIENTS: secret } });
    expect(result.status === 1 && /Never put a private key there/.test(result.stderr), `Exit ${result.status}: ${result.stderr}`);
    expect(!`${result.stdout}${result.stderr}`.includes(secret), "The refusal printed the key.");
    expect(startedAt(LIVE) === liveStart && running(LIVE, "api"), "The API was stopped or restarted.");
  });

  await check("retention keeps the newest of each of 7 days and 4 ISO weeks, and the newest of all", async () => {
    const cases = [
      [],
      ["snapfix-20261204T010000Z.age"],
      ["snapfix-20261204T010000Z.age", "snapfix-20261204T020000Z.age", "snapfix-20261203T010000Z.age", "junk.age"],
      // 2026-12-31 is in 2026-W53; 2027-01-04 starts 2027-W01.
      Array.from({ length: 30 }, (_, i) => backupName(new Date(Date.UTC(2027, 0, 20 - i, 2)))),
    ];
    for (const names of cases) {
      for (const [daily, weekly] of [[7, 4], [1, 0], [2, 3]]) {
        const result = run("docker", ["run", "--rm", "-e", `SNAPFIX_BACKUP_KEEP_DAILY=${daily}`,
          "-e", `SNAPFIX_BACKUP_KEEP_WEEKLY=${weekly}`, TOOL_IMAGE, "plan-retention", ...names]);
        const got = result.stdout.trim().split("\n").filter(Boolean).sort();
        const want = retentionDeletes(names, daily, weekly);
        expect(result.status === 0 && JSON.stringify(got) === JSON.stringify(want),
          `daily ${daily} weekly ${weekly}: deletes ${JSON.stringify(got)}, expected ${JSON.stringify(want)}.`);
      }
    }
    const invalid = run("docker", ["run", "--rm", "-e", "SNAPFIX_BACKUP_KEEP_DAILY=0", TOOL_IMAGE, "plan-retention", "x"]);
    expect(invalid.status !== 0, "A daily retention of 0 was accepted.");
  });

  // Forty days of earlier backups (two on one day), one without its checksum file (incomplete) and an unrelated file.
  const now = Date.now();
  const seeded = [];
  for (let day = 1; day <= 40; day += 1) seeded.push(backupName(new Date(now - day * 86_400_000)));
  seeded.push(backupName(new Date(now - 3 * 86_400_000 - 3_600_000)));
  tool([
    ...seeded.map((name) => `head -c 1024 /dev/urandom > /w/backups/${name} && echo x > /w/backups/${name}.sha256`),
    "head -c 1024 /dev/urandom > /w/backups/snapfix-20200101T000000Z.age",
    "echo keep > /w/backups/notes.txt",
  ].join(" && "));
  const seededListing = listing();

  /** Waits until the backup is at its test fault, then kills its container as a crash would. */
  async function killBackupAt(shell, fault, whileWaiting) {
    const script = startScript(shell, "backup", { env: { SNAPFIX_TEST_FAULT: `${fault}:hang` } });
    await until(() => toolContainers(LIVE, "backup").length > 0 && (fault !== "after-lock" || connectionLimit() === "0")
      && (fault !== "after-write" || listing().some((f) => f.endsWith(".partial"))), `the backup to reach ${fault}`);
    await whileWaiting?.();
    for (const id of toolContainers(LIVE, "backup")) run("docker", ["kill", id]);
    return script.done;
  }
  const afterwardsRunning = async () => {
    expect(running(LIVE, "api"), "SnapFix is not running again.");
    expect(connectionLimit() === "-1", `The database is still closed (connection limit ${connectionLimit()}).`);
    expect((await new Browser({ port: ports.live.https, ca }).signIn(owner.email, owner.password)) === 200,
      "The owner cannot sign in after the backup.");
  };

  await check("during a backup, the API is stopped and the database refuses the app's roles", async () => {
    const result = await killBackupAt(shells[0], "after-lock", async () => {
      expect(!running(LIVE, "api"), "The API kept running.");
      for (const [role, password] of [["snapfix_app", appPasswords.app], ["snapfix_migrator", appPasswords.migrator]]) {
        const attempt = compose(LIVE, ["exec", "-T", "-e", `PGPASSWORD=${password}`, "postgres", "psql", "-h", "127.0.0.1",
          "-U", role, "-d", "snapfix", "-c", "SELECT 1"]);
        expect(attempt.status !== 0 && /too many connections/.test(attempt.stderr), `${role} could connect during the backup.`);
      }
    });
    expect(result.status === 1, `A killed backup exited with ${result.status}.`);
    await afterwardsRunning();
    expect(JSON.stringify(listing()) === JSON.stringify(seededListing), "A killed backup changed the destination.");
  });

  await check("a failed backup deletes nothing and leaves SnapFix running", async () => {
    const result = runScript(shells[0], "backup", { env: { SNAPFIX_TEST_FAULT: "after-lock:fail" } });
    expect(result.status === 1, `Exit ${result.status}.`);
    await afterwardsRunning();
    expect(JSON.stringify(listing()) === JSON.stringify(seededListing), "A failed backup changed the destination.");
  });

  for (const shell of shells) {
    await check(`a backup through ${shell.name} interrupted with Ctrl+C deletes nothing, and SnapFix runs again`, async () => {
      const script = startScript(shell, "backup", { env: { SNAPFIX_TEST_FAULT: "after-lock:hang" } });
      await until(() => toolContainers(LIVE, "backup").length > 0 && connectionLimit() === "0", "the backup to close the database");
      script.interrupt();
      const result = await script.done;
      expect(result.status === 1, `An interrupted backup exited with ${result.status}:\n${result.output.slice(-1500)}`);
      await until(() => toolContainers(LIVE, "backup").length === 0, "the interrupted backup's container to end", 60_000);
      await afterwardsRunning();
      expect(JSON.stringify(listing()) === JSON.stringify(seededListing), "An interrupted backup changed the destination.");
    });
  }

  await check("a backup killed while writing leaves only its partial file, which the next backup removes", async () => {
    const result = await killBackupAt(shells[0], "after-write");
    expect(result.status === 1, `Exit ${result.status}.`);
    await afterwardsRunning();
    const files = listing();
    expect(files.filter((f) => f.endsWith(".partial")).length === 1, "No partial file was left.");
    expect(JSON.stringify(files.filter((f) => !f.endsWith(".partial"))) === JSON.stringify(seededListing),
      "A killed backup changed the earlier backups.");
  });

  let newest = "";
  for (const shell of shells) {
    await check(`a backup through ${shell.name} writes only ciphertext, keeps SnapFix's data, and applies retention`, async () => {
      const previous = listing();
      const result = runScript(shell, "backup");
      expect(result.status === 0, `Exit ${result.status}:\n${result.stderr}`);
      await afterwardsRunning();
      const files = listing();
      const added = files.filter((f) => NAME_RE.test(f) && !previous.includes(f));
      expect(added.length === 1 && files.includes(`${added[0]}.sha256`), `New backups: ${JSON.stringify(added)}.`);
      newest = added[0];
      expect(!files.some((f) => f.endsWith(".partial")), "A partial file is left.");
      const scan = tool(`head -c 21 /w/backups/${newest}; echo; grep -c -a -e PGDMP -e manifest.txt -e checksums.sha256 /w/backups/${newest} || true`);
      expect(scan.startsWith("age-encryption.org/v1\n") && scan.trim().endsWith("0"), "The backup holds plaintext.");
      const complete = completeBackups(previous).concat(newest);
      const want = complete.filter((f) => !retentionDeletes(complete).includes(f)).sort();
      const got = completeBackups(files).sort();
      expect(JSON.stringify(got) === JSON.stringify(want), `Kept ${JSON.stringify(got)}, expected ${JSON.stringify(want)}.`);
      expect(files.includes("snapfix-20200101T000000Z.age") && files.includes("notes.txt"),
        "Retention removed a file that is not a complete backup.");
      expect(fingerprint(LIVE) === before, "The backup changed the database.");
    });
  }
  if (only && !newest) return;
  expect(newest, "No backup was made; the restore checks cannot run.");
  const good = join(backups, newest);

  const refusals = [
    ["a wrong key", good, identity("c"), /made for another key/],
    ["a corrupted backup", join(bad, "corrupted.age"), identity("a"), /damaged or incomplete/],
    ["a truncated backup", join(bad, "truncated.age"), identity("a"), /damaged or incomplete/],
    ["a backup from a newer version", join(bad, "newer.age"), identity("a"), /made by a newer SnapFix/],
    ["a backup that records no database version", join(bad, "unversioned.age"), identity("a"), /does not record its database version/],
    ["another backup format", join(bad, "format2.age"), identity("a"), /format '2' is not supported/],
    ["another photo store", join(bad, "store.age"), identity("a"), /photo store \(someone-elses-store\) is not this installation's/],
    ["an older Azurite backup that records photos", join(bad, "azurite-photos.age"), identity("a"),
      /holds 2 photos in the older Azurite photo store.*Nothing was changed.*Older backups/s],
    ["a tampered photo", join(bad, "tampered.age"), identity("a"), /do not match its checksums/],
  ];
  const refusalName = (label) => `a restore refuses ${label}, and creates nothing`;
  // Made only when a refusal check runs, so that a mutation run of the other checks does not stop here.
  if (refusals.some(([label]) => wanted(refusalName(label)))) makeDamagedCopies();
  function makeDamagedCopies() {
  // Damaged and altered copies of the newest backup, made in the backup image (root owns the backups).
  const alter = (name, edit) => tool(`set -e; t=$(mktemp -d); age -d -i /w/key-a/snapfix-backup-identity.txt /w/backups/${newest} | tar -xf - -C "$t";
    cd "$t"; ${edit}; tar -cf - manifest.txt checksums.sha256 database.dump photos | age -r ${a} > /w/bad/${name}`);
  tool(`set -e; cp /w/backups/${newest} /w/bad/corrupted.age
    byte=$(dd if=/w/bad/corrupted.age bs=1 skip=4000 count=1 status=none | od -An -tu1 | tr -d ' ')
    printf "\\\\$(printf %o $(( (byte + 1) % 256 )))" | dd of=/w/bad/corrupted.age bs=1 seek=4000 conv=notrunc status=none
    head -c $(( $(stat -c %s /w/backups/${newest}) / 2 )) /w/backups/${newest} > /w/bad/truncated.age`);
  alter("newer.age", "sed -i 's/^latest_migration=.*/latest_migration=99991231235959_FromTheFuture/' manifest.txt");
  alter("unversioned.age", "sed -i 's/^latest_migration=.*/latest_migration=/' manifest.txt");
  alter("format2.age", "sed -i 's/^format=.*/format=2/' manifest.txt");
  alter("store.age", "sed -i 's/^photo_store=.*/photo_store=someone-elses-store/' manifest.txt");
  alter("azurite-photos.age", `sed -i 's|^photo_store=.*|photo_store=${LEGACY_STORE}|' manifest.txt`);
  alter("tampered.age", "f=$(find photos -type f -name '*' | sort | tail -n1); printf 'X' >> \"$f\"");
  tool("chmod 0644 /w/bad/*");
  }

  for (const [label, file, key, message] of refusals) {
    await check(refusalName(label), async () => {
      const result = runScript(shells[0], "restore", { options: restoreOptions(file, key, restored(1), ports.restored.http), env: restoreEnv });
      expect(result.status === 1 && message.test(result.stderr), `Exit ${result.status}:\n${result.stderr.slice(-600)}`);
      expect(leftovers(restored(1)).length === 0, `The refused restore left ${leftovers(restored(1)).join(", ")}.`);
    });
  }

  await check("a restore never writes into an existing installation", async () => {
    const result = runScript(shells[0], "restore", { options: restoreOptions(good, identity("a"), LIVE, ports.restored.http), env: restoreEnv });
    expect(result.status === 1 && /exists already/.test(result.stderr), `Exit ${result.status}: ${result.stderr}`);
    expect(running(LIVE, "api") && fingerprint(LIVE) === before, "The running installation changed.");
  });

  await check("the second recipient's key opens the backup too", async () => {
    const result = compose(restored(1), ["run", "--rm", "-T", "--no-deps", "-v", `${slash(good)}:/restore/backup.age:ro`,
      "-v", `${slash(identity("b"))}:/restore/identity:ro`, "restore-check", "verify"]);
    compose(restored(1), ["down", "--remove-orphans"]);
    expect(result.status === 0 && /^sha256=[0-9a-f]{64}$/m.test(result.stdout), `Exit ${result.status}: ${result.stderr}`);
    expect(leftovers(restored(1)).length === 0, "Checking a backup left something behind.");
  });

  for (const fault of ["after-photos", "after-database"]) {
    await check(`a restore that fails ${fault.replace("-", " ")} removes what it created`, async () => {
      const result = runScript(shells[0], "restore", { options: restoreOptions(good, identity("a"), restored(2), ports.restored.http),
        env: { ...restoreEnv, SNAPFIX_TEST_FAULT: `${fault}:fail` } });
      expect(result.status === 1, `Exit ${result.status}.`);
      expect(leftovers(restored(2)).length === 0, `The failed restore left ${leftovers(restored(2)).join(", ")}.`);
    });
  }

  for (const shell of shells) {
    await check(`a restore through ${shell.name} interrupted with Ctrl+C removes what it created, and nothing else`, async () => {
      const script = startScript(shell, "restore", { options: restoreOptions(good, identity("a"), restored(3), ports.restored.http),
        env: { ...restoreEnv, SNAPFIX_TEST_FAULT: "after-photos:hang" } });
      await until(() => toolContainers(restored(3), "restore").length > 0, "the restore to start");
      await sleep(3000);
      script.interrupt();
      const result = await script.done;
      expect(result.status === 1, `An interrupted restore exited with ${result.status}:\n${result.output.slice(-1500)}`);
      await until(() => leftovers(restored(3)).length === 0, "the interrupted restore to be removed", 60_000);
      expect(running(LIVE, "api") && fingerprint(LIVE) === before, "The running installation changed.");
    });
  }

  for (const [n, shell] of shells.entries()) {
    const target = restored(4 + n);
    await check(`a restore through ${shell.name} brings back the data, its protection, the photos and the accounts`, async () => {
      try {
        await restoreAndCompare(shell, target);
      } finally {
        compose(target, ["--profile", "tools", "down", "-v", "--remove-orphans"]);
      }
    });
  }

  async function restoreAndCompare(shell, target) {
      const result = runScript(shell, "restore", { options: restoreOptions(good, identity("a"), target, ports.restored.http), env: restoreEnv });
      expect(result.status === 0, `Exit ${result.status}:\n${result.stderr.slice(-1500)}`);
      expect(result.stderr.includes(`database version ${latest}.`), "The backup does not record the database's version.");
      const after = fingerprint(target);
      if (after !== before) {
        const a1 = before.split("\n");
        const b1 = after.split("\n");
        const diff = a1.filter((line) => !b1.includes(line)).slice(0, 5).concat(["--- restored:"], b1.filter((line) => !a1.includes(line)).slice(0, 5));
        throw new Error(`The restored database differs:\n${diff.join("\n")}`);
      }
      const browser = new Browser({ port: ports.restored.https, ca });
      expect((await browser.signIn(owner.email, owner.password)) === 200, "The owner cannot sign in.");
      await expectPhotos(target, browser, photos);
      expect((await new Browser({ port: ports.restored.https, ca }).signIn(staff.email, staff.password)) === 200, "Staff cannot sign in.");
      const services = await browser.request("GET", "/api/shop/services");
      expect(services.status === 200 && services.json?.length === 2, `The services did not come back (${services.status}).`);
      const oldCookie = new Browser({ port: ports.restored.https, ca });
      oldCookie.jar = new Map(liveBrowser.jar);
      expect((await oldCookie.request("GET", "/api/shop")).status === 401, "A sign-in from before the restore still works.");

      const asApp = (tenant) => sql(target, `SELECT set_config('app.tenant_id', '${tenant}', false) \\g /dev/null
        SET ROLE snapfix_app; SELECT count(*) FROM shop_profiles;`);
      expect(asApp(shopId) === "1" && asApp("00000000-0000-0000-0000-000000000001") === "0",
        "Row-level security does not hold for the app role.");
      for (const statement of ["DELETE FROM consent_events WHERE false", "DELETE FROM intake_revisions WHERE false",
        "TRUNCATE model_invocations"]) {
        const attempt = sqlResult(target, `${statement};`);
        expect(attempt.status !== 0 && /append-only/.test(attempt.stderr), `"${statement}" was allowed after the restore.`);
      }
  }

  // The previous database version: an installation whose migrations stop one short of this version's, with a shop in it.
  await check(`a backup from the previous database version (${previous}) is restored, migrated to ${latest}, and keeps its data`,
    async () => {
      try {
        await restoreOlder();
      } finally {
        for (const project of [OLDER, restored(6)]) compose(project, ["--profile", "tools", "down", "-v", "--remove-orphans"]);
      }
    });

  async function restoreOlder() {
    // The older installation uses the restored ports: no restored project is running now.
    const env = { ...restoreEnv, SNAPFIX_HTTP_PORT: String(ports.restored.http), SNAPFIX_HTTPS_PORT: String(ports.restored.https),
      SNAPFIX_BACKUP_DIR: slash(olderBackups) };
    // This version's API starts only on its own database version (ADR 0017): the shop is made at this version, and the
    // database is then taken back to the previous one by the migrator, as that version left it.
    const migrateTo = (target) => mustCompose(OLDER, ["run", "--rm", "-T", "--no-deps", "migrate", ...target, "--connection",
      `Host=postgres;Database=snapfix;Username=snapfix_migrator;Password=${appPasswords.migrator};GSS Encryption Mode=Disable`],
    { env });
    mustCompose(OLDER, ["up", "-d", "--wait", "postgres"], { env });
    migrateTo([]);
    mustCompose(OLDER, ["up", "-d", "--wait", "--no-deps", "api"], { env });
    const oldOwner = { email: "owner@older.test", password: strongPassword() };
    const oldStaff = { email: "staff@older.test", password: strongPassword() };
    const { id } = await makeShop(OLDER, ports.restored.https, oldOwner, oldStaff, env);
    const photoBytes = randomBytes(300_000);
    const photo = [addPhoto(OLDER, id, photoBytes), photoBytes];
    mustCompose(OLDER, ["stop", "api"], { env });
    migrateTo([previous]);
    expect(latestMigration(OLDER) === previous, `The older installation is at ${latestMigration(OLDER)}.`);
    // Every table's rows, as the previous version's columns hold them. A migration may add columns, which changes a whole
    // row's text without losing anything; every value the previous version stored must come back unchanged.
    const oldColumns = sql(OLDER, String.raw`
      SELECT c.table_name, quote_ident(c.table_name),
        string_agg(quote_ident(c.column_name), ',' ORDER BY c.ordinal_position)
      FROM information_schema.columns c JOIN pg_tables t ON t.schemaname = c.table_schema AND t.tablename = c.table_name
      WHERE c.table_schema = 'public' AND c.table_name <> '__ef_migrations_history'
      GROUP BY c.table_name ORDER BY c.table_name`).split("\n").map((line) => line.split("|"));
    expect(oldColumns.some(([table]) => table === "users"), "The previous version's columns were not read.");
    const ROWS = oldColumns.map(([table, quoted, columns]) =>
      `SELECT '${table}', count(*), md5(coalesce(string_agg(ROW(${columns})::text, E'\\n' ORDER BY ROW(${columns})::text), '')) ` +
      `FROM public.${quoted};`).join("\n");
    const rows = (project) => sql(project, ROWS);
    const oldRows = rows(OLDER).split("\n");

    mustCompose(OLDER, ["run", "--rm", "-T", "backup", "init-destination"], { env });
    const made = mustCompose(OLDER, ["run", "--rm", "-T", "backup", "create"], { env }).trim().split("\n").pop();
    expect(NAME_RE.test(made), `The older installation's backup is named ${made}.`);
    compose(OLDER, ["--profile", "tools", "down", "-v", "--remove-orphans"], { env });

    const result = runScript(shells[0], "restore",
      { options: restoreOptions(join(olderBackups, made), identity("a"), restored(6), ports.restored.http), env: restoreEnv });
    expect(result.status === 0 && result.stderr.includes(`database version ${previous}`),
      `Exit ${result.status}:\n${result.stderr.slice(-1500)}`);
    expect(latestMigration(restored(6)) === latest, `The restored database is at ${latestMigration(restored(6))}, not ${latest}.`);
    const newRows = rows(restored(6));
    const lost = oldRows.filter((line) => !newRows.split("\n").includes(line));
    expect(lost.length === 0, `Rows changed in the migrated restore: ${lost.map((line) => line.split("|")[0]).join(", ")}.`);
    // Roles, grants, row-level security, policies, triggers and functions: as in an installation made by this version.
    const catalog = (project) => sql(project, FINGERPRINT.split("\n").filter((_, i) => i >= 3 && i !== 11).join("\n"));
    expect(catalog(restored(6)) === catalog(LIVE), "The migrated restore's protection differs from a current installation's.");
    const browser = new Browser({ port: ports.restored.https, ca });
    expect((await browser.signIn(oldOwner.email, oldOwner.password)) === 200, "The owner cannot sign in after the migrated restore.");
    expect((await new Browser({ port: ports.restored.https, ca }).signIn(oldStaff.email, oldStaff.password)) === 200,
      "Staff cannot sign in after the migrated restore.");
    const services = await browser.request("GET", "/api/shop/services");
    expect(services.status === 200 && services.json?.length === 2, `The services did not come back (${services.status}).`);
    await expectPhotos(restored(6), browser, [photo]);
  }

  // An installation from before ADR 0022 without photos: its backup, of the Azurite store, restores into this version.
  await check("an older Azurite backup without photos restores, and none of its store's files are written", async () => {
    try {
      const result = runScript(shells[0], "restore",
        { options: restoreOptions(join(bad, "azurite-empty.age"), identity("a"), restored(7), ports.restored.http), env: restoreEnv });
      expect(result.status === 0 && /older Azurite photo store and records no photos/.test(result.stderr),
        `Exit ${result.status}:
${result.stderr.slice(-1500)}`);
      const folder = mustCompose(restored(7), ["exec", "-T", "api", "ls", "-A", PHOTO_ROOT]).trim();
      expect(folder === ".snapfix-photo-store", `The restored photo folder holds: ${folder}.`);
    } finally {
      compose(restored(7), ["--profile", "tools", "down", "-v", "--remove-orphans"]);
    }
  });

  await check("the running installation is unchanged by every backup and restore", async () => {
    expect(fingerprint(LIVE) === before, "The installation's database changed.");
    const browser = new Browser({ port: ports.live.https, ca });
    expect((await browser.signIn(owner.email, owner.password)) === 200, "The owner cannot sign in.");
    await expectPhotos(LIVE, browser, photos);
  });
}

try {
  await main();
} catch (error) {
  report.fail();
  console.log(`FAIL setup\n     ${error.message ?? error}`);
} finally {
  if (report.failures > 0) {
    console.log("\n--- API log ---");
    console.log(compose(LIVE, ["logs", "--no-color", "--tail", "100", "api"]).stdout);
  }
  if (process.env.KEEP_BACKUP_TEST !== "1") {
    for (const project of PROJECTS) compose(project, ["--profile", "tools", "down", "-v", "--remove-orphans"]);
    try { tool("rm -rf /w/backups/* /w/bad/* /w/key-a/* /w/key-b/* /w/key-c/* /w/ca/* /w/tls/* /w/tls/.issue.*"); } catch { /* the image may not exist */ }
    rmSync(work, { recursive: true, force: true });
  }
}

console.log(report.failures === 0 ? "\nBackup and restore test passed." : `\n${report.failures} check(s) failed.`);
process.exit(report.failures === 0 ? 0 : 1);
