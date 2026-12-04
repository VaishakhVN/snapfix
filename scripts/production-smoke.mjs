#!/usr/bin/env node
// Production smoke test (M6 Part B): docker-compose.prod.yml as a shop would run it, in a throwaway Compose project whose
// volumes are removed at the end. It never touches another project's containers or volumes.
//
//   node scripts/production-smoke.mjs          (needs Docker and openssl; KEEP_SMOKE_STACK=1 keeps the stack for a look)
//
// It checks that:
// - the API refuses to start with any development setting, and the counter without its wording review;
// - there are no seeded accounts, and the simulator and counter routes do not exist;
// - `admin` creates a shop with its owner, staff and a counter device. A failed run leaves nothing behind, and a repeated
//   run changes nothing, passwords included;
// - over HTTPS, a sign-in made before the API's container is recreated still works after it (persisted keys).
import { execFileSync, spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { chmodSync, mkdirSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import https from "node:https";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";

const PROJECT = "snapfix-prod-smoke";
if (["snapfix", "snapfix-demo", "snapfix-e2e", "snapfix-prod"].includes(PROJECT)) {
  throw new Error("The smoke test must never use a project that holds data.");
}

const root = fileURLToPath(new URL("..", import.meta.url));
const work = mkdtempSync(join(tmpdir(), "snapfix-prod-smoke-"));
const httpsPort = Number(process.env.SMOKE_HTTPS_PORT ?? 18443);
const httpPort = Number(process.env.SMOKE_HTTP_PORT ?? 18080);
const publishedAzuriteKey =
  "Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw==";
const strongPassword = () => `Smoke-${randomBytes(18).toString("base64url")}`;

// ---- Setup ------------------------------------------------------------------------------------------------------------

// The certificate gets a directory of its own, which is mounted into the API's container. The API runs there as a user that is
// not this one, so the directory and both files must be readable by others. Nothing else in `work` is mounted.
const certs = join(work, "certs");
mkdirSync(certs);
chmodSync(certs, 0o755);
const certificate = join(certs, "tls.crt");
const key = join(certs, "tls.key");
execFileSync("openssl", [
  "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2",
  "-keyout", key, "-out", certificate,
  "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost",
], { stdio: "ignore" });
chmodSync(certificate, 0o644);
chmodSync(key, 0o644); // throwaway: the API's user in the container must read it
const trusted = readFileSync(certificate);

const envFile = join(work, "smoke.env");
writeFileSync(envFile, [
  `POSTGRES_PASSWORD=${strongPassword()}`,
  `SNAPFIX_MIGRATOR_PASSWORD=${strongPassword()}`,
  `SNAPFIX_APP_PASSWORD=${strongPassword()}`,
  "SNAPFIX_ALLOWED_HOSTS=localhost",
  "STORAGE_ACCOUNT_NAME=smokephotos",
  `STORAGE_ACCOUNT_KEY=${randomBytes(64).toString("base64")}`,
  "STORAGE_PUBLIC_ENDPOINT=https://localhost:10443/smokephotos",
  `SNAPFIX_HTTP_PORT=${httpPort}`,
  `SMOKE_HTTPS_PORT=${httpsPort}`,
  `SMOKE_CERT_DIR=${certs.replaceAll("\\", "/")}`,
  "",
].join("\n"));

const composeArgs = (args) => [
  "compose", "-p", PROJECT,
  "-f", join(root, "docker-compose.prod.yml"), "-f", join(root, "docker-compose.prod-smoke.yml"),
  "--env-file", envFile, ...args,
];

/** Runs a Compose command and returns what it did; never throws. */
function compose(args, input) {
  const result = spawnSync("docker", composeArgs(args), {
    cwd: root, input, encoding: "utf8", maxBuffer: 64 * 1024 * 1024,
  });
  return { status: result.status, stdout: result.stdout ?? "", stderr: result.stderr ?? "" };
}

function mustCompose(args, input) {
  const result = compose(args, input);
  if (result.status !== 0) {
    throw new Error(`docker compose ${args.join(" ")} failed (${result.status}):\n${result.stdout}\n${result.stderr}`);
  }
  return result.stdout;
}

const sql = (query) =>
  mustCompose(["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-qAt", "-v", "ON_ERROR_STOP=1", "-c", query]).trim();

/** One admin command in a one-off container of the API's image. The password is piped in, never an argument. */
const admin = (args, password) => compose(["run", "--rm", "--no-deps", "-T", "api", "admin", ...args], `${password}\n`);

// ---- HTTPS, as a browser does it ----------------------------------------------------------------------------------------

class Browser {
  jar = new Map();

  request(method, path, { body, headers = {} } = {}) {
    const payload = body === undefined ? undefined : JSON.stringify(body);
    return new Promise((resolve, reject) => {
      const request = https.request({
        host: "127.0.0.1", port: httpsPort, servername: "localhost", ca: trusted, method, path,
        headers: {
          Host: `localhost:${httpsPort}`,
          Accept: "application/json",
          ...(payload ? { "Content-Type": "application/json" } : {}),
          ...(this.jar.size ? { Cookie: [...this.jar].map(([name, value]) => `${name}=${value}`).join("; ") } : {}),
          ...headers,
        },
      }, (response) => {
        for (const cookie of response.headers["set-cookie"] ?? []) {
          const [pair] = cookie.split(";");
          const at = pair.indexOf("=");
          this.jar.set(pair.slice(0, at), pair.slice(at + 1));
        }
        let text = "";
        response.setEncoding("utf8");
        response.on("data", (chunk) => (text += chunk));
        response.on("end", () => {
          let json;
          try { json = text ? JSON.parse(text) : undefined; } catch { json = undefined; }
          resolve({ status: response.statusCode, json });
        });
      });
      request.on("error", reject);
      if (payload) request.write(payload);
      request.end();
    });
  }

  async signIn(email, password) {
    const token = (await this.request("GET", "/api/auth/antiforgery")).json;
    const response = await this.request("POST", "/api/auth/login", {
      body: { email, password },
      headers: { [token.headerName]: token.token },
    });
    return response.status;
  }
}

// ---- Checks -------------------------------------------------------------------------------------------------------------

let failures = 0;
async function check(name, body) {
  try {
    await body();
    console.log(`ok   ${name}`);
  } catch (error) {
    failures += 1;
    console.log(`FAIL ${name}\n     ${String(error.message ?? error).replaceAll("\n", "\n     ")}`);
  }
}

function expect(condition, message) {
  if (!condition) throw new Error(message);
}

async function main() {
  compose(["down", "-v", "--remove-orphans"]); // anything an earlier, interrupted run left
  console.log("Building and starting the production stack…");
  mustCompose(["up", "-d", "--build", "--wait"]);

  await check("no account exists before setup, and no demo account signs in", async () => {
    expect(sql("SELECT count(*) FROM users") === "0", "There are accounts already.");
    expect(sql("SELECT count(*) FROM tenants") === "0", "There are shops already.");
    const status = await new Browser().signIn("owner@northside.test", "LocalDev-Only-Passw0rd!");
    expect(status === 401, `A demo owner's sign-in returned ${status}.`);
  });

  const refusals = [
    ["the demo seeder", "Seed__Enabled=true", "Seed:Enabled"],
    ["the simulator", "Simulator__Enabled=true", "Simulator:Enabled"],
    ["the scripted assistant", "Assistant__Provider=Fake", "Assistant:Provider"],
    ["a live assistant provider", "Assistant__Provider=Anthropic", "Assistant:Provider"],
    ["live AI access", "Assistant__Anthropic__LiveAccess=true", "Assistant:Anthropic:LiveAccess"],
    ["antiforgery over http", "Security__AllowAntiforgeryOverHttp=true", "Security:AllowAntiforgeryOverHttp"],
    ["photo links over http", "Storage__AllowHttpLinks=true", "Storage:AllowHttpLinks"],
    ["Azurite's published key", `Storage__AccountKey=${publishedAzuriteKey}`, "Storage:AccountKey"],
    ["any host allowed", "AllowedHosts=*", "AllowedHosts"],
    ["no persisted keys", "DataProtection__KeysPath=", "DataProtection:KeysPath"],
    ["the counter, before the wording review", "Counter__Enabled=true", "Counter:HazardWordingReviewed"],
  ];
  for (const [label, setting, named] of refusals) {
    await check(`refuses to start with ${label}`, async () => {
      const result = compose(["run", "--rm", "--no-deps", "-e", setting, "api"]);
      expect(result.status !== 0, "It started.");
      expect(`${result.stdout}${result.stderr}`.includes(named), `The refusal does not name ${named}.`);
    });
  }

  const owner = { email: "owner@smoke.test", password: strongPassword() };
  let shopId = "";
  await check("create-shop creates the shop and its owner together", async () => {
    const result = admin(
      ["create-shop", "--name", "Smoke Repair", "--time-zone", "Europe/London", "--currency", "GBP",
        "--locale", "en-GB", "--owner-email", owner.email],
      owner.password,
    );
    expect(result.status === 0, `Exit ${result.status}: ${result.stderr}`);
    expect(!`${result.stdout}${result.stderr}`.includes(owner.password), "The output holds the password.");
    shopId = /Created shop ([0-9a-f-]{36})/.exec(result.stdout)?.[1] ?? "";
    expect(shopId, `No shop ID in: ${result.stdout}`);
    expect(sql(`SELECT name FROM shop_profiles WHERE tenant_id = '${shopId}'`) === "Smoke Repair", "No profile.");
    expect(
      sql(`SELECT r.name FROM users u JOIN user_roles ur ON ur.user_id = u.id JOIN roles r ON r.id = ur.role_id
           WHERE u.normalized_email = 'OWNER@SMOKE.TEST' AND u.tenant_id = '${shopId}'`) === "Owner",
      "The owner is missing or not an owner of this shop.",
    );
  });

  await check("a failed create-shop leaves no shop and no account", async () => {
    const result = admin(
      ["create-shop", "--name", "Half Made", "--time-zone", "Europe/London", "--currency", "GBP",
        "--locale", "en-GB", "--owner-email", "half@smoke.test"],
      "short",
    );
    expect(result.status === 1, `Exit ${result.status}.`);
    expect(sql("SELECT count(*) FROM tenants") === "1", "A shop was left behind.");
    expect(sql("SELECT count(*) FROM shop_profiles WHERE name = 'Half Made'") === "0", "A profile was left behind.");
    expect(sql("SELECT count(*) FROM users WHERE normalized_email = 'HALF@SMOKE.TEST'") === "0", "An account was left behind.");
  });

  await check("a repeated create-shop changes nothing, and never resets the password", async () => {
    const other = strongPassword();
    const result = admin(
      ["create-shop", "--name", "Smoke Repair Again", "--time-zone", "Europe/London", "--currency", "GBP",
        "--locale", "en-GB", "--owner-email", owner.email],
      other,
    );
    expect(result.status === 3, `Exit ${result.status}.`);
    expect(sql("SELECT count(*) FROM tenants") === "1", "A second shop was made.");
    expect((await new Browser().signIn(owner.email, other)) === 401, "The new password works.");
  });

  const staff = { email: "staff@smoke.test", password: strongPassword() };
  const device = { email: "counter@smoke.test", password: strongPassword() };
  await check("add-staff and add-counter-device add accounts to the shop, once", async () => {
    expect(admin(["add-staff", "--shop", shopId, "--email", staff.email], staff.password).status === 0, "add-staff failed.");
    expect(admin(["add-counter-device", "--shop", shopId, "--email", device.email], device.password).status === 0,
      "add-counter-device failed.");
    expect(admin(["add-counter-device", "--shop", shopId, "--email", device.email], strongPassword()).status === 3,
      "A repeated add-counter-device did not report the existing account.");
    expect(admin(["add-staff", "--shop", shopId, "--email", device.email], strongPassword()).status === 1,
      "A counter device's email was accepted as staff.");
    expect(sql(`SELECT count(*) FROM users WHERE tenant_id = '${shopId}'`) === "3", "Not exactly three accounts.");
  });

  const browser = new Browser();
  await check("the owner signs in over HTTPS; the simulator and counter routes do not exist", async () => {
    expect((await browser.signIn(owner.email, owner.password)) === 200, "The owner's sign-in failed.");
    const shop = await browser.request("GET", "/api/shop");
    expect(shop.status === 200 && shop.json?.name === "Smoke Repair", `GET /api/shop returned ${shop.status}.`);
    for (const path of ["/api/simulator/endpoints", "/api/counter/services"]) {
      const response = await browser.request("GET", path);
      expect(response.status === 404, `${path} returned ${response.status}.`);
    }
  });

  await check("staff sign in; the counter device reaches no staff route", async () => {
    expect((await new Browser().signIn(staff.email, staff.password)) === 200, "The staff sign-in failed.");
    const tablet = new Browser();
    expect((await tablet.signIn(device.email, device.password)) === 200, "The device's sign-in failed.");
    const me = await tablet.request("GET", "/api/auth/me");
    expect(JSON.stringify(me.json?.roles) === '["Counter"]', `The device has roles ${JSON.stringify(me.json?.roles)}.`);
    expect((await tablet.request("GET", "/api/shop")).status === 403, "The device reached a staff route.");
  });

  await check("a sign-in made before the API's container is recreated still works after it", async () => {
    const keys = mustCompose(["exec", "-T", "api", "ls", "/var/lib/snapfix/keys"]);
    expect(/key-[0-9a-f-]+\.xml/.test(keys), "No key file on the keys volume.");
    const before = mustCompose(["ps", "-q", "api"]).trim();
    mustCompose(["up", "-d", "--force-recreate", "--no-deps", "--wait", "api"]);
    const after = mustCompose(["ps", "-q", "api"]).trim();
    expect(before && after && before !== after, "The container was not recreated.");

    const shop = await browser.request("GET", "/api/shop");
    expect(shop.status === 200, `With the earlier cookie, GET /api/shop returned ${shop.status}.`);
    const stranger = await new Browser().request("GET", "/api/shop");
    expect(stranger.status === 401, `Without a sign-in, GET /api/shop returned ${stranger.status}.`);
  });
}

try {
  await main();
} catch (error) {
  failures += 1;
  console.log(`FAIL setup\n     ${error.message ?? error}`);
} finally {
  if (failures > 0) {
    console.log("\n--- API log ---");
    console.log(compose(["logs", "--no-color", "--tail", "200", "api"]).stdout);
  }
  if (process.env.KEEP_SMOKE_STACK !== "1") {
    compose(["down", "-v", "--remove-orphans"]);
  }
  rmSync(work, { recursive: true, force: true });
}

console.log(failures === 0 ? "\nProduction smoke test passed." : `\n${failures} check(s) failed.`);
process.exit(failures === 0 ? 0 : 1);
