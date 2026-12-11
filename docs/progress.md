# Progress log

Newest entry on top.

## Next up

- Nothing until game milestone M7. See `docs/backend.md`.

## 2026-12-12: Attribution guard

- `.githooks/commit-msg` refuses commits with a `Co-Authored-By` trailer or an AI attribution line (enable with `git config core.hooksPath .githooks`; done on SR's PC). The `Attribution` CI workflow fails a PR whose commits or body have one. Both use `tools/check-attribution.sh`.
- CI can only show a red check, not block the merge: required checks need branch protection, which costs GitHub Pro on a private repo (money rule). SR checks it before merging.

## 2026-12-11: dev branch flow

- `dev` is the default and integration branch, same flow as the game repo (`ashgate-game/docs/adr/0003-branching.md`).

## 2026-12-11: M1.1 Skeleton

- ASP.NET Core minimal API on .NET 10 with `GET /health`, xUnit test via WebApplicationFactory, CI on GitHub Actions.
- Decision: `adr/0001-aspnet-postgres.md`.
