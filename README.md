# ashgate-backend

Backend for Ashgate (working title): accounts, roles, characters, inventory, runes and progress. ASP.NET Core on .NET 10, PostgreSQL from milestone M7.

- Game repo and full design: `ShlomoRuckban/ashgate-game` (`docs/design.md`)
- Backend scope and plan: [`docs/backend.md`](docs/backend.md)
- Progress: [`docs/progress.md`](docs/progress.md)

```bash
dotnet build
dotnet test
dotnet run --project src/Ashgate.Backend   # GET /health
```
