# Backend scope

The game's design lives in `ashgate-game/docs/design.md`. This file covers only what the backend owns.

## Owns

- **Accounts:** a dev login (name only, local network) during development; the Steam account later.
- **Roles:** Admin (everything, assigns roles, server control), Dev (game-master tools), Moderator (kick, mute, ban, logs; no item creation or character edits), Player.
- **Characters and progress:** level, XP, skill tree state, equipped skills, inventory, equipment and enhancement levels, rune board, currency.
- **The API contract:** an OpenAPI document versioned in this repo. The game reads it; breaking changes bump the version.

## Rules

- **Only game servers write progress.** Game clients never call write endpoints. Server-to-backend calls authenticate with a server credential; player-facing calls carry the player's session.
- Game rules (damage, drop rolls) run on the game servers through `Ashgate.Combat`, not here. The backend stores results and validates basic invariants (no negative counts, items exist, level within cap).
- Online only: there is no offline save path.

## Plan

| Task | What |
|---|---|
| M1.1 | Skeleton, `/health`, tests, CI (done) |
| M7.1 | Accounts and dev login; Steam login designed, not wired |
| M7.2 | Roles and role checks |
| M7.3 | PostgreSQL schema and migrations (EF Core): characters, inventory, equipment, runes, progress |
| M7.4 | OpenAPI contract published; game-side client |
| M7.5 | Server credential; only game servers can write progress |

The M7 chats refine these tasks against what the game actually built (task M7.0).
