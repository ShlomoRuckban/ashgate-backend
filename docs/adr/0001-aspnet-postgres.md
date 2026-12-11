# 0001: ASP.NET Core and PostgreSQL, separate from the game

Date: 2026-12-11. Status: accepted.

## Decision

The backend is its own service and repo: ASP.NET Core on .NET 10 with PostgreSQL (EF Core). Game servers call it over a versioned REST API described by OpenAPI.

## Why

- Same language as the game (C#), so contracts and validation code can be shared later.
- Testable without the game running.
- Keeps the game repo's Git LFS weight out of the backend.
- Character progress lives server-side, so all players share one source of truth.
