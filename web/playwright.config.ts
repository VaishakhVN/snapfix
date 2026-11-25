import { existsSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { defineConfig, devices } from "@playwright/test";

// E2E runs against the real docker-compose stack (API + SPA + PostgreSQL), not a dev server:
//   docker compose up -d --build --wait && npm run e2e

// Use the same .env that docker compose seeds the stack from, so the tests sign in with the
// configured SEED_OWNER_PASSWORD rather than a copy. Variables already set in the environment win.
const envFile = fileURLToPath(new URL("../.env", import.meta.url));
if (process.env.SEED_OWNER_PASSWORD === undefined && existsSync(envFile)) {
  process.loadEnvFile(envFile);
}

export default defineConfig({
  testDir: "./e2e",
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [["list"], ["html", { open: "never" }]] : "list",
  use: {
    baseURL: process.env.E2E_BASE_URL ?? "http://localhost:8080",
    trace: "retain-on-failure",
  },
  projects: [{ name: "chromium", use: { ...devices["Desktop Chrome"] } }],
});
