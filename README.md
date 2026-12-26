# FieldDesk

FieldDesk is a support inbox for a company that sells vehicle trackers. An AI agent reads each ticket, checks the
tracker, searches the product manual and prepares an answer. **A person decides on everything it prepares.**

![A ticket with a draft reply. Lines connect the firmware versions and the error code in the draft to the manual and to the tracker's values.](docs/images/draft.png)

The agent ends a ticket in one of four ways:

- **A draft reply** that cites the manual. The screen connects codes, versions and numbers in the draft to the places
  where the same text was found. A person sends, edits or rejects it.
- **A question to the customer**, if something is missing. A person sends, edits or rejects it too.
- **A request to reset the tracker**, which deletes data. A person sees what would be lost and approves or rejects it.
- **A handover**, for example if the manual has no answer. A person writes the reply.

![A request to reset a tracker. It names the 2,610 records that would be deleted, lists each rule with the tracker's current value, and needs a confirmation.](docs/images/reset.png)

This is a portfolio project. The company, the customers and the trackers are invented, there is no login, and **sending
and resetting are simulated**: no email leaves the app. It is built with ASP.NET Core, PostgreSQL with pgvector, React
and Gemini.

## Run it

You need Docker.

```
docker compose up --build
```

Then open http://localhost:8080. You see an inbox with sample tickets and can read all of them.

To run the agent, you need your own Gemini API key. **Ticket text is sent to Google, so use fictional data only.** Copy
`.env.example` to `.env`, fill in the key, and start Compose again. Then open a ticket and choose "Run the agent".

On the first run, the `seed` log shows `Failed executing DbCommand` for `__EFMigrationsHistory`.
This is harmless: EF Core looks for its history table before creating it.

## API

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

You also need the .NET 10 SDK and Node.js 22. Stop the `api` container first if it is running, because both use port 8080.

```
docker compose up -d db
dotnet run --project src/FieldDesk.Api -- seed
dotnet run --project src/FieldDesk.Api
```

In a second terminal, start the web app and open http://localhost:5173:

```
cd web
npm ci
npm run dev
```

- With `dotnet run`, the API does not serve the web app. Only the Docker image contains the built files.
- After changing the API, run `npm run api:types` in `web/` while the API is running. It updates the web app's types.
- The rules for the look of the app are in `web/DESIGN.md`.
- The database is on **port 5433** of your computer, not 5432, to avoid a local PostgreSQL.
- The OpenAPI document is at http://localhost:8080/openapi/v1.json, in Development only.
- Seeding only adds missing rows, except that a changed manual gets new chunks. To apply changes to existing entries in
  `seed/devices.json`, add `--reset-devices`. For `evals/cases.json`, run `docker compose down -v` first. **This deletes the local database**,
  including tickets you created.

## Agent

The agent uses `gemini-3.5-flash-lite`. With `dotnet run`, set your key like this:

```
dotnet user-secrets set "Gemini:ApiKey" "<your key>" --project src/FieldDesk.Api
```

You can also run it without the web app, on a ticket with the ID from `GET /tickets`:

```
curl -X POST http://localhost:8080/tickets/<id>/agent-runs
```

One run makes at most 8 model requests, and up to 4 more after a decision on a reset. The rules that matter are in
code, not only in the prompt: tools always use the ticket's own device, a draft can only cite sections the agent has
read, and a reset is only proposed if the device data allows it.

### Approve or reject a reset

If the run ends with a proposal and you don't use the web app, decide with the proposal's ID from the response:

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

Docker must be running, because the .NET tests start their own PostgreSQL container. No test calls Gemini.

```
dotnet test
```

The web app's tests use a mocked API:

```
cd web
npm test
```
