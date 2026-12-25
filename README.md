# FieldDesk

FieldDesk is a portfolio project: a support inbox for a company that sells hardware devices.
The goal is an AI agent that drafts replies from the product manuals for a human to approve.

**Today it is the foundation only:** an ASP.NET Core API and a PostgreSQL database with sample devices
and tickets. There is no AI yet.

## Run it

You need Docker.

```
docker compose up --build
```

This starts the database, loads the sample data, then starts the API on http://localhost:8080.

On the first run, the `seed` log shows `Failed executing DbCommand` for `__EFMigrationsHistory`.
This is harmless: EF Core looks for its history table before creating it.

| Endpoint | What it does |
|---|---|
| `GET /health` | 200 if the database is reachable, otherwise 503 |
| `GET /tickets?status=&page=&pageSize=` | Lists tickets, newest first |
| `GET /tickets/{id}` | One ticket with its device and messages |
| `POST /tickets` | Creates a ticket from `subject`, `body`, `customerEmail` and optional `deviceSerial` |

## Develop

You also need the .NET 10 SDK. Stop the `api` container first if it is running, because both use port 8080.

```
docker compose up -d db
dotnet run --project src/FieldDesk.Api -- seed
dotnet run --project src/FieldDesk.Api
```

- The database is on **port 5433** of your computer, not 5432, to avoid a local PostgreSQL.
- The OpenAPI document is at http://localhost:8080/openapi/v1.json, in Development only.
- Seeding only adds missing rows. To apply changes to existing entries in `seed/devices.json` or
  `evals/cases.json`, run `docker compose down -v` first. **This deletes the local database**,
  including tickets you created.

## Test

Docker must be running, because the tests start their own PostgreSQL container.

```
dotnet test
```
