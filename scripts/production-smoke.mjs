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
// - `admin reset-password` (owners only) ends the owner's sign-ins at once, keeps staff signed in, and prints neither the
//   password nor, in its security log line, the email (ADR 0018);
// - over HTTPS, a sign-in made before the API's container is recreated still works after it (persisted keys);
// - HTTPS on the shop's network (ADR 0016), with the shop's CA and certificate made by the real cert tool:
//   - the tool makes a CA only on a CA disk, never twice, and never prints a private key;
//   - the API refuses to start with a missing, expired, self-signed, mismatched or wrongly named certificate, without HTTPS,
//     or with a public address;
//   - a device on the network, trusting only the shop's CA, reaches it by name and by address; it is refused plain HTTP, the
//     database and the photo store, TLS below 1.2, another name and another Host header;
//   - only the API publishes ports: HTTP on 127.0.0.1, HTTPS on the one LAN address;
//   - a renewed certificate is served after a restart, and earlier sign-ins still work.
// The stack's HTTPS port is published on this computer's network address (SNAPFIX_TEST_LAN_IP overrides it) while it runs.
import { spawnSync } from "node:child_process";
import { mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { fileURLToPath } from "node:url";
import { Browser, certificateFolders, checks, expect, lanAddress, SHOP_HOST, strongPassword } from "./lib/production-test.mjs";

const PROJECT = "snapfix-prod-smoke";
if (["snapfix", "snapfix-demo", "snapfix-e2e", "snapfix-prod"].includes(PROJECT)) {
  throw new Error("The smoke test must never use a project that holds data.");
}

const root = fileURLToPath(new URL("..", import.meta.url));
const work = mkdtempSync(join(tmpdir(), "snapfix-prod-smoke-"));
const httpsPort = Number(process.env.SMOKE_HTTPS_PORT ?? 18443);
const httpPort = Number(process.env.SMOKE_HTTP_PORT ?? 18080);

// ---- Setup ------------------------------------------------------------------------------------------------------------

const lan = await lanAddress();
const folders = certificateFolders(work);
const slash = (path) => path.replaceAll("\\", "/");
const caDisk = { SNAPFIX_CA_DIR: slash(folders.ca) };
let trusted; // the shop CA's public certificate, once the cert tool has made it

const envFile = join(work, "smoke.env");
writeFileSync(envFile, [
  `POSTGRES_PASSWORD=${strongPassword()}`,
  `SNAPFIX_MIGRATOR_PASSWORD=${strongPassword()}`,
  `SNAPFIX_APP_PASSWORD=${strongPassword()}`,
  `SNAPFIX_HOSTNAME=${SHOP_HOST}`,
  `SNAPFIX_LAN_IP=${lan}`,
  `SNAPFIX_HTTP_PORT=${httpPort}`,
  `SNAPFIX_HTTPS_PORT=${httpsPort}`,
  `SNAPFIX_TLS_DIR=${slash(folders.tls)}`,
  `SNAPFIX_SIGNIN_KEY_PASSWORD=${strongPassword()}`,
  "",
].join("\n"));

const composeArgs = (args) => [
  "compose", "-p", PROJECT,
  "-f", join(root, "docker-compose.prod.yml"),
  "--env-file", envFile, ...args,
];

/** Runs a Compose command and returns what it did; never throws. */
function compose(args, input, env) {
  const result = spawnSync("docker", composeArgs(args), {
    cwd: root, input, encoding: "utf8", maxBuffer: 64 * 1024 * 1024, env: { ...process.env, ...env },
  });
  return { status: result.status, stdout: result.stdout ?? "", stderr: result.stderr ?? "" };
}

function mustCompose(args, input, env) {
  const result = compose(args, input, env);
  if (result.status !== 0) {
    throw new Error(`docker compose ${args.join(" ")} failed (${result.status}):\n${result.stdout}\n${result.stderr}`);
  }
  return result.stdout;
}

const sql = (query) =>
  mustCompose(["exec", "-T", "postgres", "psql", "-U", "postgres", "-d", "snapfix", "-qAt", "-v", "ON_ERROR_STOP=1", "-c", query]).trim();

/** One admin command in a one-off container of the API's image. The password is piped in, never an argument. */
const admin = (args, password) => compose(["run", "--rm", "--no-deps", "-T", "api", "admin", ...args], `${password}\n`);

/** A staff device on the shop's network: it connects to the LAN address and checks the certificate for the shop's name. */
class SmokeBrowser extends Browser {
  constructor() {
    super({ port: httpsPort, ca: trusted, address: lan });
  }
}

/**
 * A shell command in the tool image, with the CA disk at /ca and the TLS folder at /tls. For files that root owns. With
 * `network`, it runs on Docker's default network, as another device on the shop's network.
 */
function tool(script, { network = false } = {}) {
  const result = spawnSync("docker", ["run", "--rm", "--network", network ? "bridge" : "none", "-v", `${slash(folders.ca)}:/ca`,
    "-v", `${slash(folders.tls)}:/tls`, "--entrypoint", "bash", "snapfix/backup:local", "-c", script], { encoding: "utf8" });
  if (result.status !== 0) throw new Error(`tool failed (${result.status}): ${result.stderr}`);
  return result.stdout;
}

/** Probes from a separate container, as a device on the shop's network (scripts/lib/device-probe.mjs). */
function fromDevice(probes) {
  const result = spawnSync("docker", ["run", "--rm",
    "--add-host", `${SHOP_HOST}:${lan}`, "--add-host", `other.home.arpa:${lan}`,
    "-v", `${slash(folders.tls)}/ca.crt:/tls/ca.crt:ro`, "-v", `${slash(join(root, "scripts", "lib"))}:/probe:ro`,
    "node:24-bookworm-slim", "node", "/probe/device-probe.mjs", JSON.stringify(probes)], { encoding: "utf8" });
  if (result.status !== 0) throw new Error(`The device probe failed (${result.status}): ${result.stderr}`);
  return JSON.parse(result.stdout);
}

// ---- Checks -------------------------------------------------------------------------------------------------------------

const report = checks();
const check = (name, body) => report.check(name, body);

async function main() {
  compose(["--profile", "tools", "down", "-v", "--remove-orphans"]); // anything an earlier, interrupted run left
  console.log("Building the images…");
  mustCompose(["--profile", "tools", "build"]);

  await check("the cert tool makes the shop's CA only on its disk, never twice, and installs a certificate", async () => {
    const noDisk = compose(["run", "--rm", "-T", "cert", "init-ca"]);
    expect(noDisk.status === 1 && /not connected/.test(noDisk.stderr), `Without a CA disk: exit ${noDisk.status}.`);
    const made = compose(["run", "--rm", "-T", "cert", "init-ca"], undefined, caDisk);
    expect(made.status === 0, `init-ca: exit ${made.status}: ${made.stderr}`);
    const again = compose(["run", "--rm", "-T", "cert", "init-ca"], undefined, caDisk);
    expect(again.status === 1 && /never overwritten/.test(again.stderr), "A second init-ca did not refuse.");
    const issued = compose(["run", "--rm", "-T", "cert", "issue"], undefined, caDisk);
    expect(issued.status === 0, `issue: exit ${issued.status}: ${issued.stderr}`);
    const status = compose(["run", "--rm", "-T", "cert", "status"]);
    expect(status.status === 0, `status: exit ${status.status}: ${status.stderr}`);
    const fingerprint = /SHA-256: ([0-9A-F:]{95})/.exec(made.stdout + made.stderr)?.[1];
    expect(fingerprint && status.stdout.includes(fingerprint), "status does not show the CA's fingerprint from init-ca.");
    expect(status.stdout.includes(`DNS:${SHOP_HOST},IPAddress:${lan}`), `The certificate's names: ${status.stdout}`);
    const signin = compose(["run", "--rm", "-T", "cert", "signin-key"]);
    expect(signin.status === 0, `signin-key: exit ${signin.status}: ${signin.stderr}`);
    const checked = compose(["run", "--rm", "-T", "cert", "signin-key"]);
    expect(checked.status === 0 && /opens with its password/.test(checked.stderr), `signin-key again: ${checked.stderr}`);
    const wrong = compose(["run", "--rm", "-T", "-e", `SNAPFIX_SIGNIN_KEY_PASSWORD=${strongPassword()}`, "cert", "signin-key"]);
    expect(wrong.status === 1 && /does not open/.test(wrong.stderr), `signin-key with another password: exit ${wrong.status}.`);
    const short = compose(["run", "--rm", "-T", "-e", "SNAPFIX_SIGNIN_KEY_PASSWORD=short", "cert", "signin-key"]);
    expect(short.status === 1 && /at least 20/.test(short.stderr), `signin-key with a short password: exit ${short.status}.`);
    const password = readFileSync(envFile, "utf8").match(/^SNAPFIX_SIGNIN_KEY_PASSWORD=(.*)$/m)[1];
    for (const output of [made, again, issued, status, signin, checked, wrong, short]) {
      expect(!/PRIVATE KEY/.test(output.stdout + output.stderr), "The tool printed a private key.");
      expect(!(output.stdout + output.stderr).includes(password), "The tool printed the sign-in key password.");
    }
    expect(tool("stat -c %a /ca/ca.key /tls/server.key /tls/signin-keys.pfx").trim().split(/\s+/).every((mode) => mode === "400")
      || process.platform === "win32", "A private key is readable by others.");
  });
  trusted = readFileSync(join(folders.tls, "ca.crt"));

  await check("the CA's name constraints: a certificate it signs for another site fails verification", async () => {
    // A thief does not use the cert tool: sign directly with the CA key, as one would (ADR 0016, section 2).
    const output = tool(`cd /tmp && openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -keyout bank.key \
      -subj /CN=bank.example -addext subjectAltName=DNS:bank.example -out bank.csr 2>/dev/null \
      && openssl x509 -req -in bank.csr -CA /ca/ca.crt -CAkey /ca/ca.key -set_serial 1 -days 30 -copy_extensions copy \
         -out bank.crt 2>/dev/null \
      && { openssl verify -x509_strict -CAfile /ca/ca.crt bank.crt 2>&1 || true; } \
      && openssl x509 -in /ca/ca.crt -noout -ext nameConstraints`);
    expect(/permitted subtree violation/.test(output), `A certificate for bank.example verified:\n${output}`);
    expect(output.includes(`DNS:${SHOP_HOST}`) && /IP:\d+\.\d+\.\d+\.\d+\/255\.255\.255\.255/.test(output),
      `The CA's constraints: ${output}`);
  });

  console.log("Starting the production stack…");
  // `up` never migrates (ADR 0017); a shop installs with the upgrade script, which scripts/upgrade-test.mjs tests.
  mustCompose(["run", "--rm", "-T", "migrate"]);
  mustCompose(["up", "-d", "--wait"]);

  await check("no account exists before setup, and no demo account signs in", async () => {
    expect(sql("SELECT count(*) FROM users") === "0", "There are accounts already.");
    expect(sql("SELECT count(*) FROM tenants") === "0", "There are shops already.");
    const status = await new SmokeBrowser().signIn("owner@northside.test", "LocalDev-Only-Passw0rd!");
    expect(status === 401, `A demo owner's sign-in returned ${status}.`);
  });

  const refusals = [
    ["the demo seeder", "Seed__Enabled=true", "Seed:Enabled"],
    ["the simulator", "Simulator__Enabled=true", "Simulator:Enabled"],
    ["the scripted assistant", "Assistant__Provider=Fake", "Assistant:Provider"],
    ["a live assistant provider", "Assistant__Provider=Anthropic", "Assistant:Provider"],
    ["live AI access", "Assistant__Anthropic__LiveAccess=true", "Assistant:Anthropic:LiveAccess"],
    ["antiforgery over http", "Security__AllowAntiforgeryOverHttp=true", "Security:AllowAntiforgeryOverHttp"],
    ["a relative photo folder", "Photos__Root=photos", "Photos:Root"],
    ["any host allowed", "AllowedHosts=*", "AllowedHosts"],
    ["no persisted keys", "DataProtection__KeysPath=", "DataProtection:KeysPath"],
    ["no sign-in key certificate", "DataProtection__CertificatePath=", "DataProtection:CertificatePath"],
    ["a wrong sign-in key password", "DataProtection__CertificatePassword=Wrong-password-for-the-smoke-test",
      "DataProtection:CertificatePassword"],
    ["the counter, before the wording review", "Counter__Enabled=true", "Counter:HazardWordingReviewed"],
  ];
  for (const [label, setting, named] of refusals) {
    await check(`refuses to start with ${label}`, async () => {
      const result = compose(["run", "--rm", "--no-deps", "-e", setting, "api"]);
      expect(result.status !== 0, "It started.");
      expect(`${result.stdout}${result.stderr}`.includes(named), `The refusal does not name ${named}.`);
    });
  }

  // Certificates that must be refused: self-signed, and expired although from the shop's CA. Readable by the API's user.
  tool(`set -e; cd "$(mktemp -d)"
    openssl req -x509 -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -days 30 -subj /CN=${SHOP_HOST} \
      -addext subjectAltName=DNS:${SHOP_HOST},IP:${lan} -addext extendedKeyUsage=serverAuth \
      -keyout /tls/selfsigned.key -out /tls/selfsigned.crt 2>/dev/null
    touch index.txt; echo 01 > serial
    printf '%s\n' '[ca]' 'default_ca=shop' '[shop]' "database=$PWD/index.txt" "new_certs_dir=$PWD" "serial=$PWD/serial" \
      default_md=sha256 policy=any unique_subject=no '[any]' commonName=supplied '[server]' \
      'subjectAltName=DNS:${SHOP_HOST},IP:${lan}' extendedKeyUsage=serverAuth 'basicConstraints=critical,CA:FALSE' > ca.cnf
    openssl req -new -newkey ec -pkeyopt ec_paramgen_curve:P-256 -nodes -subj /CN=${SHOP_HOST} \
      -keyout /tls/expired.key -out expired.csr 2>/dev/null
    openssl ca -batch -config ca.cnf -cert /ca/ca.crt -keyfile /ca/ca.key -in expired.csr -out /tls/expired.crt \
      -startdate 20240101000000Z -enddate 20240201000000Z -extensions server -notext 2>/dev/null
    chmod 0444 /tls/selfsigned.key /tls/expired.key`);
  const tlsFile = (name) => `/var/lib/snapfix/tls/${name}`;
  const certificateRefusals = [
    ["a missing certificate", [`Kestrel__Endpoints__Https__Certificate__Path=${tlsFile("missing.crt")}`], "was not found"],
    ["an expired certificate from the shop's CA",
      [`Kestrel__Endpoints__Https__Certificate__Path=${tlsFile("expired.crt")}`,
        `Kestrel__Endpoints__Https__Certificate__KeyPath=${tlsFile("expired.key")}`], "has expired"],
    ["a self-signed certificate",
      [`Kestrel__Endpoints__Https__Certificate__Path=${tlsFile("selfsigned.crt")}`,
        `Kestrel__Endpoints__Https__Certificate__KeyPath=${tlsFile("selfsigned.key")}`], "is not signed by the CA"],
    ["a key that is not the certificate's", [`Kestrel__Endpoints__Https__Certificate__KeyPath=${tlsFile("selfsigned.key")}`],
      "does not belong"],
    ["a certificate for another name",
      ["Tls__HostName=other.home.arpa", `AllowedHosts=localhost;other.home.arpa;${lan}`], "is not made for"],
    ["a public address", ["Tls__LanAddress=8.8.8.8", `AllowedHosts=localhost;${SHOP_HOST};8.8.8.8`], "Tls:LanAddress"],
    ["no HTTPS endpoint", ["Kestrel__Endpoints__Https__Url=http://+:8443"], "Kestrel:Endpoints:Https:Url"],
  ];
  for (const [label, settings, named] of certificateRefusals) {
    await check(`refuses to start with ${label}`, async () => {
      const result = compose(["run", "--rm", "--no-deps", ...settings.flatMap((setting) => ["-e", setting]), "api"]);
      expect(result.status !== 0, "It started.");
      expect(`${result.stdout}${result.stderr}`.includes(named), `The refusal does not say "${named}".`);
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
    expect((await new SmokeBrowser().signIn(owner.email, other)) === 401, "The new password works.");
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

  const browser = new SmokeBrowser();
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
    expect((await new SmokeBrowser().signIn(staff.email, staff.password)) === 200, "The staff sign-in failed.");
    const tablet = new SmokeBrowser();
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
    const stranger = await new SmokeBrowser().request("GET", "/api/shop");
    expect(stranger.status === 401, `Without a sign-in, GET /api/shop returned ${stranger.status}.`);
  });

  await check("reset-password on the shop's computer ends the owner's sign-ins at once, and only theirs", async () => {
    const staffBrowser = new SmokeBrowser();
    expect((await staffBrowser.signIn(staff.email, staff.password)) === 200, "The staff sign-in failed.");
    const next = strongPassword();

    const refused = admin(["reset-password", "--email", staff.email], next);
    expect(refused.status === 1, `reset-password accepted a staff account: ${refused.status}`);
    const result = admin(["reset-password", "--email", owner.email], next);
    expect(result.status === 0, `reset-password failed (${result.status}): ${result.stderr}`);
    const printed = result.stdout + result.stderr;
    expect(!printed.includes(next), "reset-password printed the password.");
    const securityLines = printed.split("\n").filter((line) => line.includes("Security event"));
    expect(securityLines.length === 1 && !securityLines[0].includes(owner.email), `The security log: ${securityLines.join(" / ")}`);

    expect((await browser.request("GET", "/api/shop")).status === 401, "The owner's earlier sign-in still works.");
    expect((await staffBrowser.request("GET", "/api/shop")).status === 200, "The staff sign-in ended too.");
    expect((await new SmokeBrowser().signIn(owner.email, owner.password)) === 401, "The old password still works.");
    owner.password = next;
    expect((await browser.signIn(owner.email, owner.password)) === 200, "The new password does not work.");
  });

  await check("only the API publishes ports: HTTP on 127.0.0.1, HTTPS on the shop's address", async () => {
    const services = mustCompose(["ps", "--format", "json"]).trim().split("\n").filter(Boolean).map((line) => JSON.parse(line));
    const published = services.flatMap((service) => (service.Publishers ?? [])
      .filter((publisher) => publisher.PublishedPort > 0)
      .map((publisher) => `${service.Service} ${publisher.URL}:${publisher.PublishedPort}->${publisher.TargetPort}`)).sort();
    const want = [`api 127.0.0.1:${httpPort}->8080`, `api ${lan}:${httpsPort}->8443`].sort();
    expect(JSON.stringify(published) === JSON.stringify(want), `Published: ${JSON.stringify(published)}.`);
  });

  await check("a device on the shop's network reaches SnapFix over HTTPS by name and by address, trusting the shop's CA", async () => {
    const results = fromDevice([
      { name: "byName", kind: "https", host: SHOP_HOST, port: httpsPort },
      { name: "byAddress", kind: "https", host: lan, port: httpsPort },
    ]);
    for (const [name, result] of Object.entries(results)) {
      expect(result.status === 200, `${name}: ${JSON.stringify(result)}`);
      expect(["TLSv1.2", "TLSv1.3"].includes(result.protocol), `${name} used ${result.protocol}.`);
    }
    expect(/max-age=\d+/.test(results.byName.hsts ?? ""), `No HSTS by name: ${results.byName.hsts}.`);
  });

  await check("a device is refused without the CA, under another name or Host, over plain HTTP, and to the database and photos", async () => {
    const results = fromDevice([
      { name: "untrusted", kind: "https", host: SHOP_HOST, port: httpsPort, trust: false },
      { name: "otherName", kind: "https", host: "other.home.arpa", port: httpsPort },
      { name: "otherHost", kind: "https", host: lan, port: httpsPort, hostHeader: "intruder.example" },
      { name: "plainHttp", kind: "tcp", host: lan, port: httpPort },
      { name: "database", kind: "tcp", host: lan, port: 5432 },
      { name: "photos", kind: "tcp", host: lan, port: 10000 },
    ]);
    expect(/SELF_SIGNED|UNABLE_TO_VERIFY|UNABLE_TO_GET_ISSUER/.test(results.untrusted.error ?? ""),
      `Without the CA: ${JSON.stringify(results.untrusted)}`);
    expect(results.otherName.error === "ERR_TLS_CERT_ALTNAME_INVALID", `Another name: ${JSON.stringify(results.otherName)}`);
    expect(results.otherHost.status === 400, `Another Host header: ${JSON.stringify(results.otherHost)}`);
    for (const name of ["plainHttp", "database", "photos"]) {
      expect(results[name].connected === false, `${name} is reachable on the shop's network.`);
    }
  });

  await check("TLS 1.0 and 1.1 are refused by the server; 1.2 and 1.3 verify against the shop's CA", async () => {
    const handshake = (version) => tool(`openssl s_client -connect ${lan}:${httpsPort} -servername ${SHOP_HOST} \
      -verify_hostname ${SHOP_HOST} -CAfile /tls/ca.crt -${version} -cipher 'DEFAULT:@SECLEVEL=0' </dev/null 2>&1 || true`, { network: true });
    for (const version of ["tls1", "tls1_1"]) {
      const output = handshake(version);
      // A refused handshake ends with no certificate from the server and no cipher.
      expect(/no peer certificate available/.test(output) && /Cipher is \(NONE\)/.test(output),
        `${version} was accepted:\n${output.slice(-600)}`);
    }
    for (const version of ["tls1_2", "tls1_3"]) {
      const output = handshake(version);
      expect(/Verify return code: 0 \(ok\)/.test(output), `${version} failed:\n${output.slice(-600)}`);
    }
  });

  await check("sign-in cookies are Secure, HttpOnly and SameSite over HTTPS", async () => {
    const fresh = new SmokeBrowser();
    const response = await fresh.write("POST", "/api/auth/login", { email: owner.email, password: owner.password });
    const cookies = response.headers["set-cookie"] ?? [];
    expect(response.status === 200 && cookies.length > 0, `Sign-in returned ${response.status}.`);
    for (const cookie of cookies) {
      expect(/;\s*secure/i.test(cookie) && /;\s*httponly/i.test(cookie) && /;\s*samesite=/i.test(cookie),
        `A cookie lacks Secure, HttpOnly or SameSite: ${cookie.split(";")[0].split("=")[0]}.`);
    }
  });

  await check("a renewed certificate is served after a restart, and sign-ins made before it still work", async () => {
    const before = await browser.request("GET", "/api/shop");
    expect(before.status === 200 && before.fingerprint, `Before renewal: ${before.status}.`);
    mustCompose(["run", "--rm", "-T", "cert", "issue"], undefined, caDisk);
    mustCompose(["up", "-d", "--force-recreate", "--no-deps", "--wait", "api"]);
    const after = await browser.request("GET", "/api/shop");
    expect(after.status === 200, `With the earlier cookie after renewal, GET /api/shop returned ${after.status}.`);
    expect(after.fingerprint && after.fingerprint !== before.fingerprint, "The old certificate is still served.");
  });

  await check("sign-in keys are encrypted at rest; a refused replacement changes nothing; after a lost password, "
    + "a replaced certificate ends earlier sign-ins once", async () => {
    // How many key files, and how many hold a key in plain text.
    const keys = () => mustCompose(["exec", "-T", "api", "sh", "-c",
      "ls /var/lib/snapfix/keys/key-*.xml | wc -l; grep -l '<masterKey' /var/lib/snapfix/keys/key-*.xml | wc -l"])
      .trim().split(/\s+/).map(Number);
    const [files, plain] = keys();
    expect(files > 0 && plain === 0, `${plain} of ${files} sign-in keys are stored in plain text.`);
    // A refused replacement changes nothing, and leaves nothing half-written: the new file is moved into place only whole.
    const certificate = () => tool("sha256sum /tls/signin-keys.pfx; ls -A /tls | grep -c '^\.signin' || true");
    const original = certificate();
    const refused = compose(["run", "--rm", "-T", "-e", "SNAPFIX_SIGNIN_KEY_PASSWORD=short", "cert", "signin-key-replace"]);
    expect(refused.status === 1 && certificate() === original, `A refused replacement changed the certificate: ${refused.stderr}`);
    expect(original.trim().split("\n").at(-1) === "0", "A temporary file was left behind.");
    // The password lost (README "Sign-in keys"): a new one in the env file, signin-key refuses, signin-key-replace recovers.
    writeFileSync(envFile, readFileSync(envFile, "utf8")
      .replace(/^SNAPFIX_SIGNIN_KEY_PASSWORD=.*$/m, `SNAPFIX_SIGNIN_KEY_PASSWORD=${strongPassword()}`));
    const lost = compose(["run", "--rm", "-T", "cert", "signin-key"]);
    expect(lost.status === 1 && /signin-key-replace/.test(lost.stderr), `signin-key with a lost password: exit ${lost.status}.`);
    expect(certificate() === original, "signin-key changed the certificate.");
    mustCompose(["run", "--rm", "-T", "cert", "signin-key-replace"]);
    expect(certificate() !== original, "The certificate was not replaced.");
    mustCompose(["up", "-d", "--force-recreate", "--no-deps", "--wait", "api"]);
    const old = await browser.request("GET", "/api/shop");
    expect(old.status === 401, `With a cookie from before the replacement, GET /api/shop returned ${old.status}.`);
    const again = await new SmokeBrowser().signIn(owner.email, owner.password);
    expect(again === 200, `Signing in again after the replacement returned ${again}.`);
    const [filesAfter, plainAfter] = keys();
    expect(filesAfter > 0 && plainAfter === 0, `${plainAfter} of ${filesAfter} sign-in keys are stored in plain text.`);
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
    console.log(compose(["logs", "--no-color", "--tail", "200", "api"]).stdout);
  }
  if (process.env.KEEP_SMOKE_STACK !== "1") {
    compose(["--profile", "tools", "down", "-v", "--remove-orphans"]);
    // The CA's and the server's keys are root's on Linux: removed from inside the tool image.
    try { tool("rm -rf /ca/* /ca/.init.* /tls/* /tls/.issue.*"); } catch { /* the image may not exist */ }
    rmSync(work, { recursive: true, force: true });
  } else {
    console.log(`Kept the stack and its working folder: ${work}`);
  }
}

console.log(report.failures === 0 ? "\nProduction smoke test passed." : `\n${report.failures} check(s) failed.`);
process.exit(report.failures === 0 ? 0 : 1);
