// Runs inside a throwaway container for scripts/production-smoke.mjs: a device on the shop's network, which trusts only the
// shop's CA (mounted at /tls/ca.crt) and knows the shop's host name from --add-host. It tries each probe it is given and
// prints the results as JSON. It changes nothing.
//
//   node device-probe.mjs '[{"name":"...","kind":"https|http|tcp","host":"...","port":443,"path":"/","hostHeader":"...","trust":true}]'
import { readFileSync } from "node:fs";
import http from "node:http";
import https from "node:https";
import net from "node:net";
import tls from "node:tls";

const ca = readFileSync("/tls/ca.crt");
const probes = JSON.parse(process.argv[2]);

function probe({ kind, host, port, path = "/health/ready", hostHeader, trust = true }) {
  return new Promise((resolve) => {
    const done = (result) => resolve(result);
    if (kind === "tcp") {
      const socket = net.connect({ host, port, timeout: 5000 });
      socket.on("connect", () => { socket.destroy(); done({ connected: true }); });
      socket.on("timeout", () => { socket.destroy(); done({ connected: false, error: "timeout" }); });
      socket.on("error", (error) => done({ connected: false, error: error.code }));
      return;
    }
    const client = kind === "https" ? https : http;
    const request = client.request({
      host, port, path, method: "GET", agent: false, timeout: 10_000,
      ...(kind === "https" ? {
        ca: trust ? ca : undefined,
        servername: net.isIP(host) ? undefined : host,
        // Node checks the name in a Host header by default; a device checks the name or address it connected to.
        checkServerIdentity: (_, certificate) => tls.checkServerIdentity(host, certificate),
      } : {}),
      headers: { Host: hostHeader ?? host },
    }, (response) => {
      const socket = response.socket;
      response.resume();
      response.on("end", () => done({
        status: response.statusCode,
        hsts: response.headers["strict-transport-security"] ?? null,
        protocol: socket.getProtocol?.() ?? null,
        fingerprint: socket.getPeerCertificate?.()?.fingerprint256 ?? null,
      }));
    });
    request.on("timeout", () => request.destroy(new Error("timeout")));
    request.on("error", (error) => done({ error: error.code ?? error.message }));
    request.end();
  });
}

const results = {};
for (const item of probes) results[item.name] = await probe(item);
console.log(JSON.stringify(results));
