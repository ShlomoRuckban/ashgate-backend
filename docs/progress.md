# Progress log

Newest entry on top.

## Next up

- M7.1a (database, test setup, contract), once SR has answered the open questions on the M7.0 PR and a local PostgreSQL is set up. See `docs/plan/M7-backend.md`.

## 2026-12-12: M7.0 M7 plan refined

- Started early, alongside game M2: M7.1a, M7.1b, M7.2, M7.3a and M7.5 need nothing from the game. M7.1 is split into M7.1a (database, tests, contract) and M7.1b (accounts, dev login, sessions).
- `docs/plan/M7-backend.md` has the tasks, `Depends on:` and `Gate:` lines and acceptance criteria. M7.3 is split: M7.3a (characters: class, level, XP, currency) now; M7.3b (skill tree, skillbar) after game M5; M7.3c (items, runes) after game M6. Those two stay outlines until then.
- The OpenAPI contract moves into M7.1a as a committed `contract/openapi.json` that CI checks. M7.4 is now only the game-side client.
- No PostgreSQL or Docker on SR's PC yet; M7.1 needs one. The plan marks open choices "Open for SR".
- The game repo's `docs/plan/M3-M8-outline.md` still lists the old M7 split; this file supersedes it for M7.

## 2026-12-11: dev branch flow

- `dev` is the default and integration branch, same flow as the game repo (`ashgate-game/docs/adr/0003-branching.md`).

## 2026-12-11: M1.1 Skeleton

- ASP.NET Core minimal API on .NET 10 with `GET /health`, xUnit test via WebApplicationFactory, CI on GitHub Actions.
- Decision: `adr/0001-aspnet-postgres.md`.
