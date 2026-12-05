// Runs the shop's host scripts (backup, restore, upgrade) the way a shop does, for the production tests: through every shell
// (Windows PowerShell 5.1 on Windows; bash and PowerShell 7 elsewhere), and in the background so that a test can interrupt
// them as Ctrl+C at a keyboard would.
import { spawn } from "node:child_process";
import { randomBytes } from "node:crypto";
import { existsSync, readFileSync, writeFileSync } from "node:fs";
import { join } from "node:path";
import { run } from "./production-test.mjs";

export const windows = process.platform === "win32";

export const shells = windows
  ? [{ name: "Windows PowerShell", command: "powershell", args: ["-NoProfile", "-ExecutionPolicy", "Bypass", "-File"], ps: true }]
  : [
    { name: "bash", command: "bash", args: [], ps: false },
    { name: "PowerShell 7", command: "pwsh", args: ["-NoProfile", "-File"], ps: true },
  ];

/**
 * `root` is the folder the scripts run from (a repository), `work` a folder for the test's own files, and `env` the
 * environment every script gets.
 */
export function hostScripts({ root, work, env: baseEnv }) {
  const scriptEnv = (env) => ({ ...process.env, ...baseEnv, ...env });

  /** `script` is a path below scripts/ without its extension, such as "backup/backup" or "upgrade/upgrade". */
  function call(shell, script, options, from = root) {
    const file = join(from, "scripts", ...script.split("/")) + (shell.ps ? ".ps1" : ".sh");
    const args = [];
    for (const [name, value] of Object.entries(options ?? {})) {
      if (shell.ps) args.push(`-${name[0].toUpperCase()}${name.slice(1).replace(/-(.)/g, (_, c) => c.toUpperCase())}`, String(value));
      else args.push(`--${name}`, String(value));
    }
    return { command: shell.command, args: [...shell.args, file, ...args], cwd: from };
  }

  function runScript(shell, script, { options, env, from } = {}) {
    const { command, args, cwd } = call(shell, script, options, from);
    return run(command, args, { cwd, env: { ...baseEnv, ...env } });
  }

  /** On Windows, the helper that presses Ctrl+C in a console of the script's own (scripts/lib/WindowsCtrlC.cs). */
  let ctrlCHelper = "";
  function windowsCtrlC() {
    if (!ctrlCHelper) {
      const exe = join(work, "ctrlc.exe");
      const result = run("powershell", ["-NoProfile", "-Command", `Add-Type -TypeDefinition (Get-Content -Raw '${
        join(root, "scripts", "lib", "WindowsCtrlC.cs")}') -OutputAssembly '${exe}' -OutputType ConsoleApplication`]);
      if (result.status !== 0) throw new Error(`Compiling the Ctrl+C helper failed: ${result.stderr}`);
      ctrlCHelper = exe;
    }
    return ctrlCHelper;
  }

  /**
   * Starts a host script in the background so that it can be interrupted as Ctrl+C at a keyboard would: on Linux and macOS,
   * SIGINT to its process group; on Windows, a Ctrl+C event in a console of its own.
   */
  function startScript(shell, script, { options, env, from } = {}) {
    const { command, args, cwd } = call(shell, script, options, from);
    if (windows) {
      const id = randomBytes(6).toString("hex");
      const trigger = join(work, `ctrlc-${id}.go`);
      const result = join(work, `ctrlc-${id}.txt`);
      const child = spawn(windowsCtrlC(), [trigger, result, command, ...args],
        { cwd, env: scriptEnv(env), detached: true, windowsHide: true, stdio: "ignore" });
      const done = new Promise((resolve) => child.on("close", () => {
        const output = existsSync(result) ? readFileSync(result, "utf8") : "";
        resolve({ status: Number(/^exit=(-?\d+)/.exec(output)?.[1] ?? NaN), output });
      }));
      return { done, interrupt: () => writeFileSync(trigger, "") };
    }
    const child = spawn(command, args, { cwd, env: scriptEnv(env), detached: true, stdio: ["ignore", "pipe", "pipe"] });
    let output = "";
    child.stdout.on("data", (chunk) => (output += chunk));
    child.stderr.on("data", (chunk) => (output += chunk));
    const done = new Promise((resolve) => child.on("close", (status) => resolve({ status, output })));
    return { done, interrupt: () => process.kill(-child.pid, "SIGINT") };
  }

  return { runScript, startScript };
}

export const sleep = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

export async function until(condition, what, timeoutMs = 180_000) {
  const end = Date.now() + timeoutMs;
  while (Date.now() < end) {
    if (await condition()) return;
    await sleep(500);
  }
  throw new Error(`Timed out waiting for ${what}.`);
}
