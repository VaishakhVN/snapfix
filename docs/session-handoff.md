# SnapFix: Session Handoff

**Paused:** 2026-11-25 (after Milestone 1 close-out and dependency maintenance)
**Status:** a snapshot of the 2026-11-25 pause, with corrections made on 2026-12-02 (marked **[corrected]**). It is not the current project state.
**Repository:** https://github.com/VaishakhVN/snapfix (private)
**Plan:** [`docs/plan.md`](plan.md) (approved plan v2 + deviations). Milestone 2 has **not** started.

---

## 1. Repository state at pause

| Item | Value |
|---|---|
| Checked-out branch | `chore/dependabot-typescript-major` (backs PR #15), in sync with its remote |
| Branch head | `bcf2966` chore(deps): keep TypeScript on 5.x until tooling supports newer majors |
| Working tree | Clean apart from this untracked file |
| Local `main` | `575394a`, **behind** `origin/main` (needs `git pull`) |
| `origin/main` | `e0285c8` build(deps): Bump actions/upload-artifact from 4 to 7 (#5) |
| Local branches | `main`, `chore/dependabot-typescript-major` |

`origin/main` history (newest first):

| Commit | Change | Main CI |
|---|---|---|
| `e0285c8` | #5 upload-artifact 4 → 7 | In progress at pause; **[corrected]** ✅ success, confirmed on 2026-12-02 (run 45675993022) |
| `4430d74` | #2 checkout 4 → 7 | ✅ success (run 45675306116) |
| `37aa921` | #1 setup-node 4 → 7 | ✅ success (run 45674244112) |
| `fb46100` | #7 setup-dotnet 4 → 6 | ✅ success (run 45673541358) |
| `ff999b8` | #11 react-router 8.5.0 → 8.5.2 | ✅ success (run 45665683988) |
| `56d2a29` | #10 @tanstack/react-query 5.104.5 → 5.108.2 | ✅ success (run 45664531193) |
| `11c931b` | #12 Microsoft group, all within 10.x (+ Test SDK 18.12) | ✅ success (run 45663770003) |
| `575394a` | #14 Dependabot major-version policy (.NET/Node/PostgreSQL) | ✅ success (run 45662973424) |
| `7764059` | Initial commit: Milestone 1 foundation | ✅ success (run 45660129720, 4m 11s) |

Local Docker: the compose stack was stopped with `docker compose down` (no `-v`). The PostgreSQL data
volume `snapfix_pgdata` is kept.

---

## 2. Milestone 1: complete

Walking skeleton: sign in → see your own shop. Tenant isolation via PostgreSQL row-level security. CI green.

**Verified test results** (local audit and GitHub Actions on `7764059`):

| Suite | Result |
|---|---|
| `dotnet format --verify-no-changes`, Release build | Clean, 0 warnings / 0 errors |
| Backend unit tests (incl. 4 architecture tests) | 28 / 28 |
| Backend integration tests (Testcontainers PostgreSQL) | 31 / 31 |
| Frontend lint, typecheck, Vitest | Clean, 11 / 11 |
| Generated API types vs committed OpenAPI contract | No drift |
| Playwright E2E against docker compose | 5 / 5 |
| First CI run | All 3 jobs green, 4m 11s (criterion: ≤ 15 min) |

**Acceptance criteria:** all met, except two noted items:
- "Every check *required* on PRs" can't be enforced. GitHub refuses branch protection on a free private repo (HTTP 403: "Upgrade to GitHub Pro or make this repository public").
- The deferred architecture rule "handlers don't reference `HttpContext`" is approved for **Milestone 3** (plan deviation D3).

All deviations from the plan are recorded in `docs/plan.md` §5.

---

## 3. Dependency maintenance completed

- **Dependabot alerts and security updates enabled** (they were off by default on the private repo).
- **PR #14 merged:** Dependabot ignores newer **major** versions of .NET runtime-bound NuGet packages, the `dotnet/sdk` and `dotnet/aspnet` images, the `node` image (`>= 25`), `@types/node` and the `postgres` compose image (`>= 18`). Patch/minor updates, including security fixes within .NET 10 / Node 24 / PostgreSQL 17, are not excluded.
- **Closed under the version policy:** #3 SDK 11 and #8 ASP.NET 11 (both failed CI), #6 Node 25 (passed CI; closed because it is not LTS), #4 PostgreSQL 18 (failed CI). **[corrected]** The comment on #4 blames "the existing data volume layout". That cause is unsupported: CI created a fresh volume, and the log only shows that the container exited with code 1. The root cause was never established.
- **Merged after review** (each: diff reviewed, all 3 checks green on the exact head commit, merged with the head pinned, main CI checked before the next): #12, #10, #11, #7, #1, #2, #5. #5's main CI was not yet complete at pause; see §1. **[corrected]** Green CI says nothing about `upload-artifact@v7` (#5): that step only runs when E2E fails, and was skipped in every run checked.
- **#9 closed by Dependabot**, superseded by #17 after the policy change.

---

## 4. Open PRs

| PR | What | CI | Recommendation |
|---|---|---|---|
| **#15** chore: keep TypeScript on 5.x | Adds a `typescript` semver-major ignore rule | ✅ 3/3 (ran against an older `main`) | **Merge first.** **[corrected]** The user had asked for a separate PR with green CI, but had not explicitly approved merging it. Re-check CI against current `main`. |
| **#16** security: minimatch 11.0.9 + eslint 10.15 + typescript-eslint 8.74 | **[corrected]** Fixes the one open **medium** alert, GHSA-g3hv-75wg-m249 / CVE-2026-118764 (dev dependency only). GHSA-cf2h-pxjq-68xw, recorded here originally, is a different **high** advisory affecting minimatch 11.0.0–11.0.6; 11.0.9 avoids both | ✅ 3/3 | Strong candidate to merge next. It overlaps #17 (eslint, typescript-eslint); Dependabot rebases whichever merges second. |
| **#17** dev-tooling group, 12 updates (replaces #9) | Includes majors: TypeScript 5.9 → 7.0, jest-dom 7 → 8, jsdom 30 → 31 | ❌ Frontend (`npm ERESOLVE`: TypeScript 7) | Don't merge. See §5. |
| **#18** Testcontainers 4.17, xUnit v3 → v4, runner → v4 (replaces #13) | | ❌ Backend | Don't merge. See §5. |
| **#13** Test SDK + 3 others | Superseded by #18 (and #12 for the Test SDK) | ❌ Backend | Close as superseded. |

---

## 5. Outstanding issues and how to resolve them

1. **Main CI for `e0285c8` (#5) unverified.** Check run 45675993022 first thing.
2. **#17 (frontend tooling).** After #15 merges, Dependabot should regenerate it without TypeScript 7. Then:
   - Prefer changing the `dev-tooling` group to `update-types: ["minor", "patch"]`, so majors (jest-dom 8, jsdom 31) arrive as **individual** PRs that can each be evaluated.
   - Check jsdom 31's Node engine requirement and jest-dom 8's breaking changes before accepting either.
3. **#18 (test tooling).** **[corrected]** The only reported error comes from Testcontainers, but it stopped the build, so nothing has run on xUnit 4 and its compatibility is **unknown**. Testcontainers 4.17 marks `WithResourceMapping(FileInfo, string, …)` obsolete (`tests/SnapFix.IntegrationTests/Fixtures/IntegrationFixture.cs:24`), and warnings-as-errors turns that into `CS0618`. Resolve in separate changes:
   1. A small test-only PR switching the fixture to the non-obsolete overload `WithResourceMapping(FilePath, DirectoryPath, UnixFileModes)`, plus Testcontainers 4.17.
   2. Evaluate xUnit v4 + runner v4 separately, since it's a major version. Consider `update-types: ["minor", "patch"]` on the `test` group too.
4. **Duplicate `Microsoft.NET.Test.Sdk` grouping.** It matches both the `microsoft` (`Microsoft.*`) and `test` groups in `dependabot.yml`, so it appears in two PRs. Optional cleanup.
5. **Local Node is 22.14**, below the frontend's `engines` (≥ 22.22). **[corrected]** Use `OpenJS.NodeJS.24` to match CI; `OpenJS.NodeJS.LTS` now installs Node 26. Until then, run Vitest in `node:24` via Docker (see CLAUDE.md).
6. **No enforced required checks** (free private repo). Only merge green PRs, or upgrade to GitHub Pro / make the repo public.
7. **Production hardening due in Milestone 7:** forwarded headers, Data Protection key persistence, `AllowedHosts`; also pin Actions by SHA and images by digest.

---

## 6. Incomplete operations and background-task notes

- The **sequential merge script** (session scratchpad, not in the repo) was stopped at the user's request **while waiting for main CI on `e0285c8`**. Every merge is complete server-side.
- **#5 merged after the shutdown request.** **[corrected]** The already-running script merged it around the time it was stopped. Its child process survived the stop, so the merge may have happened afterwards; the order cannot be established. It was the last PR in the approved list, its head (`efd1782`) was reviewed and 3/3 green, and its main CI is the unverified run in §1.
- Stopping the task killed only the outer shell; the script process survived and was stopped manually. Lesson: check for child processes after stopping a background task.
- Earlier, expected stops of the same script (not failures):
  - #11 and #2 were **rebased by Dependabot** after a neighbouring merge. The script refused to merge a head that had no green CI yet, and resumed once CI passed.
  - One stop came from a transient `error connecting to api.github.com` while reading CI. Main CI for that commit (`ff999b8`) was confirmed green afterwards.
- **#15 is not merged** (paused before its turn).

---

## 7. Resume checklist

```bash
cd snapfix
git switch main && git pull --ff-only          # local main 575394a -> e0285c8 (or newer)
gh run view 45675993022                        # main CI for e0285c8 (#5) must be green
gh pr list --state open                        # expect #13, #15, #16, #17, #18 (+ any new)
```

1. Decide where this handoff file lives: commit it on a small docs PR, or delete it. It is untracked and carries across branch switches.
2. **#15:** confirm CI is green against current `main` (re-run if needed) → merge.
3. **#16** (security fix): confirm green → merge.
4. Close **#13** as superseded by #18.
5. Address **#17** and **#18** in separate changes (§5).
6. Start the stack: `docker compose up -d --build --wait` (the data volume is still there).
7. Begin **Milestone 2** (shop configuration and deterministic availability, per `docs/plan.md` §2) only after the above.

---

## 8. Engineering decisions and lessons learned (interview notes)

**Architecture**
- **Modular monolith in one project**, with boundaries enforced by architecture tests (NetArchTest). **[corrected]** Violations fail CI rather than compilation, without the ceremony of a project per module for a solo developer.
- **Defense-in-depth multi-tenancy.** EF Core query filters plus PostgreSQL **row-level security** with `FORCE`, and a runtime role that isn't the owner and has no `BYPASSRLS`. The tenant goes to Postgres with `set_config(..., is_local => true)`: transaction-scoped, so it never leaks through pooled connections and stays compatible with PgBouncer transaction mode. RLS **fails closed** when no tenant is set.
- **Two DB roles:** a migrator (owner, used only by the migration bundle) and an app role (DML only). Migrations run as a separate deploy step, never at app startup.
- **Cookie auth over JWT-in-localStorage:** HttpOnly + Secure + SameSite=Strict, antiforgery on every mutation (including login), lockout plus per-IP rate limiting, identical responses for unknown and locked accounts, and a dummy password hash so timing doesn't reveal which emails exist.
- **Committed OpenAPI contract → generated TS types**, with CI drift checks; the document is normalised so Windows and Linux produce identical bytes.
- **AI guardrails designed up front:** the model proposes; deterministic services and staff decide. No invented prices, availability, diagnoses or inventory. Model IDs are configuration, verified against the provider.

**Bugs the tests caught (good interview stories)**
- **Connection-pool exhaustion:** Npgsql's default pool (100) equals PostgreSQL's default `max_connections`. A 100-request concurrency test produced 500s; the fix was an explicit `Maximum Pool Size`, plus a sizing rule in ADR 0002.
- **Antiforgery over plain HTTP:** in-memory tests used HTTPS; only the Playwright E2E against the real compose stack exposed that antiforgery refuses Secure-only cookies on `http://localhost`. Fixed with a narrow, local-only, off-by-default flag.
- **Mutation-testing the tests:** deliberately removing the RLS policy failed 6 tests, and a deliberate cross-module reference failed the architecture test. This proves the safety nets actually catch something.
- **Postgres init race:** `pg_isready` over the Unix socket reports ready during first-run init; probing over TCP fixed it.

**Process and dependency management**
- **Audit before commit:** a read-only audit against the plan's acceptance criteria, plus a "clean clone" build from only the files that would be committed.
- **Dependabot is not "merge everything":** it proposed .NET 11, Node 25 (non-LTS) and PostgreSQL 18 on day one. Each failed CI or violated policy. Major-version ignore rules were written so security fixes within the supported majors still flow.
- **Safe batch merging:** re-verify CI on the **exact current head** (Dependabot rebases after neighbouring merges), pin the head when merging, and verify `main` after each merge. The CI workflow's `cancel-in-progress` would otherwise cancel intermediate verification runs.
- **Read the real failure, then stop at what it proves:** #18 looked like an xUnit 4 break. The log shows a Testcontainers obsoletion turned into an error by warnings-as-errors. **[corrected]** That does not clear xUnit 4: a build failure hides everything after it.
- **[corrected] Stopping a task is not stopping its children:** kill the whole process tree, confirm it is gone, and only then read state.
- **Verify tool assumptions:** in `dotnet ef`, `-c` means `--context`, not configuration. GitHub CLI's `--match-head-commit` needs a full SHA. PowerShell deletes an env var set to `''`. Git Bash rewrites `/api/...` paths. Each surfaced as a real failure, and was diagnosed rather than worked around blindly.
