#!/usr/bin/env node
// Upgrade test (M6 Part B, ADR 0017): the production stack in a throwaway Compose project, installed and upgraded through the
// same host scripts a shop runs. "This version" is the repository; "the next version" is a copy of it with two more
// migrations, which add a column each and fail or wait when the test asks them to. Every project it uses is named
// snapfix-upgrade-test*, and all of them, with their volumes, are removed at the end. It re-tags the snapfix/*:local images, as
// the other production tests rebuild them, and removes the tags it made.
//
//   node scripts/upgrade-test.mjs      (needs Docker and git; on Linux also bash with flock, and pwsh; on Windows PowerShell)
//   UPGRADE_TEST_ONLY=<regex>          runs only the checks whose names match; KEEP_UPGRADE_TEST=1 keeps everything
//
// It checks that:
// - `up` never migrates: on a new installation and after the next version is built, the API refuses to start and the
//   database is unchanged. The upgrade script installs a new installation; run again, it backs up and changes no data;
// - while an upgrade runs, a backup, a restore and another upgrade are refused (bash and PowerShell exclude each other);
// - interrupted with Ctrl+C before or after its backup, or during the migration (through every shell), or with a failing
//   migration, an upgrade leaves the database as it was and the previous version running, with the same sign-ins;
// - between the backup and the migration, the API is stopped and the database refuses the app's role;
// - interrupted after the migration, or when the new version fails its health check, an upgrade stops with SnapFix not
//   running, never starts the previous version, and finishes when run again;
// - a migration that fails part-way leaves SnapFix stopped and the database closed to the app; the previous version refuses
//   it; the documented rollback (the previous images and the backup taken before the upgrade) brings back the previous
//   version with the same data, and running the upgrade again finishes it;
// - a successful upgrade runs exactly the images it built, even when snapfix/*:local is re-tagged during it, and keeps the
//   sign-ins (Data Protection keys), the HTTPS certificate, the env file and the data;
// - afterwards, the previous version's upgrade script refuses to downgrade, and the previous API refuses to start;
// - when `up --wait` reports success without a healthy service (Compose before 5.6), neither an installation nor an upgrade
//   is reported done, and the previous version is said to run again only once it is healthy (through every shell);
// - from the last release that kept photos in Azurite (ADR 0022): an installation with photos is refused before anything
//   stops (through every shell); interrupted, the previous release runs again with its Azurite store (through every shell);
//   an upgrade without photos backs up with the previous release's tool, removes the Azurite container, keeps its volume and
//   runs this version, with this version's definition of the database; and that backup restores with the previous release's
//   own scripts and images (the rollback). An upgrade refused before anything stops never recreates or restarts the
//   database's container, although the releases define it differently (through every shell).
import { createHash, randomBytes, randomUUID } from "node:crypto";
import { copyFileSync, existsSync, mkdirSync, mkdtempSync, readdirSync, readFileSync, renameSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { delimiter, dirname, join } from "node:path";
import { fileURLToPath } from "node:url";
import { hostScripts, shells, until } from "./lib/host-scripts.mjs";
import { Browser, certificateFolders, checks, expect, run, SHOP_HOST, strongPassword } from "./lib/production-test.mjs";

const PROJECT = "snapfix-upgrade-test";
const ROLLBACK = `${PROJECT}-rollback`;
const RESTORE_REFUSED = `${PROJECT}-refused`;
const LEGACY = `${PROJECT}-azurite`;
const LEGACY_ROLLBACK = `${LEGACY}-rollback`;
const UNHEALTHY = `${PROJECT}-unhealthy`;
const PROJECTS = [PROJECT, ROLLBACK, RESTORE_REFUSED, UNHEALTHY];
// The last release that kept photos in Azurite (before ADR 0022), and its photo store's image.
const AZURITE_RELEASE = "6506b1d816ff34b31b614c2f9b40414fd6b7c21d";
const AZURITE_STORE = "mcr.microsoft.com/azure-storage/azurite:3.38.0";
const IMAGES = ["api", "migrator", "backup"];
const CURRENT_TAG = "upgrade-test-current";
const NEXT_TAG = "upgrade-test-next";

const root = fileURLToPath(new URL("..", import.meta.url));
const work = mkdtempSync(join(tmpdir(), "snapfix-upgrade-test-"));
const next = join(work, "next");
const slash = (path) => path.replaceAll("\\", "/");
const ports = { http: 18280, https: 18643, rollbackHttp: 18281, rollbackHttps: 18644, legacyHttp: 18282, legacyHttps: 18645,
  unhealthyHttp: 18283, unhealthyHttps: 18646 };

const migrationsDir = ["src", "SnapFix.Api", "Infrastructure", "Persistence", "Migrations"];
const currentMigrations = readdirSync(join(root, ...migrationsDir))
  .map((file) => /^(\d{14}_[A-Za-z0-9]+)\.cs$/.exec(file)?.[1]).filter(Boolean).sort();
const currentLatest = currentMigrations.at(-1);
const FIRST = "29990101000001_UpgradeTestFirst";
const SECOND = "29990101000002_UpgradeTestSecond";

// ---- Setup: the shop's secrets and folders ---------------------------------------------------------------------------

const folders = certificateFolders(work);
let ca;
const backups = join(work, "backups");
const keyDir = join(work, "key");
for (const dir of [backups, keyDir]) mkdirSync(dir);
const identity = join(keyDir, "snapfix-backup-identity.txt");
const envFile = join(work, "upgrade.env");
const passwords = { postgres: strongPassword(), migrator: strongPassword(), app: strongPassword(), signin: strongPassword() };
const account = "upgradetestphotos";
const writeEnv = (recipient) => writeFileSync(envFile, [
  `SNAPFIX_PROJECT=${PROJECT}`,
  `POSTGRES_PASSWORD=${passwords.postgres}`,
  `SNAPFIX_MIGRATOR_PASSWORD=${passwords.migrator}`,
  `SNAPFIX_APP_PASSWORD=${passwords.app}`,
  `SNAPFIX_HOSTNAME=${SHOP_HOST}`,
  "SNAPFIX_LAN_IP=127.0.0.1",
  `STORAGE_ACCOUNT_NAME=${account}`,
  `STORAGE_ACCOUNT_KEY=${randomBytes(64).toString("base64")}`,
  `STORAGE_PUBLIC_ENDPOINT=https://localhost:10443/${account}`,
  `SNAPFIX_HTTP_PORT=${ports.http}`,
  `SNAPFIX_HTTPS_PORT=${ports.https}`,
  `SNAPFIX_TLS_DIR=${slash(folders.tls)}`,
  `SNAPFIX_SIGNIN_KEY_PASSWORD=${passwords.signin}`,
  `SNAPFIX_BACKUP_DIR=${slash(backups)}`,
  `SNAPFIX_BACKUP_RECIPIENTS=${recipient}`,
  "",
].join("\n"));

// Compose as the shop's scripts call it: docker-compose.prod.yml of the version's own folder.
const baseEnv = { COMPOSE_FILE: "docker-compose.prod.yml", SNAPFIX_ENV_FILE: envFile };
function compose(args, { project = PROJECT, from = root, tag = "local", input, env } = {}) {
  return run("docker", ["compose", "--env-file", envFile, "-p", project, ...args],
    { cwd: from, input, env: { ...baseEnv, SNAPFIX_IMAGE_TAG: tag, ...env } });
}
function mustCompose(args, options) {
  const result = compose(args, options);
  if (result.status !== 0) {
    throw new Error(`docker compose ${args.join(" ")} failed (${result.status}):\n${result.stdout}\n${result.stderr}`);
  }
  return result.stdout;
}
const psql = (query, project = PROJECT) =>
  compose(["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-X", "-qAt", "-v", "ON_ERROR_STOP=1", "-f", "-"],
    { project, input: query });
function sql(query, project = PROJECT) {
  const result = psql(query, project);
  if (result.status !== 0) throw new Error(`SQL failed: ${result.stderr}`);
  return result.stdout.trim();
}
/** Runs a shell command in the backup image, with the test's work directory at /w. For files that root owns. */
function tool(script) {
  const result = run("docker", ["run", "--rm", "-v", `${slash(work)}:/w`, "--entrypoint", "bash", `snapfix/backup:${CURRENT_TAG}`, "-c", script]);
  if (result.status !== 0) throw new Error(`tool failed (${result.status}): ${result.stderr}`);
  return result.stdout;
}

const scripts = hostScripts({ root, work, env: baseEnv });
const mark = join(work, "fault.mark");
const thisVersion = (shell, options) => scripts.runScript(shell, "upgrade/upgrade", options);
const nextVersion = (shell, options) => scripts.runScript(shell, "upgrade/upgrade", { ...options, from: next });
// Scripts started in the background. Whatever a check ends with, none is left running: it would hold the lock.
const started = new Set();
const startNext = (shell, fault, options = {}) => {
  rmSync(mark, { force: true });
  const script = scripts.startScript(shell, "upgrade/upgrade",
    { ...options, from: next, env: { SNAPFIX_TEST_FAULT: fault, SNAPFIX_TEST_FAULT_MARK: mark, ...options.env } });
  script.done.then(() => started.delete(script));
  started.add(script);
  return script;
};
async function stopStarted() {
  for (const script of [...started]) {
    rmSync(mark, { force: true });
    script.interrupt();
    await script.done;
  }
}
const output = (result) => `${result.stdout ?? ""}${result.stderr ?? ""}${result.output ?? ""}`;
const describe = (result) => `exit ${result.status}:\n${output(result).slice(-2500)}`;

// ---- The next version: this one with two more migrations --------------------------------------------------------------

/**
 * A migration that adds a column, then fails or waits when the migrator's role carries the setting upgrade_test.fault
 * ("fail-first", "slow-second", ...). The setting is the test's, made with ALTER ROLE; nothing of it is in the schema.
 */
const migration = (id, name, column) => `using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SnapFix.Api.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    [DbContext(typeof(AppDbContext))]
    [Migration("${id}")]
    public partial class ${name} : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE tenants ADD COLUMN ${column} boolean;");
            migrationBuilder.Sql("""
                DO $$ BEGIN
                  IF current_setting('upgrade_test.fault', true) = 'slow-${column.split("_").pop()}' THEN PERFORM pg_sleep(600); END IF;
                  IF current_setting('upgrade_test.fault', true) = 'fail-${column.split("_").pop()}' THEN
                    RAISE EXCEPTION 'upgrade test: this migration fails';
                  END IF;
                END $$;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("ALTER TABLE tenants DROP COLUMN ${column};");
        }
    }
}
`;

function makeNextVersion() {
  const files = run("git", ["ls-files", "-z", "--cached", "--others", "--exclude-standard"], { cwd: root });
  expect(files.status === 0, `git ls-files failed: ${files.stderr}`);
  for (const file of files.stdout.split("\0").filter(Boolean)) {
    const source = join(root, file);
    if (!existsSync(source)) continue; // deleted in the working tree
    mkdirSync(dirname(join(next, file)), { recursive: true });
    copyFileSync(source, join(next, file));
  }
  writeFileSync(join(next, ...migrationsDir, `${FIRST}.cs`), migration(FIRST, "UpgradeTestFirst", "upgrade_test_first"));
  writeFileSync(join(next, ...migrationsDir, `${SECOND}.cs`), migration(SECOND, "UpgradeTestSecond", "upgrade_test_second"));
}

// ---- Observations -----------------------------------------------------------------------------------------------------

const imageId = (ref) => run("docker", ["image", "inspect", "-f", "{{.Id}}", ref]).stdout.trim();
const apiContainer = () => compose(["ps", "-aq", "api"]).stdout.trim();
const apiImage = () => (apiContainer() ? run("docker", ["inspect", "-f", "{{.Image}}", apiContainer()]).stdout.trim() : "");
const apiRunning = () => compose(["ps", "-q", "--status", "running", "api"]).stdout.trim() !== "";
const startedAt = () => (apiContainer() ? run("docker", ["inspect", "-f", "{{.State.StartedAt}}", apiContainer()]).stdout.trim() : "");
const latest = (project = PROJECT) => sql("SELECT max(migration_id) FROM __ef_migrations_history", project);
const appBlocked = () => sql("SELECT rolconnlimit FROM pg_roles WHERE rolname = 'snapfix_app'") === "0";
const hasColumn = (column) => sql(`SELECT count(*) FROM information_schema.columns WHERE table_name = 'tenants' AND column_name = '${column}'`) === "1";

/**
 * Starts the API (`up -d` with these arguments) and watches it until it has refused: its version gate ended it, and Docker
 * restarted it. Until then it must never listen, answer HTTP or become healthy. Returns why it did not refuse, or null.
 * Not `up --wait`: Compose before docker/compose 06f4f9d6 (August 2026; CI's 5.1.3 among them) may exit 0 when its wait
 * times out, so that exit status cannot prove a refusal. With the database closed to the app, the gate gives up after 60 s.
 */
async function apiRefuses({ up = ["--no-deps", "api"], from, tag, timeoutMs = 150_000 } = {}) {
  mustCompose(["up", "-d", ...up], { from, tag });
  const id = apiContainer();
  const state = () => {
    const [status, restarts, startedAt, health] = run("docker", ["inspect", "-f",
      "{{.State.Status}} {{.RestartCount}} {{.State.StartedAt}} {{if .State.Health}}{{.State.Health.Status}}{{end}}", id])
      .stdout.trim().split(" ");
    return { status, restarts: Number(restarts), startedAt, health };
  };
  const first = state();
  // Only this start's lines: the same container ran this version before the upgrade.
  const logs = () => output(run("docker", ["logs", "--since", first.startedAt, id]));
  const end = Date.now() + timeoutMs;
  while (Date.now() < end) {
    try {
      const response = await fetch(`http://127.0.0.1:${ports.http}/health/ready`, { signal: AbortSignal.timeout(1000) });
      return `it answered HTTP (${response.status} from /health/ready)`;
    } catch { /* nothing listens, as it should be */ }
    const now = state();
    if (now.health === "healthy") return "it became healthy";
    if (/Now listening on/.test(logs())) return "it listened";
    if (now.restarts > first.restarts || now.startedAt !== first.startedAt || now.status === "exited") {
      return /Unhandled exception\.[\s\S]*DatabaseVersionGate/.test(logs())
        ? null : `it ended, but not in its version gate:\n${logs().slice(-2000)}`;
    }
    await new Promise((resolve) => setTimeout(resolve, 500));
  }
  return `it neither refused nor started within ${timeoutMs / 1000} s`;
}

const setFault = (fault) => sql(fault
  ? `ALTER ROLE snapfix_migrator SET upgrade_test.fault = '${fault}'`
  : "ALTER ROLE snapfix_migrator RESET upgrade_test.fault");
const appConnects = () => compose(["exec", "-T", "-e", `PGPASSWORD=${passwords.app}`, "postgres", "psql", "-h", "127.0.0.1",
  "-U", "snapfix_app", "-d", "snapfix", "-X", "-qAt", "-c", "SELECT 1"]).status === 0;
const backupFiles = () => tool("ls -1 /w/backups").split("\n").filter((name) => /^snapfix-.*\.age$/.test(name));
const sha256 = (file) => createHash("sha256").update(readFileSync(file)).digest("hex");
const migrating = () => sql(`SELECT count(*) FROM pg_stat_activity
  WHERE usename = 'snapfix_migrator' AND state = 'active' AND query LIKE '%pg_sleep%'`) !== "0";

/** The shop's data, without the columns the next version adds. */
const DATA = ["tenants", "users", "user_roles", "shop_profiles", "services"].map((table) =>
  `SELECT '${table}', count(*), md5(coalesce(string_agg(r, E'\\n' ORDER BY r), '')) FROM
     (SELECT (to_jsonb(x) - 'upgrade_test_first' - 'upgrade_test_second')::text AS r FROM public.${table} x) t;`).join("\n");
const data = (project = PROJECT) => sql(DATA, project);

let browser; // the owner, signed in on this version before any upgrade
const signedIn = async () => (await browser.request("GET", "/api/shop/services")).status === 200;

/** Whether the previous version runs again as it was: its image, the database's version and data, and the sign-in. */
async function previousRunsAsBefore(before) {
  expect(apiRunning(), "The API is not running.");
  expect(apiImage() === imageId(`snapfix/api:${CURRENT_TAG}`), "The API does not run the previous version.");
  expect(latest() === currentLatest, `The database is at ${latest()}.`);
  expect(!hasColumn("upgrade_test_first"), "The first migration's column was left behind.");
  expect(!appBlocked(), "The database is still closed to the app.");
  expect(imageId("snapfix/api:local") === imageId(`snapfix/api:${CURRENT_TAG}`), "snapfix/api:local is not the previous version.");
  expect(data() === before, "The shop's data changed.");
  expect(await signedIn(), "The owner's sign-in from before does not work.");
}

/** "This version" is the images this version's upgrade script installed: two builds of one source may differ. */
function thisVersionIsLocal() {
  for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:local`, `snapfix/${image}:${CURRENT_TAG}`]);
}

/** Brings the installation back to this version, as it was after installation, for the next check. Test only. */
function backToThisVersion() {
  setFault(null);
  compose(["stop", "api"]);
  mustCompose(["run", "--rm", "-T", "--no-deps", "migrate", currentLatest, "--connection",
    `Host=postgres;Database=snapfix;Username=snapfix_migrator;Password=${passwords.migrator};GSS Encryption Mode=Disable`],
  { from: next, tag: NEXT_TAG });
  for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:${CURRENT_TAG}`, `snapfix/${image}:local`]);
  sql("ALTER ROLE snapfix_app CONNECTION LIMIT -1");
  mustCompose(["up", "-d", "--wait", "--no-deps", "api"]);
  expect(latest() === currentLatest, `Could not go back to this version: the database is at ${latest()}.`);
}

// ---- The checks -------------------------------------------------------------------------------------------------------

const report = checks();
const only = process.env.UPGRADE_TEST_ONLY ? new RegExp(process.env.UPGRADE_TEST_ONLY) : null;
const check = (name, body) => (!only || only.test(name)
  ? report.check(name, async () => { try { await body(); } finally { await stopStarted(); } })
  : Promise.resolve());

async function main() {
  for (const project of PROJECTS) compose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project });
  writeEnv("");
  console.log("Building this version…");
  mustCompose(["--profile", "tools", "build"]);
  for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:local`, `snapfix/${image}:${CURRENT_TAG}`]);
  console.log("Building the next version…");
  makeNextVersion();
  mustCompose(["--profile", "tools", "build"], { from: next, tag: NEXT_TAG });
  const nextApi = imageId(`snapfix/api:${NEXT_TAG}`);
  expect(nextApi && nextApi !== imageId(`snapfix/api:${CURRENT_TAG}`), "The next version's image is not a different one.");

  const keygen = run("docker", ["run", "--rm", "-v", `${slash(keyDir)}:/out`, `snapfix/backup:${CURRENT_TAG}`, "keygen", "/out"]);
  expect(keygen.status === 0, `keygen failed: ${keygen.stderr}`);
  writeEnv(keygen.stdout.trim());
  for (const command of ["init-ca", "issue"]) {
    mustCompose(["run", "--rm", "-T", "cert", command], { env: { SNAPFIX_CA_DIR: slash(folders.ca) } });
  }
  ca = readFileSync(join(folders.tls, "ca.crt"));
  mustCompose(["run", "--rm", "-T", "backup", "init-destination"]);
  const shell = shells[0];

  await check("on a new installation, `up` does not migrate and the API refuses to start", async () => {
    const notRefused = await apiRefuses({ up: [] });
    expect(notRefused === null, `The stack started on an empty database: ${notRefused}.`);
    const logs = compose(["logs", "--no-color", "api"]).stdout;
    expect(/Install with the upgrade script/.test(logs), `The API's refusal: ${logs.slice(-1500)}`);
    expect(sql("SELECT count(*) FROM pg_tables WHERE schemaname = 'public'") === "0", "Something created tables.");
    compose(["rm", "-sf", "api"]);
  });

  await check(`the upgrade script through ${shell.name} installs a new installation`, async () => {
    const result = thisVersion(shell);
    expect(result.status === 0 && /Installed/.test(result.stderr), describe(result));
    expect(latest() === currentLatest, `The database is at ${latest()}.`);
    expect(apiRunning() && apiImage() === imageId("snapfix/api:local"), "The API does not run snapfix/api:local.");
    thisVersionIsLocal();
  });

  // `up` without its wait reports success as soon as the containers start, as `up --wait` of Compose before 5.6 does when its
  // wait times out; a host name the certificate is not made for keeps the API from ever becoming healthy.
  const neverHealthy = { SNAPFIX_TEST_COMPOSE_WAIT: "skip", SNAPFIX_HOSTNAME: "elsewhere.home.arpa" };

  await check("a new installation that never becomes healthy is not reported as installed, through every shell", async () => {
    // Another project on this computer, with ports of its own.
    const env = { ...neverHealthy, SNAPFIX_PROJECT: UNHEALTHY, SNAPFIX_HTTP_PORT: `${ports.unhealthyHttp}`,
      SNAPFIX_HTTPS_PORT: `${ports.unhealthyHttps}` };
    try {
      for (const sh of shells) {
        compose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project: UNHEALTHY });
        const result = thisVersion(sh, { env });
        expect(result.status === 1 && /Installation FAILED: SnapFix did not start/.test(output(result))
          && !/Installed\./.test(output(result)), `${sh.name}: ${describe(result)}`);
      }
    } finally {
      compose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project: UNHEALTHY });
      for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:${CURRENT_TAG}`, `snapfix/${image}:local`]);
    }
    expect(apiRunning() && apiImage() === imageId(`snapfix/api:${CURRENT_TAG}`), "The installation under test changed.");
  });

  // A shop: its owner signed in, staff, a service.
  const owner = { email: "owner@upgrade.test", password: strongPassword() };
  const admin = (args, password) =>
    compose(["run", "--rm", "--no-deps", "-T", "api", "admin", ...args], { input: `${password}\n` });
  const created = admin(["create-shop", "--name", "Upgrade Repair", "--time-zone", "Europe/London", "--currency", "GBP",
    "--locale", "en-GB", "--owner-email", owner.email], owner.password);
  const shopId = /Created shop ([0-9a-f-]{36})/.exec(created.stdout)?.[1];
  expect(shopId, `create-shop failed: ${created.stderr}`);
  expect(admin(["add-staff", "--shop", shopId, "--email", "staff@upgrade.test"], strongPassword()).status === 0, "add-staff failed.");
  browser = new Browser({ port: ports.https, ca });
  expect((await browser.signIn(owner.email, owner.password)) === 200, "The owner could not sign in.");
  const service = await browser.write("POST", "/api/shop/services",
    { name: "Screen replacement", durationMinutes: 60, priceMin: "49.90", priceMax: "89.90", currency: "GBP" });
  expect(service.status === 201, `Creating a service returned ${service.status}.`);
  const before = data();
  const certificate = (await browser.request("GET", "/api/shop/services")).fingerprint;
  const envHash = sha256(envFile);
  const tlsHash = ["server.crt", "server.key", "ca.crt"].map((file) => tool(`sha256sum /w/tls/${file}`)).join("");

  await check("the upgrade script run again at the same version takes a backup, and changes no data or sign-in", async () => {
    const taken = new Set(backupFiles());
    const result = thisVersion(shell);
    expect(result.status === 0 && /Upgraded/.test(result.stderr), describe(result));
    expect(backupFiles().some((name) => !taken.has(name)), "No backup was taken."); // retention may remove older ones
    expect(apiRunning() && apiImage() === imageId("snapfix/api:local"), "The API does not run snapfix/api:local.");
    expect(latest() === currentLatest && data() === before && !appBlocked(), "The database changed.");
    expect(await signedIn(), "The owner's sign-in from before does not work.");
    thisVersionIsLocal();
  });

  await check("an ordinary start of the next version refuses, and does not migrate", async () => {
    const notRefused = await apiRefuses({ from: next, tag: NEXT_TAG });
    expect(notRefused === null, `The next version started on the previous version's database: ${notRefused}.`);
    const logs = compose(["logs", "--no-color", "api"]).stdout;
    expect(/Run the upgrade script/.test(logs), `The API's refusal: ${logs.slice(-1500)}`);
    expect(latest() === currentLatest && !hasColumn("upgrade_test_first"), "The database was migrated.");
    mustCompose(["up", "-d", "--wait", "--no-deps", "api"]);
    expect(await signedIn(), "The owner's sign-in does not work after the previous version started again.");
  });

  await check("while an upgrade runs, backups, restores and upgrades are refused; interrupted before its backup, nothing changes",
    async () => {
      const script = startNext(shell, "before-backup:hang");
      await until(() => existsSync(mark), "the upgrade to reach its backup");
      expect(!apiRunning(), "The API kept running.");
      // The lock is the computer's, not the env file's folder's: a copy of the env file elsewhere, used from another
      // checkout against the same installation, is refused too.
      const elsewhere = join(work, "elsewhere");
      mkdirSync(elsewhere, { recursive: true });
      const copiedEnv = join(elsewhere, ".env.production");
      copyFileSync(envFile, copiedEnv);
      const backupsBefore = readdirSync(backups).join();
      for (const other of shells) {
        const refused = [
          scripts.runScript(other, "backup/backup"),
          scripts.runScript(other, "backup/backup", { env: { SNAPFIX_ENV_FILE: copiedEnv } }),
          scripts.runScript(other, "upgrade/upgrade", { env: { SNAPFIX_ENV_FILE: copiedEnv } }),
          scripts.runScript(other, "backup/restore", { options: { backup: envFile, identity, project: RESTORE_REFUSED } }),
          scripts.runScript(other, "upgrade/upgrade"),
        ];
        for (const result of refused) {
          expect(result.status === 1 && /another SnapFix backup, restore or upgrade is running/.test(result.stderr),
            `${other.name}: ${describe(result)}`);
        }
      }
      expect(compose(["ps", "-aq"], { project: RESTORE_REFUSED }).stdout.trim() === "", "The refused restore created something.");
      expect(readdirSync(backups).join() === backupsBefore, "A refused backup wrote to the backup folder.");
      script.interrupt();
      const result = await script.done;
      expect(result.status === 1 && /previous version runs again/.test(result.output), describe(result));
      await previousRunsAsBefore(before);
    });

  await check("between the backup and the migration the database refuses the app; interrupted there, nothing changes", async () => {
    const taken = new Set(backupFiles());
    const script = startNext(shell, "after-backup:hang");
    await until(() => existsSync(mark), "the upgrade to take its backup");
    expect(!apiRunning(), "The API kept running.");
    expect(!appConnects(), "The app's role could connect.");
    expect(backupFiles().some((name) => !taken.has(name)), "No backup was taken."); // retention may remove older ones
    script.interrupt();
    const result = await script.done;
    expect(result.status === 1 && /previous version runs again/.test(result.output), describe(result));
    await previousRunsAsBefore(before);
  });

  for (const each of shells) {
    await check(`an upgrade through ${each.name} interrupted during the migration leaves the database as it was`, async () => {
      setFault("slow-first");
      try {
        const script = startNext(each, "none:none");
        await until(migrating, "the migration to run", 600_000);
        script.interrupt();
        const result = await script.done;
        expect(result.status === 1 && /previous version runs again/.test(result.output), describe(result));
      } finally {
        setFault(null);
      }
      await previousRunsAsBefore(before);
    });
  }

  await check("a failing migration leaves the database as it was, and the previous version running", async () => {
    setFault("fail-first");
    try {
      const result = nextVersion(shell);
      expect(result.status === 1 && /previous version runs again/.test(result.stderr), describe(result));
    } finally {
      setFault(null);
    }
    await previousRunsAsBefore(before);
  });

  const stoppedUpgraded = (result) => {
    expect(result.status === 4 && /SnapFix is NOT running/.test(output(result)), describe(result));
    expect(!apiRunning(), "The API runs.");
    expect(latest() === SECOND, `The database is at ${latest()}.`);
    expect(imageId("snapfix/api:local") !== imageId(`snapfix/api:${CURRENT_TAG}`), "snapfix/api:local is the previous version.");
    const old = compose(["run", "--rm", "--no-deps", "api"], { tag: CURRENT_TAG });
    expect(old.status !== 0 && /must never run against it/.test(output(old)), `The previous API started: ${describe(old)}`);
  };
  const finishes = async () => {
    const result = nextVersion(shell);
    expect(result.status === 0 && /Upgraded/.test(result.stderr), `Running it again: ${describe(result)}`);
    expect(apiRunning() && latest() === SECOND, "The next version does not run.");
    expect(await signedIn(), "The owner's sign-in does not work after the upgrade.");
  };

  await check("when `up --wait` reports success but this version never becomes healthy, an upgrade stops without saying "
    + "Upgraded, through every shell", async () => {
    for (const sh of shells) {
      const result = nextVersion(sh, { env: neverHealthy });
      expect(!/Upgraded\./.test(output(result)), `${sh.name}: it said Upgraded: ${describe(result)}`);
      stoppedUpgraded(result);
      await finishes();
      backToThisVersion();
    }
  });

  await check("interrupted before its backup, an upgrade says the previous version runs again only once it is healthy, "
    + "through every shell", async () => {
    for (const sh of shells) {
      const result = nextVersion(sh, { env: { ...neverHealthy, SNAPFIX_TEST_FAULT: "before-backup:fail" } });
      expect(result.status === 4 && /the previous version did not start again/.test(output(result))
        && !/the previous version runs again/.test(output(result)), `${sh.name}: ${describe(result)}`);
      mustCompose(["up", "-d", "--wait", "--no-deps", "api"]);
      await previousRunsAsBefore(before);
    }
  });

  await check("interrupted after the migration, an upgrade stops, never starts the previous version, and finishes when run again",
    async () => {
      const script = startNext(shell, "after-migration:hang");
      await until(() => existsSync(mark), "the upgrade to migrate", 600_000);
      script.interrupt();
      stoppedUpgraded(await script.done);
      await finishes();
      backToThisVersion();
    });

  await check("when the new version fails its health check, an upgrade stops without the previous version, and finishes later",
    async () => {
      const certFile = join(folders.tls, "server.crt");
      renameSync(certFile, `${certFile}.away`);
      let result;
      try {
        result = nextVersion(shell);
      } finally {
        renameSync(`${certFile}.away`, certFile);
      }
      // With the certificate back, so that the previous API is refused for the database's version alone.
      stoppedUpgraded(result);
      await finishes();
      backToThisVersion();
    });

  await check("a migration that fails part-way stops SnapFix, closes the database, and is rolled back or finished", async () => {
    setFault("fail-second");
    let result;
    try {
      result = nextVersion(shell);
    } finally {
      setFault(null);
    }
    expect(result.status === 4 && /part-way through the database's upgrade/.test(result.stderr), describe(result));
    expect(latest() === FIRST, `The database is at ${latest()}.`);
    expect(!apiRunning() && appBlocked(), "SnapFix runs, or the database is open to the app.");
    const notRefused = await apiRefuses();
    compose(["stop", "api"]);
    expect(notRefused === null, `The previous version started on the partly upgraded database: ${notRefused}.`);

    // The rollback, as the instructions say: the previous images, then the backup from before into a new project.
    const stamp = /before-upgrade-(\d{8}T\d{6}Z)/.exec(result.stderr)?.[1];
    const backup = /Backup taken and read back: (snapfix-\d{8}T\d{6}Z\.age)/.exec(result.stderr)?.[1];
    expect(stamp && backup && result.stderr.includes(`restore ${backup}`), "The instructions do not name the images and the backup.");
    for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:before-upgrade-${stamp}`, `snapfix/${image}:local`]);
    const restored = scripts.runScript(shell, "backup/restore", { options: {
      backup: join(backups, backup), identity, project: ROLLBACK, "http-port": ports.rollbackHttp, "https-port": ports.rollbackHttps,
    } });
    try {
      expect(restored.status === 0, `The rollback's restore: ${describe(restored)}`);
      expect(latest(ROLLBACK) === currentLatest, `The rolled-back database is at ${latest(ROLLBACK)}.`);
      expect(data(ROLLBACK) === before, "The rolled-back data differs from the data before the upgrade.");
      const rolledBack = new Browser({ port: ports.rollbackHttps, ca });
      expect((await rolledBack.signIn(owner.email, owner.password)) === 200, "The owner cannot sign in after the rollback.");
    } finally {
      compose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project: ROLLBACK });
    }

    // Run again and stopped again: its own backup holds the partly upgraded database, so its instructions must not offer it
    // as the way back. The first stopped run's names, used above, still are.
    setFault("fail-second");
    let again;
    try {
      again = nextVersion(shell);
    } finally {
      setFault(null);
    }
    const againBackup = /Backup taken and read back: (snapfix-\d{8}T\d{6}Z\.age)/.exec(again.stderr)?.[1];
    expect(again.status === 4 && againBackup && /NOT a way back/.test(again.stderr) && !again.stderr.includes(`restore ${againBackup}`)
      && !/docker tag snapfix\/\S+:before-upgrade-/.test(again.stderr), `A second stop offered its own backup: ${describe(again)}`);
    expect(latest() === FIRST && !apiRunning() && appBlocked(), "The second stop left another state.");

    // Or the upgrade is finished by running it again.
    await finishes();
    expect(data() === before, "The shop's data changed.");
    backToThisVersion();
  });

  await check("an upgrade runs the images it built, even when snapfix/*:local changes during it, and keeps keys, certificate, "
    + "configuration and data", async () => {
    const script = startNext(shell, "after-backup:wait");
    await until(() => existsSync(mark), "the upgrade to take its backup");
    for (const image of IMAGES) run("docker", ["tag", "postgres:17-alpine", `snapfix/${image}:local`]);
    rmSync(mark);
    const result = await script.done;
    expect(result.status === 0 && /Upgraded/.test(result.output), describe(result));
    expect(apiRunning() && apiImage() === imageId("snapfix/api:local"), "The API does not run snapfix/api:local.");
    expect(apiImage() !== imageId("postgres:17-alpine") && apiImage() !== imageId(`snapfix/api:${CURRENT_TAG}`),
      "The API runs another image than the one the upgrade built.");
    expect(latest() === SECOND && hasColumn("upgrade_test_second") && !appBlocked(), "The database is not upgraded and open.");
    expect(data() === before, "The shop's data changed.");
    expect(await signedIn(), "The owner's sign-in from before does not work (Data Protection keys).");
    expect((await browser.request("GET", "/api/shop/services")).fingerprint === certificate, "The HTTPS certificate changed.");
    expect(sha256(envFile) === envHash, "The env file changed.");
    expect(["server.crt", "server.key", "ca.crt"].map((file) => tool(`sha256sum /w/tls/${file}`)).join("") === tlsHash,
      "The TLS folder changed.");
  });

  await check("after an upgrade, the previous version refuses to downgrade, and its API refuses to start", async () => {
    const started = startedAt();
    const result = thisVersion(shell);
    expect(result.status === 1 && /REFUSED: the database was upgraded by a newer SnapFix/.test(result.stderr), describe(result));
    expect(startedAt() === started && apiRunning(), "The running version was stopped or restarted.");
    expect(latest() === SECOND, `The database is at ${latest()}.`);
    const old = compose(["run", "--rm", "--no-deps", "api"], { tag: CURRENT_TAG });
    expect(old.status !== 0 && /must never run against it/.test(output(old)), `The previous API started: ${describe(old)}`);
  });

  if (!only || only.test("from the Azurite store")) await fromTheAzuriteStore();
}

// ---- From the Azurite photo store (ADR 0022) ---------------------------------------------------------------------------

const previousRelease = join(work, "azurite-release");
const legacyEnvFile = join(work, "azurite.env");
const legacyBackups = join(work, "azurite-backups");
const legacyEnv = { SNAPFIX_ENV_FILE: legacyEnvFile };
// Both models, so that `down -v` removes this version's volumes and the Azurite one.
const bothModels = ["docker-compose.prod.yml", "docker-compose.legacy-azurite.yml"].join(delimiter);
function legacyCompose(args, { project = LEGACY, from = root, input, env } = {}) {
  return run("docker", ["compose", "--env-file", legacyEnvFile, "-p", project, ...args],
    { cwd: from, input, env: { ...baseEnv, ...legacyEnv, SNAPFIX_IMAGE_TAG: "local", ...env } });
}
const legacySql = (query, project = LEGACY) => {
  const result = legacyCompose(["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-X", "-qAt", "-v",
    "ON_ERROR_STOP=1", "-f", "-"], { project, input: query });
  if (result.status !== 0) throw new Error(`SQL failed: ${result.stderr}`);
  return result.stdout.trim();
};
const containerOf = (service, project = LEGACY) => run("docker", ["ps", "-aq", "--filter", `label=com.docker.compose.project=${project}`,
  "--filter", `label=com.docker.compose.service=${service}`]).stdout.trim();
const runningOf = (service) => {
  const id = containerOf(service);
  return id !== "" && run("docker", ["inspect", "-f", "{{.State.Running}}", id]).stdout.trim() === "true";
};
/** The database's container and when it started: a recreated or restarted one differs. */
const databaseStart = () => {
  const id = containerOf("postgres");
  return `${id} ${run("docker", ["inspect", "-f", "{{.State.StartedAt}}", id]).stdout.trim()}`;
};
/** The definition the database's container was made from, and this version's definition of it (Compose's config hash). */
const databaseHash = () =>
  run("docker", ["inspect", "-f", '{{index .Config.Labels "com.docker.compose.config-hash"}}', containerOf("postgres")]).stdout.trim();
const modelHash = () => legacyCompose(["config", "--hash", "postgres"]).stdout.trim().split(/\s+/).at(-1);
const imageOf = (service) => {
  const id = containerOf(service);
  return id ? run("docker", ["inspect", "-f", "{{.Image}}", id]).stdout.trim() : "";
};
const volumeExists = (name) => run("docker", ["volume", "inspect", name]).status === 0;
function removeLegacy() {
  for (const project of [LEGACY, LEGACY_ROLLBACK]) {
    legacyCompose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project, env: { COMPOSE_FILE: bothModels } });
  }
}

/** The previous release's files, from git (fetched if the checkout is shallow). */
function checkOutAzuriteRelease() {
  if (run("git", ["cat-file", "-e", `${AZURITE_RELEASE}^{commit}`], { cwd: root }).status !== 0) {
    const fetched = run("git", ["fetch", "--no-tags", "--depth=1", "origin", AZURITE_RELEASE], { cwd: root });
    expect(fetched.status === 0, `Fetching ${AZURITE_RELEASE} failed: ${fetched.stderr}`);
  }
  mkdirSync(previousRelease);
  const archive = run("git", ["archive", "--format=tar", "-o", join(work, "azurite-release.tar"), AZURITE_RELEASE], { cwd: root });
  expect(archive.status === 0, `git archive failed: ${archive.stderr}`);
  // Relative paths: GNU tar reads "C:..." as a remote host.
  const unpacked = run("tar", ["-xf", "azurite-release.tar", "-C", "azurite-release"], { cwd: work });
  expect(unpacked.status === 0, `Unpacking the previous release failed: ${unpacked.stderr}`);
  // The release is frozen, and its packages meet advisories published after it (NU1902, an error under warnings-as-errors),
  // so its build would fail for reasons that have nothing to do with upgrading. The audit is off for this copy only: it is a
  // fixture, run in a throwaway project. This version's own build keeps the audit.
  const props = join(previousRelease, "Directory.Build.props");
  const settings = readFileSync(props, "utf8");
  const anchor = "<TreatWarningsAsErrors>true</TreatWarningsAsErrors>";
  expect(settings.includes(anchor), "The previous release's Directory.Build.props has changed: update the test.");
  writeFileSync(props, settings.replace(anchor, `${anchor}
    <NuGetAudit>false</NuGetAudit>`));
}

/** A conversation with one photo, as the Azurite release stored it (the row is what an upgrade looks at). */
function addLegacyPhoto() {
  const [tenant, customer, contact, conversation, message, photo] = Array.from({ length: 6 }, () => randomUUID());
  legacySql(`
    BEGIN;
    INSERT INTO tenants (id, created_at, is_active) VALUES ('${tenant}', now(), true);
    INSERT INTO shop_profiles (id, tenant_id, name, time_zone, currency, locale)
    VALUES (gen_random_uuid(), '${tenant}', 'Azurite Repair', 'Europe/London', 'GBP', 'en-GB');
    INSERT INTO shop_schedules (tenant_id, version) VALUES ('${tenant}', 1);
    INSERT INTO customers (id, tenant_id, created_at) VALUES ('${customer}', '${tenant}', now());
    INSERT INTO customer_contacts (id, tenant_id, customer_id, channel, address)
    VALUES ('${contact}', '${tenant}', '${customer}', 'Simulated', '+15550100');
    INSERT INTO conversations (id, tenant_id, contact_id, last_activity_at) VALUES ('${conversation}', '${tenant}', '${contact}', now());
    INSERT INTO messages (id, tenant_id, conversation_id, channel, direction, provider_message_id, received_at)
    VALUES ('${message}', '${tenant}', '${conversation}', 'Simulated', 'Inbound', '${message}', now());
    INSERT INTO message_photos (id, tenant_id, message_id, position, content_type, width, height)
    VALUES ('${photo}', '${tenant}', '${message}', 0, 'image/jpeg', 2, 1);
    COMMIT;`);
}

async function fromTheAzuriteStore() {
  removeLegacy();
  checkOutAzuriteRelease();
  mkdirSync(legacyBackups);
  writeFileSync(legacyEnvFile, readFileSync(envFile, "utf8")
    .replace(/^SNAPFIX_PROJECT=.*$/m, `SNAPFIX_PROJECT=${LEGACY}`)
    .replace(/^SNAPFIX_HTTP_PORT=.*$/m, `SNAPFIX_HTTP_PORT=${ports.legacyHttp}`)
    .replace(/^SNAPFIX_HTTPS_PORT=.*$/m, `SNAPFIX_HTTPS_PORT=${ports.legacyHttps}`)
    .replace(/^SNAPFIX_BACKUP_DIR=.*$/m, `SNAPFIX_BACKUP_DIR=${slash(legacyBackups)}`));
  const previousScript = (sh, script, options = {}) =>
    scripts.runScript(sh, script, { ...options, from: previousRelease, env: { ...legacyEnv, ...options.env } });
  const upgrade = (sh, env = {}) => scripts.runScript(sh, "upgrade/upgrade", { env: { ...legacyEnv, ...env } });

  console.log(`Installing the Azurite release (${AZURITE_RELEASE})…`);
  let result = previousScript(shell0(), "upgrade/upgrade");
  expect(result.status === 0 && /Installed/.test(result.stderr), `Installing the Azurite release: ${describe(result)}`);
  expect(legacyCompose(["run", "--rm", "-T", "backup", "init-destination"], { from: previousRelease }).status === 0,
    "The Azurite release's backup destination could not be made.");
  const previousApi = imageOf("api");
  expect(previousApi && runningOf("azurite"), "The Azurite release is not running with its photo store.");
  addLegacyPhoto();

  await check("from the Azurite store, an installation with photos is refused before anything stops, through every shell", async () => {
    const started = run("docker", ["inspect", "-f", "{{.State.StartedAt}}", containerOf("api")]).stdout.trim();
    const database = databaseStart();
    expect(databaseHash() && databaseHash() !== modelHash(),
      "The two releases define the database alike: these checks need definitions that differ.");
    for (const sh of shells) {
      const refused = upgrade(sh);
      expect(refused.status === 1 && /REFUSED: this installation keeps 1 photos in the older Azurite photo store/.test(refused.stderr)
        && /Nothing was changed/.test(refused.stderr), `${sh.name}: ${describe(refused)}`);
      expect(runningOf("azurite") && imageOf("api") === previousApi, `${sh.name}: the Azurite release was stopped or changed.`);
      expect(run("docker", ["inspect", "-f", "{{.State.StartedAt}}", containerOf("api")]).stdout.trim() === started,
        `${sh.name}: the API was restarted.`);
    }
    expect(databaseStart() === database, "The database's container was recreated or restarted.");
    expect(legacySql("SELECT count(*) FROM message_photos") === "1", "The photo's row changed.");
  });

  // From here on, an installation without photos: the row goes, as its clean-up job would remove it.
  legacySql("DELETE FROM message_photos");

  await check("from the Azurite store, an upgrade refused after its checks have run leaves the database's container as it was, "
    + "through every shell", async () => {
    const database = databaseStart();
    for (const sh of shells) {
      const refused = upgrade(sh, { SNAPFIX_SIGNIN_KEY_PASSWORD: strongPassword() });
      expect(refused.status !== 0 && /The sign-in key certificate must work first/.test(output(refused)), `${sh.name}: ${describe(refused)}`);
      expect(databaseStart() === database, `${sh.name}: the database's container was recreated or restarted.`);
      expect(runningOf("api") && runningOf("azurite") && imageOf("api") === previousApi,
        `${sh.name}: the Azurite release does not run with its store.`);
    }
  });

  await check("from the Azurite store, an interrupted upgrade runs the previous release again with its store, through every shell",
    async () => {
      for (const sh of shells) {
        const failed = upgrade(sh, { SNAPFIX_TEST_FAULT: "before-backup:fail" });
        expect(failed.status === 1 && /FAILED at 'backup'.*the previous version runs again/.test(failed.stderr), `${sh.name}: ${describe(failed)}`);
        expect(runningOf("api") && runningOf("azurite") && imageOf("api") === previousApi,
          `${sh.name}: the Azurite release does not run again with its store.`);
      }
    });

  await check("from the Azurite store, an upgrade without photos keeps the old store's volume and a backup the old release reads, "
    + "and the rollback restores it", async () => {
    const before = legacySql("SELECT count(*) FROM conversations");
    // The older release keeps its sign-in keys in plain text; this version removes them at its first start (ADR 0023).
    expect((await new Browser({ port: ports.legacyHttps, ca }).request("GET", "/api/auth/antiforgery")).status === 200,
      "The older release did not answer.");
    const [files, plain] = legacyKeys();
    expect(files > 0 && plain === files, `Before the upgrade, ${plain} of ${files} sign-in keys are in plain text.`);
    const upgraded = upgrade(shell0());
    expect(upgraded.status === 0 && /The old Azurite container was removed/.test(upgraded.stderr), describe(upgraded));
    expect((await new Browser({ port: ports.legacyHttps, ca }).request("GET", "/api/auth/antiforgery")).status === 200,
      "This version did not answer.");
    const [filesAfter, plainAfter] = legacyKeys();
    expect(filesAfter > 0 && plainAfter === 0, `After the upgrade, ${plainAfter} of ${filesAfter} sign-in keys are in plain text.`);
    expect(containerOf("azurite") === "", "The old Azurite container is still there.");
    expect(volumeExists(`${LEGACY}_blobdata`) && volumeExists(`${LEGACY}_photos`), "A photo volume is missing.");
    expect(runningOf("api") && imageOf("api") !== previousApi, "This version does not run.");
    expect(databaseHash() === modelHash(), "This version's definition of the database was not applied.");
    const backup = /Backup taken and read back: (snapfix-\d{8}T\d{6}Z\.age)/.exec(upgraded.stderr)?.[1];
    const stamp = /before-upgrade-(\d{8}T\d{6}Z)/.exec(upgraded.stderr)?.[1];
    expect(backup && stamp, "The upgrade does not name its backup and the previous images.");
    const manifest = tool(`age -d -i /w/key/snapfix-backup-identity.txt /w/azurite-backups/${backup} | tar -xOf - manifest.txt`);
    expect(manifest.includes(`photo_store=${AZURITE_STORE}
`) && /^storage_account=/m.test(manifest),
      "The backup before the upgrade is not in the old release's format.");

    // The rollback, as README "Rolling back" says past ADR 0022: the previous release's files, its images, its restore.
    legacyCompose(["stop"]);
    for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:before-upgrade-${stamp}`, `snapfix/${image}:local`]);
    const restored = previousScript(shell0(), "backup/restore", { options: {
      backup: join(legacyBackups, backup), identity, project: LEGACY_ROLLBACK,
      "http-port": ports.rollbackHttp, "https-port": ports.rollbackHttps,
    } });
    expect(restored.status === 0, `The old release's restore: ${describe(restored)}`);
    expect(legacySql("SELECT count(*) FROM conversations", LEGACY_ROLLBACK) === before, "The rolled-back data differs.");
    expect(containerOf("azurite", LEGACY_ROLLBACK) !== "", "The rolled-back installation has no Azurite store.");
  });
}
const shell0 = () => shells[0];

/** How many sign-in key files the older installation's keys volume holds, and how many of them hold a key in plain text. */
function legacyKeys() {
  const result = run("docker", ["run", "--rm", "-v", `${LEGACY}_dpkeys:/k:ro`, "--entrypoint", "sh", `snapfix/backup:${CURRENT_TAG}`,
    "-c", "ls /k/key-*.xml 2>/dev/null | wc -l; grep -l '<masterKey' /k/key-*.xml 2>/dev/null | wc -l"]);
  return result.stdout.trim().split(/\s+/).map(Number);
}

try {
  await main();
} catch (error) {
  report.fail();
  console.log(`FAIL setup\n     ${error.message ?? error}`);
} finally {
  if (report.failures > 0) {
    console.log("\n--- API log ---");
    console.log(compose(["logs", "--no-color", "--tail", "100", "api"]).stdout);
  }
  if (process.env.KEEP_UPGRADE_TEST !== "1") {
    for (const project of PROJECTS) compose(["--profile", "tools", "down", "-v", "--remove-orphans"], { project });
    if (existsSync(legacyEnvFile)) removeLegacy();
    try { tool("rm -rf /w/backups/* /w/azurite-backups/* /w/key/* /w/ca/* /w/tls/* /w/tls/.issue.*"); } catch { /* the image may not exist */ }
    const tags = run("docker", ["images", "--format", "{{.Repository}}:{{.Tag}}"]).stdout.split("\n")
      .filter((ref) => /^snapfix\/(api|migrator|backup):(upgrade-|before-upgrade-)/.test(ref));
    // snapfix/*:local back to this version, as the other production tests expect to find it.
    for (const image of IMAGES) run("docker", ["tag", `snapfix/${image}:${CURRENT_TAG}`, `snapfix/${image}:local`]);
    if (tags.length) run("docker", ["rmi", ...tags]);
    rmSync(work, { recursive: true, force: true });
  }
}

console.log(report.failures === 0 ? "\nUpgrade test passed." : `\n${report.failures} check(s) failed.`);
process.exit(report.failures === 0 ? 0 : 1);
