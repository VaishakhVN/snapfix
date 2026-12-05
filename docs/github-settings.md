# GitHub settings for the public repository

Prepared on 2026-12-04, before publication, and **applied on 2026-12-04** once the repository was public. Every setting was read
back, and a direct push to `main` was refused (GH013). Everything here is free for a public repository; a private repository
on the free plan rejects rulesets and branch protection (HTTP 403).

The commands use the GitHub CLI (`gh`) in a POSIX shell (Git Bash), signed in as the repository's owner. Each one can be
done in the web UI instead; the path is given.

## 1. Merges: squash only, branches deleted after merge
Settings → General → Pull Requests.
```sh
gh api -X PATCH repos/VaishakhVN/snapfix \
  -F allow_squash_merge=true -F allow_merge_commit=false -F allow_rebase_merge=false \
  -F delete_branch_on_merge=true -F allow_auto_merge=false
```

## 2. Ruleset on `main`, with the six required checks
Settings → Rules → Rulesets → New branch ruleset. The check names must match the CI job names exactly. `15368` is the GitHub
Actions app, so that no other app can report a check of the same name.

- No one bypasses the ruleset, the owner included. A change reaches `main` only through a pull request whose six checks
  passed on a branch that is up to date with `main`.
- No approving review is required: the only maintainer cannot approve their own pull request. The owner's approval stays the
  rule of the working agreement, given in the conversation before every merge.
- `main` cannot be deleted or force-pushed, and its history stays linear (squash merges).

```sh
gh api -X POST repos/VaishakhVN/snapfix/rulesets --input - <<'JSON'
{
  "name": "main",
  "target": "branch",
  "enforcement": "active",
  "conditions": { "ref_name": { "include": ["~DEFAULT_BRANCH"], "exclude": [] } },
  "bypass_actors": [],
  "rules": [
    { "type": "deletion" },
    { "type": "non_fast_forward" },
    { "type": "required_linear_history" },
    {
      "type": "pull_request",
      "parameters": {
        "required_approving_review_count": 0,
        "dismiss_stale_reviews_on_push": true,
        "require_code_owner_review": false,
        "require_last_push_approval": false,
        "required_review_thread_resolution": true,
        "allowed_merge_methods": ["squash"]
      }
    },
    {
      "type": "required_status_checks",
      "parameters": {
        "strict_required_status_checks_policy": true,
        "do_not_enforce_on_create": false,
        "required_status_checks": [
          { "context": "Frontend (lint, typecheck, unit tests, API types)", "integration_id": 15368 },
          { "context": "Backend (format, build, unit + integration tests)", "integration_id": 15368 },
          { "context": "End-to-end (docker compose + Playwright)", "integration_id": 15368 },
          { "context": "Production smoke (compose, HTTPS, accounts)", "integration_id": 15368 },
          { "context": "Backup and restore (encrypted, tested restore)", "integration_id": 15368 },
          { "context": "Upgrade (install, upgrade, failures, rollback)", "integration_id": 15368 }
        ]
      }
    }
  ]
}
JSON
```
Check: `gh api repos/VaishakhVN/snapfix/rules/branches/main` lists the five rules. A pull request shows the six checks as
**Required**.

### The Backup and restore and Upgrade checks
**Backup and restore (encrypted, tested restore)** became the fifth required check on 2026-12-04, with the owner's approval,
before PR #74 merged. **Upgrade (install, upgrade, failures, rollback)** became the sixth on 2026-12-05, with the owner's
approval, right after PR #80 merged (`main` had no Upgrade job before it; required earlier, it would have blocked every
other pull request). Read back: six contexts, enforcement active, no bypass actors, the other four rules unchanged. To change the required checks later, send the whole ruleset, edited, with
`gh api -X PUT repos/VaishakhVN/snapfix/rulesets/<ID> --input ruleset.json`. The ruleset's ID is in
`gh api repos/VaishakhVN/snapfix/rulesets`.

## 3. Security features
Settings → Advanced Security (or Code security).

| Feature | Why |
|---|---|
| Dependabot alerts and security updates | Known vulnerabilities in NuGet, npm and Actions dependencies. Version updates already run (`.github/dependabot.yml`) |
| Secret scanning, with push protection | A pushed key or token is found, and most are refused before they land |
| Private vulnerability reporting | A way to report a vulnerability without a public issue (see `SECURITY.md`) |
| Code scanning, CodeQL default setup | C#, JavaScript/TypeScript and the workflows. Not a required check at first: its findings are triaged before it may block merges |

```sh
gh api -X PUT repos/VaishakhVN/snapfix/vulnerability-alerts
gh api -X PUT repos/VaishakhVN/snapfix/automated-security-fixes
gh api -X PATCH repos/VaishakhVN/snapfix --input - <<'JSON'
{ "security_and_analysis": {
    "secret_scanning": { "status": "enabled" },
    "secret_scanning_push_protection": { "status": "enabled" } } }
JSON
gh api -X PUT repos/VaishakhVN/snapfix/private-vulnerability-reporting
gh api -X PATCH repos/VaishakhVN/snapfix/code-scanning/default-setup -f state=configured -f query_suite=default
```

## 4. Actions
Settings → Actions → General.
- **Fork pull request workflows:** require approval for all external contributors. CI uses no secrets, but a fork's workflow
  still runs code on GitHub's runners.
- **Workflow permissions:** read repository contents only, and do not let Actions create or approve pull requests. The
  workflow already asks for `contents: read` only.

```sh
gh api -X PUT repos/VaishakhVN/snapfix/actions/permissions/workflow \
  -f default_workflow_permissions=read -F can_approve_pull_request_reviews=false
```
Set the fork approval in the web UI. It is a single option under "Approval for running fork pull request workflows from
contributors".

## 5. The owner's account (not the repository)
Settings → Emails, on the owner's GitHub account:
- **Keep my email addresses private**, and **Block command line pushes that expose my email**.
- Commit with the GitHub no-reply address from then on. This repository's local Git configuration already uses it
  (`git config --local user.email "105293071+VaishakhVN@users.noreply.github.com"`). Commits made before publication keep the
  address they were made with: the history is not rewritten (the owner's decision).

## Later, not part of publication
- Pin the workflow's actions to commit SHAs (Dependabot keeps pins current).
- Make CodeQL a required check once its findings are triaged.
