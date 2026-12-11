# ashgate-backend

Backend for the Ashgate game. ASP.NET Core, .NET 10, PostgreSQL from M7.

## Read first

1. `docs/progress.md`, then `docs/backend.md`.
2. The game's design is in the `ashgate-game` repo (`docs/design.md`); if you need it and it isn't cloned next to this repo (`D:\Dev\Ashgate\ashgate-game`), use `gh repo clone ShlomoRuckban/ashgate-game`.
3. One task = one chat = one PR, the same workflow as the game repo (`ashgate-game/docs/plan/README.md`).

## Roles

Claude writes all code and opens PRs. SR reviews and merges. Never merge your own PR or push to `main`.

## Commands

```bash
dotnet build
dotnet test
dotnet run --project src/Ashgate.Backend
```

## Rules

- Only game servers write progress; clients never get write endpoints.
- Every endpoint is in the OpenAPI contract and has a test.
- Role checks happen in the backend for account and role management, and on game servers for in-game commands.
- Secrets never go in the repo (`appsettings.*.local.json` and `.env` are ignored).
- Commits authored as `SR`.

## Agents (.claude/agents)

Before opening a PR run `test-runner`, then `plan-reviewer`, and fix what they find.
