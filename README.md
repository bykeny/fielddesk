# FieldDesk

FieldDesk is a portfolio project: a support inbox for a company that sells hardware devices.
The goal is an AI agent that drafts replies from the product manuals for a human to approve.

**Today it has** an ASP.NET Core API, a PostgreSQL database with sample devices and tickets, and a search
over the product manual that is measured with labelled tickets. No AI writes replies yet, and the search has
no endpoint yet.

## Run it

You need Docker.

```
docker compose up --build
```

This starts the database, loads the sample data and the manual, then starts the API on http://localhost:8080.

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
- Seeding only adds missing rows, except that a changed manual gets new chunks. To apply changes to existing entries in `seed/devices.json` or
  `evals/cases.json`, run `docker compose down -v` first. **This deletes the local database**,
  including tickets you created.

## Search

The manual is split at its headings. A search combines three rankings, for one device model at a time:

- **Exact error codes**, such as E-204. These count three times as much.
- **Full-text search** in PostgreSQL.
- **Vector similarity** with pgvector, using `gemini-embedding-2`.

The embeddings are stored in `seed/embeddings.json`, so seeding, the eval and the tests need no API key.
After changing a manual or the text of a ticket in `evals/cases.json`, update that file with your own
Gemini API key, then commit it:

```
dotnet user-secrets set "Gemini:ApiKey" "<your key>" --project src/FieldDesk.Api
dotnet run --project src/FieldDesk.Api -- embeddings
```

## Retrieval eval

This checks whether the search finds a correct section for the labelled tickets. It needs Python 3 and a seeded
database.

```
dotnet run --project src/FieldDesk.Api -- eval --suite retrieval --out out/results.json
python evals/eval_gate.py --suite retrieval --cases evals/cases.json --results out/results.json --thresholds evals/thresholds.json --baseline evals/baseline.json
```

CI runs the same two commands.

## Test

Docker must be running, because the tests start their own PostgreSQL container.

```
dotnet test
```
