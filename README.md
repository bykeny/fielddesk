# FieldDesk

FieldDesk is a portfolio project: a support inbox for a company that sells hardware devices.
The goal is an AI agent that drafts replies from the product manuals for a human to approve.

**Today it has** an ASP.NET Core API, a PostgreSQL database with sample devices and tickets, and a search
over the product manual that is measured with labelled tickets. An AI agent reads a ticket, checks the device, searches
the manual, and ends with a cited draft, a question to the customer, a proposed device reset, or an escalation.
A human approves or rejects the reset. Then the agent continues and writes the reply. A human sends, edits or rejects
every draft. Resets and sending are simulated: no email leaves the app.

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
| `GET /tickets?status=&page=&pageSize=` | Lists tickets, newest first. Repeat `status` for several statuses |
| `GET /tickets/{id}` | One ticket with its device, messages and their citations |
| `POST /tickets` | Creates a ticket from `subject`, `body`, `customerEmail` and optional `deviceSerial` |
| `POST /messages/{id}/send` | Sends an AI draft, with an optional edited `body`. The ticket becomes `Resolved`, or `AwaitingCustomer` after a question |
| `POST /messages/{id}/reject` | Rejects an AI draft and escalates the ticket |
| `POST /tickets/{id}/replies` | Saves a person's reply (`body`) to an `Escalated` ticket and resolves it |
| `POST /tickets/{id}/agent-runs` | Runs the agent on a `New` ticket and returns the run. 503 without a Gemini key |
| `GET /agent-runs/{id}` | One run with its tool calls, draft, escalation reason or proposal |
| `POST /proposed-actions/{id}/approve` | Resets the device and continues the run. Needs `customerAcceptedDataLoss: true`, with an optional `note` |
| `POST /proposed-actions/{id}/reject` | Continues the run without a reset. Needs a `note` |

## Develop

You also need the .NET 10 SDK. Stop the `api` container first if it is running, because both use port 8080.

```
docker compose up -d db
dotnet run --project src/FieldDesk.Api -- seed
dotnet run --project src/FieldDesk.Api
```

- The database is on **port 5433** of your computer, not 5432, to avoid a local PostgreSQL.
- The OpenAPI document is at http://localhost:8080/openapi/v1.json, in Development only.
- Seeding only adds missing rows, except that a changed manual gets new chunks. To apply changes to existing entries in
  `seed/devices.json`, add `--reset-devices`. For `evals/cases.json`, run `docker compose down -v` first. **This deletes the local database**,
  including tickets you created.

## Agent

The agent uses `gemini-3.5-flash-lite` and needs your own Gemini API key. **Ticket text is sent to Google, so use
fictional data only.** Everything else works without a key.

- **Docker:** copy `.env.example` to `.env`, fill in the key, and start Compose again.
- **`dotnet run`:** `dotnet user-secrets set "Gemini:ApiKey" "<your key>" --project src/FieldDesk.Api`

Then run it on a ticket with the ID from `GET /tickets`:

```
curl -X POST http://localhost:8080/tickets/<id>/agent-runs
```

One run makes at most 8 model requests, and up to 4 more after a decision on a reset. The rules that matter are in
code, not only in the prompt: tools always use the ticket's own device, a draft can only cite sections the agent has
read, and a reset is only proposed if the device data allows it.

### Approve or reject a reset

If the run ends with a proposal, decide with the proposal's ID from the response:

```
curl -X POST http://localhost:8080/proposed-actions/<id>/approve -H "Content-Type: application/json" -d '{"customerAcceptedDataLoss": true}'
curl -X POST http://localhost:8080/proposed-actions/<id>/reject -H "Content-Type: application/json" -d '{"note": "Try one more sync first."}'
```

- A proposal expires after 24 hours. A decision counts only once: a second one gets 409.
- A reset is never repeated. If its result is unknown, for example after a timeout or a crash, the ticket goes to a human.
- The note of a rejection is sent to Google, because the agent reads it. The note of an approval is only stored.
- There is no login yet, so the name of the person who decides comes from the setting `SupportAgent:Name`.

**Approving changes the demo device**, so the agent cannot propose the same reset again. This restores all sample devices:

```
dotnet run --project src/FieldDesk.Api -- seed --reset-devices
docker compose run --rm seed seed --reset-devices
```

Use the first command with `dotnet run`, and the second one with Docker only.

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

## Agent eval

This runs the agent on the 10 smoke tickets and checks how each one ends. It uses your key and at most 80 model
requests, so CI does not run it. It creates a temporary ticket for each case and deletes it afterwards. Don't start the
API while it runs. If you approved a reset before, restore the devices first, or the reset case fails.

```
dotnet run --project src/FieldDesk.Api -- eval --suite smoke --out out/results.json
python evals/eval_gate.py --suite smoke --cases evals/cases.json --results out/results.json --thresholds evals/thresholds.json --baseline evals/baseline.json
```

Add `--case <id>` to run one case. `out/traces.json` shows the steps of every case.

## Test

Docker must be running, because the tests start their own PostgreSQL container.

```
dotnet test
```
