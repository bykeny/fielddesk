# FieldDesk

AI support agent for hardware companies. A ticket comes in, the system finds evidence in the
manuals, and drafts a cited reply or escalates. A human approves every reply and risky action.
Portfolio project, so I must be able to explain every line in an interview.

## Commands
- Start everything: `docker compose up --build`
- Database only: `docker compose up -d db`
- Build: `dotnet build -warnaserror`
- All tests (Docker must be running): `dotnet test`
- One test class: `dotnet test --filter FullyQualifiedName~ClassName`
- Migrate and seed: `dotnet run --project src/FieldDesk.Api -- seed`
- Restore the demo devices, for example after approving a reset: `dotnet run --project src/FieldDesk.Api -- seed --reset-devices`
- Retrieval eval (needs a seeded database): `dotnet run --project src/FieldDesk.Api -- eval --suite retrieval --out out/results.json`
- Gate: `python evals/eval_gate.py --suite retrieval --cases evals/cases.json --results out/results.json --thresholds evals/thresholds.json --baseline evals/baseline.json`
- Agent eval (calls Gemini, **only the user runs it**): `dotnet run --project src/FieldDesk.Api -- eval --suite smoke --out out/results.json`,
  with `--case <id>` for one case. Then the same gate with `--suite smoke`. `out/traces.json` shows each step.
- Web app, in `web/`: `npm ci` once, then `npm run dev` (http://localhost:5173, needs the API on port 8080), `npm test`, `npm run build`
- After an API change, with the API running: `npm run api:types`. Commit `web/src/api/schema.d.ts`.
- Update the embedding cache: `dotnet run --project src/FieldDesk.Api -- embeddings`. Only the user runs this, because it uses their API key.

## Architecture decisions
- One API project organised by feature. No MediatR, repositories, AutoMapper or extra layer projects.
- Add an interface only when a test needs a fake.
- EF migrations own the database. `docs/schema.sql` is the target design, never run it directly.
- The API serves the built web app from `wwwroot`, which only the Docker image has. Only `/` and `/inbox/{id}` return it.
- The web app uses plain CSS modules. No component library, no Tailwind. `web/DESIGN.md` has the rules for the look.
- `docs/hybrid-search.sql` is tested SQL. Port it, don't redesign it.
- The agent uses Microsoft.Extensions.AI with a hand-written loop. No Semantic Kernel or Agent Framework.
- Chat history is stored as `json`, not `jsonb`, because key order matters when it is loaded.

- A proposal is saved as `Executing` before the gateway is called, and never becomes `Pending` again. Only the save after a
  reset is retried, never the reset.
- The web app never repeats a decision. After an error it loads the ticket and describes what really happened.
- Once a human has decided on a proposal, a failure escalates the ticket. It never goes back to `New`.

## Gotchas
- `ResetRules` has two texts for each rule: `Requirement` for the model, `Sentence` for people. Only change the second one freely.
- In web tests, use `doubleClick` from `fakeApi.tsx`. Two `fireEvent.click` calls also pass without the double-click guard.
- Approving a reset changes the demo device. Restore it before the agent eval, or the E-512 case fails.
- A paused run keeps the prompt it started with, because the system prompt is part of its saved history.
- `evals/cases.json` is both the demo inbox and the labelled test set. Only `id`, `input` and `smoke`
  may be loaded. Never store, return or log `expected`, or the agent could see the answers.
- PostgreSQL full-text search splits "E-204" into pieces. Error codes use the `error_codes` array.
- Increase the version in the first line of `Features/Agent/AgentPrompt.md` with every change. Tune it on `dev` cases only.
- The SDK silently replaces a lost Gemini thought signature with a dummy one. `ChatHistoryTests` compares the real bytes.
- A running API locks the build output. Stop it before `dotnet build`, or add `--artifacts-path <folder>`.
- For offline devices, `seed/devices.json` holds the last known values, not live ones.

## Git
- Never run `git add`, `commit`, `push`, `merge`, `rebase`, `reset` or `tag`. Read-only git is fine.
- Never add yourself as author, co-author or contributor, in commits, PRs, code or docs.
- When a step is done, print the exact git commands for me to run, with a short commit message.

## Working style
- Build only what the current milestone asks for. Put other ideas in `docs/later.md`.
- Don't weaken, skip or delete a test to make it pass. Stop and tell me instead.
- Show the command you ran and its real output when you say something works.
