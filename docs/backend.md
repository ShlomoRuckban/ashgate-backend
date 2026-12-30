# Backend scope

The game's design lives in `ashgate-game/docs/design.md`. This file covers only what the backend owns.

## Owns

- **Accounts:** a dev login (name only, local network) during development; the Steam account later.
- **Roles:** Admin (everything, assigns roles, server control), Dev (game-master tools), Moderator (kick, mute, ban, logs; no item creation or character edits), Player.
- **Characters and progress:** level, XP, skill tree state, equipped skills, inventory, equipment and enhancement levels, rune board, currency.
- **The API contract:** an OpenAPI document versioned in this repo. The game reads it; breaking changes bump the version.

## Rules

- **Only game servers write progress.** Game clients never write progress. The only writes they make are account actions: log in, log out, Admin role changes, Moderator and Admin bans, and creating or deleting their own characters. Server-to-backend calls authenticate with a server credential; player-facing calls carry the player's session.
- Game rules (damage, drop rolls) run on the game servers through `Ashgate.Combat`, not here. The backend stores results and validates basic invariants (no negative counts, items exist, level within cap).
- Online only: there is no offline save path.

## Plan

| Task | What |
|---|---|
| M1.1 | Skeleton, `/health`, tests, CI (done) |
| M7.0 | Refine the M7 plan into `plan/M7-backend.md` |
| M7.1a | PostgreSQL and EF Core, test database, committed OpenAPI contract checked in CI |
| M7.1b | Accounts, dev login and sessions; Steam login designed, not wired |
| M7.2 | Roles and role checks |
| M7.3a | Characters: class, level, XP, currency |
| M7.5 | Server credential; only game servers can write progress |
| M7.4 | Game-side client (in `ashgate-game`) |
| M7.3b | Skill tree and skillbar state (after game M5) |
| M7.3c | Inventory, equipment, enhancement, runes (after game M6) |
| BE-1 (M8) | Game servers check a joining player's session; character reads name the owner |
| BE-3 (M8) | Account bans |

Tasks, dependencies and acceptance criteria: [`plan/M7-backend.md`](plan/M7-backend.md) and [`plan/M8-backend.md`](plan/M8-backend.md).
