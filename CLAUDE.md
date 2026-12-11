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
- Without a connection string the app still starts and serves `/health` and the contract. The first database use fails with a message naming the missing setting.
- **Contract:** `contract/openapi.json` is the committed API contract (version `v1`). `ContractTests` fails when the app's generated document differs from it. Every endpoint change ships with its contract diff.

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
