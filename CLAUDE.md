# ashgate-backend

Backend for the Ashgate game. ASP.NET Core, .NET 10, PostgreSQL from M7.

## Money rule (overrides everything else)

**Never do anything that could cost SR money.** If spending becomes unavoidable, stop and ask SR first, saying what it costs and what the free alternatives are. This includes hosted databases, cloud services, VPS, paid packages or APIs, GitHub Actions minutes beyond the free quota (use `ubuntu-latest` only), and any billing setting. Run PostgreSQL locally (free) unless SR decides otherwise.

## Board

Tasks are tracked as issues on the "Ashgate" GitHub project (https://github.com/users/ShlomoRuckban/projects/2), mirroring the plan. Same card workflow as the game repo (`ashgate-game/docs/plan/README.md`).

## Read first

1. `docs/progress.md`, then `docs/backend.md`, then your task in `docs/plan/`.
2. The game's design is in the `ashgate-game` repo (`docs/design.md`); if you need it and it isn't cloned next to this repo (`D:\Dev\Ashgate\ashgate-game`), use `gh repo clone ShlomoRuckban/ashgate-game`.
3. One task = one chat = one PR, the same workflow as the game repo (`ashgate-game/docs/plan/README.md`).

## Roles

Claude writes all code and opens PRs. SR reviews and merges. Never merge your own PR or push to `main` or `dev`.

## Commands

```bash
dotnet build
dotnet test
dotnet run --project src/Ashgate.Backend
```

## Rules

- Only game servers write progress; clients never write progress. The only writes a client may make are account actions: log in, log out, Admin role changes, and creating or deleting its own characters.
- Every endpoint is in the OpenAPI contract and has a test.
- Role checks happen in the backend for account and role management, and on game servers for in-game commands.
- Secrets never go in the repo (`appsettings.*.local.json` and `.env` are ignored).
- Same branch flow as the game repo: task branches `<type>/<task-id>-<short-name>` from `dev`, squash-merged PRs into `dev`, milestone release PRs `dev` → `main` with a tag. Never push to `main` or `dev` directly.
- Commits authored as `SR`.
- No `Co-Authored-By` trailer or other AI attribution in commit messages or PR bodies. The `commit-msg` hook in `.githooks/` refuses such commits; enable it once per clone with `git config core.hooksPath .githooks`. The `Attribution` CI workflow checks every PR's commits and body, including later edits to the body.

## Agents (.claude/agents)

Before opening a PR run `test-runner`, then `plan-reviewer`, and fix what they find.
