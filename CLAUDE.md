# ashgate-backend

Backend for the Ashgate game. ASP.NET Core, .NET 10, PostgreSQL from M7.

## Money rule (overrides everything else)

**Never do anything that could cost SR money.** If spending becomes unavoidable, stop and ask SR first, saying what it costs and what the free alternatives are. This includes hosted databases, cloud services, VPS, paid packages or APIs, GitHub Actions minutes beyond the free quota (use `ubuntu-latest` only), and any billing setting. Run PostgreSQL locally (free) unless SR decides otherwise.

## Board

Tasks are tracked as issues on the "Ashgate" GitHub project (https://github.com/users/ShlomoRuckban/projects/2), mirroring the plan. Same card workflow as the game repo (`ashgate-game/docs/plan/README.md`).

## Read first

1. `docs/progress.md`, then `docs/backend.md`, then your task in `docs/plan/`.
2. The game's design is in the `ashgate-game` repo (`docs/design.md`); if you need it and it isn't cloned next to this repo (`D:\Dev\Ashgate\ashgate-game`), use `gh repo clone ShlomoRuckban/ashgate-game`.
3. One task = one chat = one PR, the same workflow as the game repo (`ashgate-game/docs/plan/README.md`), except that this repo has no `designer` agent and no playtest gates.

## Roles

- **Claude writes all code**, tests and docs, opens PRs, and merges task PRs into `dev` under the rules in "Merging" below.
- **The `pr-reviewer` agent does the code review** of every PR and posts its verdict as a PR comment.
- **SR is involved only at the critical points** listed in "When to stop and ask SR". SR can still read code or merge anything whenever they want.
- Never push to `main` or `dev` directly.

This is the same hands-off setup as the game repo, adopted here at SR's request (2026-12-12). If it causes trouble, go back to "SR merges every PR" by restoring the `gh pr merge` deny in `.claude/settings.json`.

## Merging

A chat may squash-merge its own task PR into `dev` with `gh pr merge <n> --squash` when all of these hold. The hook `.claude/hooks/guard-merge.py` checks them and blocks the merge otherwise; never work around it.
- The PR targets `dev`. Releases (`dev` → `main`) and hotfixes into `main` are always merged by SR.
- CI is green on the PR's head commit, including `Attribution`. CI (`build-test`) runs when a PR opens and after each merge into `dev`, not on every push (one run per review round); `Attribution` still runs on every push and body edit. After any later push, start CI once the local review round is done and before `pr-reviewer`, by turning the PR into a draft and back: `gh pr ready <n> --undo && gh pr ready <n>`. A `gh workflow run` run isn't linked to the PR, so it doesn't count.
- The latest `pr-reviewer` comment is APPROVE for the current head commit.
- The PR doesn't have the `needs-SR` label.
- No commit on the PR has a `Co-Authored-By` trailer and the body has no AI attribution line.

After merging, pull `dev` and check that CI on `dev` is green. If `dev` breaks, fixing it comes before any other task.

## When to stop and ask SR

Stop, label the PR (or issue) `needs-SR`, and say why in a comment only when:
1. The design has to change (`docs/backend.md` or the game's `design.md` would need editing).
2. Something could cost money (money rule).
3. A security choice that changes who can read or write what (new roles, a new kind of caller, opening an endpoint to clients).
4. `pr-reviewer` still requests changes after 3 rounds.
5. A milestone's release PR is ready.
6. A decision that would be expensive to undo (for example dropping or rewriting stored data).

Anything else: choose the option you'd recommend, record it in `docs/progress.md`, and keep going. Post non-blocking questions as a comment on the pinned **Decisions for SR** issue in the game repo, one comment per question, phrased so "yes" accepts what you did.

## Commands

```bash
dotnet build
dotnet test                                    # needs the local PostgreSQL (below)
dotnet run --project src/Ashgate.Backend       # serves /health and the contract at /openapi/v1.json
UPDATE_CONTRACT=1 dotnet test                  # rewrite contract/openapi.json after an endpoint change; commit it
dotnet tool restore                            # once per clone: installs dotnet-ef from .config/dotnet-tools.json
dotnet ef migrations add <Name> --project src/Ashgate.Backend --output-dir Data/Migrations
dotnet ef database update --project src/Ashgate.Backend
```

## Database

- PostgreSQL 18 runs on SR's PC as the Windows service `postgresql-x64-18`, localhost only. Tools: `C:\Program Files\PostgreSQL\18\bin\` (`psql`).
- The `postgres` superuser password is in `%APPDATA%\postgresql\pgpass.conf`. `psql` and Npgsql read it automatically.
- **Tests** connect as `postgres` (password from pgpass) or with `ASHGATE_TEST_ADMIN_CONNECTION`. Each test class that uses `PostgresFixture` creates a database `ashgate_test_<guid>` and drops it afterwards, also when a test fails. A killed run (debugger stop, Ctrl+C) leaves its database behind. List them with `psql -h localhost -U postgres -w -c "select datname from pg_database where datname like 'ashgate_test_%';"` and remove each with `drop database "<name>" with (force);` when no tests are running. If PostgreSQL isn't reachable, the database tests fail with "Test PostgreSQL is not reachable"; that is a setup problem, not a code failure. CI sets the variable for its `postgres` service container.
- **The app** reads `ConnectionStrings:Ashgate`. Locally it lives in the ignored `src/Ashgate.Backend/appsettings.Development.local.json` (role `ashgate`, database `ashgate_dev`). A new clone creates both:
  ```bash
  psql -h localhost -U postgres -w -c "create role ashgate login password '<new password>';" -c "create database ashgate_dev owner ashgate;"
  ```
  Then write `{"ConnectionStrings":{"Ashgate":"Host=localhost;Port=5432;Database=ashgate_dev;Username=ashgate;Password=<new password>"}}` to that file and run `dotnet ef database update`.
- **Game server key:** game servers send `X-Game-Server-Key: <key>`, one of `GameServers:Keys`. Without keys no server is accepted. For local runs add `"GameServers":{"Keys":["<key>"]}` to the same ignored local file; make the key with `python -c "import secrets; print(secrets.token_urlsafe(32))"`. Keys shorter than 32 characters stop the app at startup.
- **Chest cap:** `Items:MaxPendingChests` in `appsettings.json` (default 200, 1 to 500, else the app stops at startup) is the most unopened chests a save may hold. Change it together with the game's cap, which must never exceed it: when lowering, lower the game's cap first; when raising, raise this setting first.
- Without a connection string the app still starts and serves `/health` and the contract. The first database use fails with a message naming the missing setting.
- **Contract:** `contract/openapi.json` is the committed API contract (version `v1`). `ContractTests` fails when the app's generated document differs from it. Every endpoint change ships with its contract diff.

## Rules

- Only game servers write progress; clients never write progress. The only writes a client may make are account actions: log in, log out, Admin role changes, Moderator and Admin bans, and creating or deleting its own characters.
- Every endpoint is in the OpenAPI contract and has a test.
- Role checks happen in the backend for account and role management, and on game servers for in-game commands.
- Secrets never go in the repo (`appsettings.*.local.json` and `.env` are ignored).
- Same branch flow as the game repo: task branches `<type>/<task-id>-<short-name>` from `dev`, squash-merged PRs into `dev`, milestone release PRs `dev` → `main` with a tag. Never push to `main` or `dev` directly. To catch up with `dev`, merge `origin/dev` into your branch; never rebase a pushed branch (force-push is denied).
- **Worktrees** (SR, 2026-12-16): the chat that creates a worktree, itself or through an agent's `isolation: "worktree"`, keeps track of it and removes it when its work is done: once its PR is merged, or once a worktree with no PR (a throwaway build or check) is no longer needed. First check that nothing would be lost: `git status` shows no uncommitted work, and nothing is unpushed (with a merged PR, `HEAD` is the PR's head commit; with no PR, `git log origin/dev..HEAD` is empty). Then stop the agent if it is still running; if `git worktree list` shows the worktree `locked`, run `git worktree unlock <path>` (only for a worktree this chat or its agent created). Run `git worktree remove <path>`, then `git branch -D` the task branch and the agent's own `worktree-agent-<id>` branch, which `isolation: "worktree"` creates next to it (the latter only if `git log origin/dev..worktree-agent-<id>` is empty). Never touch a worktree another chat created, unless that chat handed it over in "Next up" in `docs/progress.md`. A worktree whose PR is still open, or with uncommitted or unpushed work, stays.
- Commits authored as `SR`.
- No `Co-Authored-By` trailer or other AI attribution in commit messages or PR bodies. The `commit-msg` hook in `.githooks/` refuses such commits; enable it once per clone with `git config core.hooksPath .githooks`. The `Attribution` CI workflow checks every PR's commits and body, including later edits to the body.

## Agents (.claude/agents)

Before opening a PR, run them in this order and fix what they find:
1. `test-runner`: builds, runs all tests, reports failures.
2. `plan-reviewer`: checks the diff against `docs/backend.md`, the task's acceptance criteria, the ADRs and the game's design.

After opening the PR (and after every push that answers a review):
3. `pr-reviewer`: reviews the PR on GitHub (diff, body, CI, board card) against the rules here and the acceptance criteria, and posts APPROVE, REQUEST CHANGES or WAITING as a PR comment. On REQUEST CHANGES, fix, push and run it again. Stop after 3 rounds that still request changes and ask SR. On APPROVE, merge under "Merging".

To run a milestone, use the `run-milestone` skill (`/run-milestone M7`). One chat runs about 10 tasks; a bigger milestone continues in a new chat with the same command.
