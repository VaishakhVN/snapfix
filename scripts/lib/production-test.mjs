// Shared by the production tests (scripts/production-smoke.mjs, scripts/backup-restore-test.mjs): random secrets, a throwaway
// HTTPS certificate, a client that signs in the way a browser does, and the check/expect reporting.
import { execFileSync, spawnSync } from "node:child_process";
import { randomBytes } from "node:crypto";
import { chmodSync, mkdirSync, readFileSync } from "node:fs";
import https from "node:https";
import { join } from "node:path";

// Identity requires a digit, which random base64url text lacks about once in sixty: the trailing 7 guarantees one.
export const strongPassword = () => `Smoke-${randomBytes(18).toString("base64url")}-7`;

/**
 * A throwaway certificate for localhost, in a directory of its own that is mounted into the API's container. The API runs
 * there as a user that is not this one, so the directory and both files must be readable by others. The parent (a mkdtemp
 * directory) stays private to this user.
 */
export function makeCertificate(work) {
  const dir = join(work, "certs");
  mkdirSync(dir);
  chmodSync(dir, 0o755);
  const certificate = join(dir, "tls.crt");
  const key = join(dir, "tls.key");
  execFileSync("openssl", [
    "req", "-x509", "-newkey", "rsa:2048", "-nodes", "-days", "2",
    "-keyout", key, "-out", certificate,
    "-subj", "/CN=localhost", "-addext", "subjectAltName=DNS:localhost",
  ], { stdio: "ignore" });
  chmodSync(certificate, 0o644);
  chmodSync(key, 0o644); // throwaway: the API's user in the container must read it
  return { dir, ca: readFileSync(certificate) };
}

/** HTTPS to the API on 127.0.0.1, as a browser does it: a cookie jar, and antiforgery for every write. */
export class Browser {
  jar = new Map();

  constructor({ port, ca }) {
    this.port = port;
    this.ca = ca;
  }

  request(method, path, { body, headers = {} } = {}) {
    const payload = body === undefined ? undefined : JSON.stringify(body);
    return new Promise((resolve, reject) => {
      const request = https.request({
        host: "127.0.0.1", port: this.port, servername: "localhost", ca: this.ca, method, path,
        headers: {
          Host: `localhost:${this.port}`,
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
