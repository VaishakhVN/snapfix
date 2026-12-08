// Shared by the production tests (scripts/production-smoke.mjs, scripts/backup-restore-test.mjs): random secrets, the shop's
// HTTPS name and folders, a client that signs in the way a browser does, and the check/expect reporting.
import { spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { createSocket } from "node:dgram";
import { chmodSync, mkdirSync } from "node:fs";
import https from "node:https";
import { join } from "node:path";

// Identity requires a digit, which random base64url text lacks about once in sixty: the trailing 7 guarantees one.
export const strongPassword = () => `Smoke-${randomBytes(18).toString("base64url")}-7`;

/** The shop's host name in the tests: the default a shop gets (ADR 0016). */
export const SHOP_HOST = "snapfix.home.arpa";

/**
 * This computer's private IPv4 address on its network, as a shop's LAN address: the one its default route uses (a UDP
 * "connect" picks the route and sends nothing). SNAPFIX_TEST_LAN_IP overrides it. The production tests publish their
 * throwaway stack's HTTPS port there for the length of the run, as a shop would.
 */
export async function lanAddress() {
  if (process.env.SNAPFIX_TEST_LAN_IP) return process.env.SNAPFIX_TEST_LAN_IP;
  const socket = createSocket("udp4");
  try {
    await new Promise((resolve, reject) => socket.connect(9, "192.0.2.1", (error) => (error ? reject(error) : resolve())));
    const { address } = socket.address();
    if (!/^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.)/.test(address)) {
      throw new Error(`This computer's address ${address} is not private: set SNAPFIX_TEST_LAN_IP.`);
    }
    return address;
  } finally {
    socket.close();
  }
}

/**
 * The folders the cert tool uses: "ca" stands in for the shop's offline CA disk, "tls" for SNAPFIX_TLS_DIR. The API's user
 * in its container is not this one, so "tls" must be readable by others; the files in it are the tool's.
 */
export function certificateFolders(work) {
  const folders = { ca: join(work, "ca"), tls: join(work, "tls") };
  for (const dir of Object.values(folders)) {
    mkdirSync(dir);
    chmodSync(dir, 0o755);
  }
  return folders;
}

/**
 * HTTPS to the API as a browser does it: a cookie jar, and antiforgery for every write. It connects to `address` but checks
 * the certificate against `host` and the CA it is given, and sends that host name.
 */
export class Browser {
  jar = new Map();

  constructor({ port, ca, host = SHOP_HOST, address = "127.0.0.1" }) {
    Object.assign(this, { port, ca, host, address });
  }

  request(method, path, { body, headers = {} } = {}) {
    const payload = body === undefined ? undefined : JSON.stringify(body);
    return new Promise((resolve, reject) => {
      const request = https.request({
        host: this.address, port: this.port, servername: this.host, ca: this.ca, method, path, agent: false,
        headers: {
          Host: `${this.host}:${this.port}`,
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
        const fingerprint = response.socket.getPeerCertificate?.()?.fingerprint256;
        const chunks = [];
        response.on("data", (chunk) => chunks.push(chunk));
        response.on("end", () => {
          const bytes = Buffer.concat(chunks);
          const text = bytes.toString("utf8");
          let json;
          try { json = text ? JSON.parse(text) : undefined; } catch { json = undefined; }
          resolve({ status: response.statusCode, json, bytes, headers: response.headers, fingerprint });
        });
      });
      request.on("error", reject);
      if (payload) request.write(payload);
      request.end();
    });
  }

  async write(method, path, body) {
    const token = (await this.request("GET", "/api/auth/antiforgery")).json;
    return this.request(method, path, { body, headers: { [token.headerName]: token.token } });
  }

  async signIn(email, password) {
    return (await this.write("POST", "/api/auth/login", { email, password })).status;
  }
}

/** Named checks that report ok or FAIL and keep going, so that one run shows every failure. */
export function checks() {
  let failures = 0;
  return {
    async check(name, body) {
      try {
        await body();
        console.log(`ok   ${name}`);
      } catch (error) {
        failures += 1;
        console.log(`FAIL ${name}\n     ${String(error.message ?? error).replaceAll("\n", "\n     ")}`);
      }
    },
    fail() { failures += 1; },
    get failures() { return failures; },
  };
}

export function expect(condition, message) {
  if (!condition) throw new Error(message);
}

/** Runs a command and returns what it did; never throws. */
export function run(command, args, { cwd, input, env } = {}) {
  const result = spawnSync(command, args, {
    cwd, input, env: env ? { ...process.env, ...env } : process.env, encoding: "utf8", maxBuffer: 64 * 1024 * 1024,
  });
  return { status: result.status, stdout: result.stdout ?? "", stderr: result.stderr ?? "" };
}
