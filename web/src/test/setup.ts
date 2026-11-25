import "@testing-library/jest-dom/vitest";
import { cleanup } from "@testing-library/react";
import { resetAntiforgeryToken } from "../api/client";
import { server } from "./server";

beforeAll(() => server.listen({ onUnhandledFrame: "error" }));
afterEach(() => {
  cleanup();
  server.resetHandlers();
  resetAntiforgeryToken();
});
afterAll(() => server.close());
