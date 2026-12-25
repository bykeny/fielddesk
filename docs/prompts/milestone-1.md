# Milestone 1: foundation and data

Build the foundation of FieldDesk: an ASP.NET Core API with a PostgreSQL + pgvector database, seeded
with a realistic support inbox. There is no AI in this milestone.

**Done means:** on a clean clone, `docker compose up --build` starts everything, and
`GET http://localhost:8080/tickets` returns the 10 seeded tickets.

## Read first

- `CLAUDE.md`: project rules
- `docs/schema.sql`: target database design
- `seed/devices.json`, `evals/cases.json`, `seed/manuals/trackpro-x2-manual.md`: seed data

Then show me a plan. Include the exact package versions you will use, checked against current docs or
NuGet, and list anything unclear or contradictory in these files. Wait for my approval.

## Scope

### 1. Solution
- .NET 10, nullable enabled, warnings as errors, a `.gitignore` and central package versions.
- `src/FieldDesk.Api` (minimal APIs) and `tests/FieldDesk.Tests` (xUnit).
- Folders: `Data/`, `Features/Tickets/`, `Features/Seeding/`. Create others only when needed.

### 2. Database
- Create only these tables from `docs/schema.sql`: `device_models`, `devices`, `manuals`,
  `manual_chunks`, `tickets`, `ticket_messages`.
- Leave out `ticket_messages.agent_run_id`. It arrives with `agent_runs` in Milestone 3.
- Match the column names, types, foreign keys, unique constraints, CHECK constraints and indexes of
  those tables. Store enums as text.
- Include the `vector` extension, the `vector(1536)` column, the generated `search_vector` column and
  both GIN indexes. `manual_chunks` stays empty until Milestone 2.
- One initial EF Core migration.

### 3. Seed command
`dotnet run --project src/FieldDesk.Api -- seed` applies migrations, loads the data, then exits.
- Load device models and devices from `seed/devices.json`. Store `status` in `simulated_status`.
- Load one ticket and one customer message per case in `evals/cases.json`, using `input` only.
  Leave category and urgency null. Never persist or log `expected`.
- If `device_serial` is set, link the device and its model. If it is null, leave both null.
- Create each ticket ID deterministically from the case `id`. Set `created_at` to `as_of` minus a
  different number of minutes per ticket, so the order is stable.
- Running it twice must not create duplicates or delete tickets created through the API.
- Fail with a clear message and a non-zero exit code if a file is missing or a serial is unknown.
- The normal API start must not migrate or seed.

### 4. Endpoints
| Endpoint | Behaviour |
|---|---|
| `GET /health` | 200 when the database is reachable, otherwise 503 |
| `GET /tickets?status=&page=&pageSize=` | Newest first. Default page size 20, maximum 100 |
| `GET /tickets/{id}` | Ticket, device summary and messages in order. 404 if missing |
| `POST /tickets` | Takes subject, body, customerEmail and optional deviceSerial. Returns 201 |

- Validate input and return ProblemDetails for errors. An unknown serial returns 400.
- Use DTOs, never entities. Avoid N+1 queries. Pass cancellation tokens.
- Show OpenAPI in Development only.

### 5. Docker and CI
- `docker-compose.yml` with `db` (`pgvector/pgvector:pg17`, health check, named volume), a one-off
  `seed` service, and `api` on port 8080, which starts only after `seed` succeeds.
- Multi-stage Dockerfile, non-root user.
- `.github/workflows/ci.yml`: build and test on pull requests and pushes to `main`.

### 6. README
Short: what the project is, how to run it, how to test it. Don't claim features that don't exist yet.

## Tests

Use Testcontainers with `pgvector/pgvector:pg17`, not SQLite or the EF in-memory provider.

1. The migration applies to an empty database and the `vector` extension exists.
2. Seeding creates 1 device model, 8 devices, 10 tickets and 10 messages.
3. Seeding twice gives the same counts and keeps a ticket created through the API.
4. No seeded ticket has a category or urgency, and no response contains the word `expected`.
5. The Van 14 ticket links to `TPX2-00257`. The "tracker" ticket has no device.
6. `GET /tickets` sorts newest first, filters by status and limits page size.
7. `GET /tickets/{id}` returns the message and device, and 404 for an unknown ID.
8. `POST /tickets` returns 201 for valid input and 400 for an empty body, a bad email or an unknown serial.
9. The database rejects an invalid ticket status.

## Out of scope

AI, embeddings, manual chunking, search, agent tables, eval tables, authentication, React, SignalR,
Azure and Terraform. Don't create empty placeholders for them.

## How to work

Build in four steps, and stop after each one so I can review and commit:

1. Solution, entities and migration (test 1, 9)
2. Seed command (tests 2-5)
3. Endpoints (tests 6-8)
4. Docker, CI and README

At the end of each step give me:
- the test command you ran and its real output
- 3-5 sentences on the decisions you made and why, as you would explain them in an interview
- the git commands for me to run

## Final check

After step 4, run these and show the output:
1. `dotnet build -warnaserror` and `dotnet test`
2. `docker compose down -v`, then `docker compose up --build -d` (this removes only this project's local data)
3. `curl http://localhost:8080/health` and `curl http://localhost:8080/tickets`
4. `docker compose run --rm seed`, then `/tickets` again: still 10 tickets

Then list anything you left out or are unsure about.
