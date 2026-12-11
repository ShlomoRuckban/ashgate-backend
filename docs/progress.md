# Progress log

Newest entry on top.

## Next up

- M7.1a (database, test setup, contract), once SR has answered the open questions on the M7.0 PR and merged it. See `docs/plan/M7-backend.md`.

## 2026-12-12: M7.0 M7 plan refined

- Started early, alongside game M2: M7.1a, M7.1b, M7.2, M7.3a and M7.5 need nothing from the game. M7.1 is split into M7.1a (database, tests, contract) and M7.1b (accounts, dev login, sessions).
- `docs/plan/M7-backend.md` has the tasks, `Depends on:` and `Gate:` lines and acceptance criteria. M7.3 is split: M7.3a (characters: class, level, XP, currency) now; M7.3b (skill tree, skillbar) after game M5; M7.3c (items, runes) after game M6. Those two stay outlines until then.
- The OpenAPI contract moves into M7.1a as a committed `contract/openapi.json` that CI checks. M7.4 is now only the game-side client.
- SR's decisions: native PostgreSQL; up to 4 characters per account; character names at most 12 characters long; character names unique across all accounts, ignoring case, freed on delete; clients may make account writes (log in, log out, Admin role changes, create or delete own characters) but never write progress (`CLAUDE.md` and `backend.md` reworded). Other open choices are marked "Open for SR" in the plan.
- PostgreSQL 18.7 is installed on SR's PC (winget, service `postgresql-x64-18`, localhost only). The `postgres` superuser password is in `%APPDATA%\postgresql\pgpass.conf`, so `psql -h localhost -U postgres -w` works without a prompt. M7.1a creates the app's own database role.
- The game repo's `docs/plan/M3-M8-outline.md` still lists the old M7 split; this file supersedes it for M7.

## 2026-12-11: dev branch flow

- `dev` is the default and integration branch, same flow as the game repo (`ashgate-game/docs/adr/0003-branching.md`).

## 2026-12-11: M1.1 Skeleton

- ASP.NET Core minimal API on .NET 10 with `GET /health`, xUnit test via WebApplicationFactory, CI on GitHub Actions.
- Decision: `adr/0001-aspnet-postgres.md`.
