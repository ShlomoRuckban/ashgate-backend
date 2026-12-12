# Progress log

Newest entry on top.

## Next up

- M7.2 (PR #17) and M7.3a (PR #16) are in review, then M7.5. See `docs/plan/M7-backend.md`.

## 2026-12-12: M7.3a Characters

- New table `Characters` (migration `Characters`): owning account (cascade delete), name, `NameKey`, class, advanced class (null until M7.3b), level, XP, currency, created time. Check constraints keep level 1 to 20 and XP and currency at 0 or more. Endpoints, all needing a session: `GET /characters`, `POST /characters`, `GET /characters/{id}`, `DELETE /characters/{id}`. Contract updated.
- Names reuse the account approach: ASCII letters, digits and `_`, 3 to 12, a lowercased `NameKey` with a unique index. The shared check moved to `Accounts/NameRules.cs`; `AccountNames` calls it. Create has no name pre-check: the unique index decides, and its violation (`IX_Characters_NameKey`) returns 409, so a race is a 409, not a 500. Delete is a hard delete, so the name is free again at once.
- Class is the `CharacterClass` enum (`Warrior` only), a string enum in the contract and a string column. `Json/ExactNameEnumConverter.cs` reads only the exact, case-sensitive names: `JsonStringEnumConverter` also took numbers (`0` became Warrior) and any case (`warrior`). Decision: exact case. An OpenAPI schema transformer (`AddEnumNameSchemas`) lists the names, since a custom converter carries no schema. `name` and `class` are `[JsonRequired]` and non-nullable, so the contract shows them required and non-nullable. The handler reads the body itself (binding answered a bad body with an empty 400, no content type): a missing or null field, an unknown class or bad JSON gets a ValidationProblem (`class` or `body` key), and a null or invalid name gets one with a `name` key. `Accepts<CreateCharacterRequest>()` puts the body in the contract, so a non-JSON Content-Type gets an empty 415 from routing.
- Limit: `Characters:MaxPerAccount` (default 4), read through `IOptions` at request time; zero or negative stops the app at startup. Decision: creating past the limit returns 422, so a client can tell it apart from 409 "name taken" by status alone. Create locks the account row (`SELECT ... FOR UPDATE`) in a transaction before counting, so parallel creates can't pass the limit.
- Another account's character returns 404 on `GET` and `DELETE`, the same as a missing one. The created time is truncated to microseconds, so the `POST` response equals later reads from PostgreSQL.
- XP and currency are `bigint`. Advanced class is a nullable string up to 32 characters; M7.3b decides its values.
- For M7.5: game servers need read access to any character and the progress write; the character endpoints are a group with `RequireAuthorization()` in `Characters/CharacterEndpoints.cs`.
- Checks run: `dotnet build` and `dotnet test` (81 tests, 3 runs green, no leftover test databases). Red-first: removing `FOR UPDATE` fails the parallel-limit test; removing `RequireAuthorization()` fails the 401 and session tests; removing the unique-violation catch fails both 409 tests. `UPDATE_CONTRACT=1 dotnet test` regenerated the contract, and a plain run then matched it.
- Errors: every 400, 409 and 422 from `POST /characters` is `application/problem+json` (`TypedResults.Problem` with `ProducesProblem` in the contract). The create path's 401 for a missing account uses `TypedResults.Challenge()`, so it carries `WWW-Authenticate: Bearer` like the handler's 401s. That path can't be reached today (deleting an account cascades its sessions), so it has no test.
- Agent runs: test-runner passed (81 tests, no leftover test databases). plan-reviewer approved with contract points: the class converter took numbers and any case, 409 and 422 were `application/json`, the request fields showed as nullable, and that 401 lacked `WWW-Authenticate`. All four were fixed, plus the empty binding 400 found while fixing the second. Red-first: the number, `"0"`, wrong-case and leading-space class tests, the two 409/422 problem+json checks and the bad-body problem+json check all failed before the fix; switching back to `JsonStringEnumConverter` fails 7 tests and removing `[JsonRequired]` from `Class` fails the missing-class test. 87 tests then passed, 2 runs, no leftover test databases, and the regenerated contract matched a plain run.
- pr-reviewer round 1 requested changes: a try-it note in the PR body, this file's "Next up", the enum schema step touching every enum (now only enums that use `ExactNameEnumConverter`, so M7.2's `AccountRole` keeps its own schema; `EnumSchemaTests` fails under the old every-enum rule), and `await using` for the startup test's factory. All fixed. The try-it steps were run against a local app on a throwaway database (dropped afterwards). 88 tests passed, 2 runs, no leftover test databases.

## 2026-12-12: M7.1b Accounts, dev login and sessions

- New tables `Accounts` and `Sessions` (migration `Accounts`). Endpoints: `POST /auth/dev-login`, `POST /auth/logout`, `GET /accounts/me`. Contract updated, with a `Session` bearer security scheme on the endpoints that need a session.
- Dev login is on only when `Auth:DevLogin:Enabled` is true (default false; `appsettings.Development.json` sets it to true), else 404. The body is read in the handler after that check, so a disabled dev login is a 404 whatever the body. When enabled, a body that isn't a JSON object with a string `name` gets 400. The request body is put in the contract by an OpenAPI transformer, because `Accepts<T>()` would make routing answer 415 before the handler runs.
- Decision: "letters" in the name rules means ASCII `A-Z` and `a-z`, so `héllo` is rejected. Uniqueness ignoring case uses a lowercased `NameKey` column with a unique index, not an ICU collation. Login with another case (`bob` after `Bob`) reuses the account and keeps the name as first typed. M7.3a can reuse the same approach for character names.
- Sessions: 32 random bytes, base64url, sent as `Authorization: Bearer <token>`. Only the SHA-256 is stored. Expiry is `Auth:SessionLifetime` (a TimeSpan, default 7 days). A zero or negative value stops the app at startup (`ValidateOnStart`). Logout sets `RevokedAt`. Each login deletes that account's expired and revoked sessions, so the table doesn't grow without bound.
- Settings are bound through `IOptions<AuthOptions>`, resolved after `Build()`, so test overrides apply. The app uses `TimeProvider` (tests swap in `TestClock` to check expiry).
- The session handler looks up sessions only on endpoints that require authorization, so `/health` and the contract work without a connection string, even with a stray bearer token. A 401 carries `WWW-Authenticate: Bearer`. A dev-login body with an unknown charset gets 400.
- For M7.2: `GET /accounts/me` returns `AccountResponse` (id, name, createdAt); add the role there. The account id is the `NameIdentifier` claim (`SessionAuthenticationHandler.AccountId`).
- For M7.5: the OpenAPI transformer in `Auth/OpenApiSecurity.cs` marks every endpoint with `RequireAuthorization` as needing `Session`. A server-key scheme needs its own marking there.
- `dotnet ef migrations add` needs `ConnectionStrings:Ashgate` set (any value; it doesn't connect). In a worktree without the local settings file, prefix the command with `ConnectionStrings__Ashgate="Host=localhost;Database=unused"`.
- Steam login is designed in `docs/adr/0002-login.md`; no Steam code. Status Proposed until SR accepts it. Its "Check when Steam is wired" list holds the unverified points, including whether SR's Steam account can register a Web API key without a store purchase (money rule). With Steam, Admin bootstrap must key on SteamID64, not names, and live sessions per account must be capped.
- Agent runs: test-runner passed (31 tests, then 39, no leftover test databases). plan-reviewer round 1 found 7 issues: an Admin-bootstrap hole in the ADR, the ADR status, unverified "free" claims, a stale "Next up", disabled dev login returning 400 for a bad body, unbounded live sessions, and `OpenApiSecurity` marking `[AllowAnonymous]` endpoints. 1 to 6 were fixed in 072ef35 and 7 is left for M7.5. Round 2 approved with low-severity notes. pr-reviewer round 1 requested changes: record these runs, an imperative PR title, and four nits (a stray token on `/health` hitting the database, startup validation of `Auth:SessionLifetime`, a 500 on an unknown charset, no `WWW-Authenticate` header). All were fixed with failing-first tests.

## 2026-12-12: Hands-off workflow

- Same setup as the game repo, at SR's request: chats merge task PRs into `dev` on a `pr-reviewer` APPROVE with green CI. `.claude/hooks/guard-merge.py` enforces this, and `gh pr merge` is allowed in `.claude/settings.json`. Releases into `main` stay SR's.
- The hook started as the game repo's copy and is now stricter, after the plan-reviewer found bypasses that also exist in the game's copy. Only the exact `gh pr merge <n> --squash`, run from this repo's folder, gets through (no URL, `-R`, `GH_REPO`, `cd`, variables or extra flags such as `--auto`). API, GraphQL and alias merges are blocked. The `no-attribution` check must be present. A crash in the hook now blocks instead of passing. More push forms to `dev`/`main` are denied in `settings.json`.
- The hook can't tell who posted a `## pr-reviewer:` comment, because every chat posts as SR. Only `pr-reviewer` writes that header (said in the agent and the skill).
- `.claude/agents/pr-reviewer.md` is written for this repo: security, the contract, server-only progress writes, migrations, a test for every endpoint.
- `/run-milestone M7` (`.claude/skills/run-milestone/`) runs the milestone from one chat. It treats game dependencies (M7.3b, M7.3c) as blocked until the game tasks are merged, skips M7.4 (it lives in the game repo), and stops with a status line when only blocked tasks are left.
- "When to stop and ask SR" in `CLAUDE.md` adds security choices that change who can read or write what. Non-blocking questions go to the game repo's pinned **Decisions for SR** issue. New label `needs-SR` in this repo.
- To undo: restore the `gh pr merge` deny in `.claude/settings.json`.

## 2026-12-12: M7.1a Database, test setup and the contract

- EF Core 10.0.15 with Npgsql 10.0.4. `AshgateDbContext` has no tables yet; the `Initial` migration only creates EF's history table. Accounts come in M7.1b. `dotnet-ef` is a local tool (`.config/dotnet-tools.json`).
- The connection string is read when a DbContext is first created. Without one the app still serves `/health` and the contract, and the first database use names the missing setting.
- Tests: `PostgresFixture` creates `ashgate_test_<guid>` per test class and drops it, also after a failure (checked). A killed run leaves one behind; the cleanup command is in `CLAUDE.md`. All tests use `BackendFactory`, which runs the app in the `Testing` environment (a test checks this), so a developer's local settings file is never loaded. CI adds a `postgres:18` service container.
- For M7.1b: settings that tests override (for example `Auth:DevLogin:Enabled`) must be read at request or options time, not at the top of `Program.cs` before `Build()`. Test overrides only apply once the host is built.
- CI installs the newest .NET 10.0.x runtime. If a runtime patch changes the generated OpenAPI text, `ContractTests` fails on an unrelated PR; regenerate the contract then. `/openapi/v1.json` is served in every environment on purpose, because the game reads it.
- Contract: built-in ASP.NET Core OpenAPI at `/openapi/v1.json`, committed as `contract/openapi.json`. `ContractTests` fails on any difference (checked by renaming `/health`). `UPDATE_CONTRACT=1 dotnet test` rewrites it.
- Local dev database: role `ashgate`, database `ashgate_dev`, password only in the ignored `appsettings.Development.local.json`. Setup steps are in `CLAUDE.md`, "Database".
- For M7.1b: the contract's `info.title` is the default `Ashgate.Backend | v1`, and `servers` is `http://localhost/` from the test host. Set a real title if wanted. The game-side client (M7.4) shouldn't rely on `servers`.

## 2026-12-12: M7.0 M7 plan refined

- Started early, alongside game M2: M7.1a, M7.1b, M7.2, M7.3a and M7.5 need nothing from the game. M7.1 is split into M7.1a (database, tests, contract) and M7.1b (accounts, dev login, sessions).
- `docs/plan/M7-backend.md` has the tasks, `Depends on:` and `Gate:` lines and acceptance criteria. M7.3 is split: M7.3a (characters: class, level, XP, currency) now; M7.3b (skill tree, skillbar) after game M5; M7.3c (items, runes) after game M6. Those two stay outlines until then.
- The OpenAPI contract moves into M7.1a as a committed `contract/openapi.json` that CI checks. M7.4 is now only the game-side client.
- SR's decisions: native PostgreSQL; up to 4 characters per account; character names 3 to 12 characters and account names 3 to 16, letters, digits and `_`; character names unique across all accounts, ignoring case, freed on delete; clients may make account writes (log in, log out, Admin role changes, create or delete own characters) but never write progress (`CLAUDE.md` and `backend.md` reworded). No open questions left.
- PostgreSQL 18.7 is installed on SR's PC (winget, service `postgresql-x64-18`, localhost only). The `postgres` superuser password is in `%APPDATA%\postgresql\pgpass.conf`, so `psql -h localhost -U postgres -w` works without a prompt. M7.1a creates the app's own database role.
- The game repo's `docs/plan/M3-M8-outline.md` still lists the old M7 split; this file supersedes it for M7.

## 2026-12-12: Attribution guard

- `.githooks/commit-msg` refuses commits with a `Co-Authored-By` trailer or an AI attribution line (enable with `git config core.hooksPath .githooks`; done on SR's PC). The `Attribution` CI workflow fails a PR whose commits or body have one. Both use `tools/check-attribution.sh`.
- CI can only show a red check, not block the merge: required checks need branch protection, which costs GitHub Pro on a private repo (money rule). SR checks it before merging.

## 2026-12-11: dev branch flow

- `dev` is the default and integration branch, same flow as the game repo (`ashgate-game/docs/adr/0003-branching.md`).

## 2026-12-11: M1.1 Skeleton

- ASP.NET Core minimal API on .NET 10 with `GET /health`, xUnit test via WebApplicationFactory, CI on GitHub Actions.
- Decision: `adr/0001-aspnet-postgres.md`.
