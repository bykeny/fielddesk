---
name: verify
description: Run FieldDesk's real commands and API against a throwaway database to check a change.
---

- Never run the `embeddings` command. It uses the user's Gemini key and quota.
- Start the database with `docker compose up -d --wait db`, then `dotnet build src/FieldDesk.Api`.
- Use a throwaway database: set `ConnectionStrings__Default` to
  `Host=127.0.0.1;Port=5433;Database=verify_a;Username=postgres;Password=postgres`. `seed` creates it. Drop it afterwards.
- Run commands with `dotnet run --no-build --project src/FieldDesk.Api -- seed` (or `eval --suite retrieval --out <file>`).
- To test bad input, copy `seed/manuals` to a temporary folder and set `Seed__ManualsPath`, `Seed__CasesPath` or
  `Embeddings__CachePath` to absolute paths.
- Run the API next to the Compose one with `-- --urls http://127.0.0.1:8099`. On Windows, stop it by the process ID that
  listens on that port, because stopping `dotnet run` can leave the app running.

Worth checking: `seed` twice (second run writes 0 rows), a changed slug (`eval` refuses until `seed` runs), and the
gate in `CLAUDE.md` on the eval output.
