# Milestone 2: manual ingestion and hybrid search

Split the product manual into chunks, embed them, and find the right section for a ticket by combining
exact error codes, full-text search and vector similarity. Measure the result with the labelled tickets.
There is no chat model and no agent in this milestone.

**Done means:** on a clean clone with **no API key**, `docker compose up --build` loads the manual, the
retrieval eval runs, and a correct section is in the top 5 for at least 6 of the 7 tickets that have one.

## Read first

- `CLAUDE.md`, `docs/schema.sql`, `docs/hybrid-search.sql`
- `seed/manuals/trackpro-x2-manual.md`, `evals/eval_gate.py`
- The code in `Features/Seeding/`, `Data/ManualChunk.cs`, and the existing tests

Then show me a plan. Include exact package versions, checked against NuGet, and anything unclear or
contradictory. Use Google's official `Google.GenAI` package and check that it provides an
`IEmbeddingGenerator`. If it doesn't, write a small adapter instead of adding an unofficial package.
Wait for my approval.

The tables already exist, so I expect no new migration. If you think one is needed, say why in the plan.

## Scope

### 1. Manual manifest and chunker (`Features/Knowledge/`)
- Add `seed/manuals/manuals.json`. One entry per manual: `file`, `device_model`, `kind`, `slug`, `title`.
  Ours is `trackpro-x2-manual.md`, `TrackPro-X2`, `Manual`, `manual`, "TrackPro X2 Troubleshooting Manual".
- Start a new chunk at every `##` and `###` heading. A chunk ends at the next `##` or `###`.
- Ignore the text before the first `##`. Skip headings with no text of their own.
- `source_key` is `{device model, lower case}/{slug}#{heading slug}`. For the heading slug, use lower case,
  replace every run of characters outside a-z and 0-9 with one `-`, and trim `-` from both ends.
- Fill `error_codes` from the **heading only**. The LED table mentions many codes and would match too often.
- Convert CRLF to LF before chunking or hashing, so Windows and Linux produce the same chunks and hashes.
- Our manual gives 16 chunks. Two chunks with the same `source_key` must fail with a clear error.

### 2. Embeddings
- Model `gemini-embedding-2` on the Gemini API free tier, 1536 dimensions, from configuration.
- This model has no task type setting. The task goes in the text, in the formats given below.
- Send one text per request and check that each request returns exactly one vector of 1536 values. Several
  texts in one request may be merged into a single vector.
- The free tier has low rate limits. On a 429, wait and retry a few times, then save what is done and exit
  with a clear message, so a second run continues from there.
- Use `IEmbeddingGenerator<string, Embedding<float>>` with a wrapper that checks a committed cache file first
  (`seed/embeddings.json`). On a miss it calls Gemini if a key is configured. Without a key it fails and
  says exactly what to run.
- Cache key: SHA-256 of model, dimensions and text. Value: the float32 bytes as base64. Sort the keys, so
  diffs stay small. The file must not contain the original text.
- `dotnet run --project src/FieldDesk.Api -- embeddings` adds missing entries for all manual chunks and
  all eval queries, removes unused ones, writes the file, and prints how many were added, kept and removed.
  It needs no database. No other command writes this file.
- The text embedded for a chunk is `title: {heading} | text: {content}`. The search text for a ticket is its
  subject, a newline, then its body, and the text embedded for it is `task: search result | query: {search text}`.
  Full-text search and the code regex use the search text without that prefix. Keep each format in one
  shared method, so the cache, seed, search and eval always agree.
- The key is read from `Gemini:ApiKey`, set with `dotnet user-secrets`. Never print it, log it or ask me
  to paste it. **I run the `embeddings` command myself.** Don't run it, because it uses my key and quota.

### 3. Loading manuals
- `seed` also loads the manuals and chunks. It must work offline, using only the cache.
- `content_hash` covers the normalised manual text, the embedding model and a chunker version constant.
- If the hash is unchanged, do nothing. If it changed, replace that manual's chunks in one transaction.
  This is the one exception to "existing rows are never changed".
- An unknown device model, a missing file or a missing embedding fails before anything is written.
- Mount the manuals and the cache read-only into the `seed` container.

### 4. Hybrid search
- `HybridSearch.SearchAsync(queryText, deviceModelId, cancellationToken)` returns up to 5 results: chunk ID,
  source key, heading, content, exact match, score and distance.
- Port `docs/hybrid-search.sql` unchanged, with every value passed as a parameter. Don't compose LINQ on top.
- Find codes in the query with `\bE-?(\d{3})\b`, ignoring case, and normalise them to `E-204`.
- The device model is required. Searching across all models is not supported.
- Don't use `score` as a confidence value. It only reflects rank.

### 5. Retrieval eval
- `dotnet run --project src/FieldDesk.Api -- eval --suite retrieval --out out/results.json` needs a seeded
  database and never calls Gemini.
- For each case, get the device model from `device_serial` and run the search. If there is no serial, return
  an empty list, because the app will ask the customer instead of searching.
- Write the format that `evals/eval_gate.py` reads:
  `{"meta": {...}, "cases": [{"id": "...", "retrieval": {"returned": ["source-key", ...]}}]}`
- The .NET code must not read `expected`. Only the Python gate compares results with labels.
- If a relative `--out` path is given, resolve it from the directory where I ran the command.

### 6. CI and docs
- Add a CI job that starts the database, seeds, runs the retrieval eval and then the gate. No secrets.
- Update the README (how search works, how to run the eval, when to rerun `embeddings`) and the command list
  in `CLAUDE.md`. Keep both short, and don't claim features that don't exist yet.

## Tests

Automated tests never call Gemini. Use a fake generator with hand-made vectors where ranking matters.

1. The chunker gives 16 chunks for our manual, and every `source_key` is unique.
2. "Error codes" and "Firmware notes" give no chunk, because they have no text of their own.
3. The E-204 chunk has the key `trackpro-x2/manual#e-204-sim-not-detected` and only the code `E-204`.
   The "Status LEDs" chunk has no codes.
4. CRLF and LF versions of a manual give identical chunks and hashes.
5. The cache wrapper returns a cached vector without calling the inner generator, and fails clearly on a
   miss without a key.
6. **The committed cache covers every current chunk and every eval query.** This catches a manual edited
   without rerunning `embeddings`.
7. Seeding an empty database loads 1 manual and 16 chunks in one run. Seeding again changes nothing.
8. A changed manual replaces its chunks and leaves no old ones.
9. "e204" and "E-204" both put the E-204 chunk first with an exact match.
10. With two device models that both define E-204, a search returns only chunks of the requested model.
11. A query with no matching words still returns vector results, and a query of only stop words doesn't fail.
12. The eval output has one entry per case and doesn't contain `expected`.

Existing tests must keep passing. Update their setup if needed, but not what they check.

## Out of scope

Chat models, the agent, drafting, triage, citations, a search endpoint, reranking, a vector index, PDF
parsing, an upload UI, eval tables and React. Put ideas in `docs/later.md`.

## How to work

Build in four steps, and stop after each one so I can review and commit:

1. Manifest and chunker (tests 1-4)
2. Embedding cache and the `embeddings` command (test 5). Then tell me how to set my key and run it.
   Test 6 can only pass after I've done that.
3. Loading manuals and hybrid search (tests 6-11)
4. Retrieval eval, CI and docs (test 12)

At the end of each step give me:
- the test command you ran and its real output
- 3-5 sentences on the decisions you made and why, as you would explain them in an interview
- the git commands for me to run

## Final check

After step 4, run these and show the output:
1. `dotnet build -warnaserror` and `dotnet test`
2. `docker compose down -v`, then `docker compose up --build -d`, with no API key in the environment
   (this removes only this project's local data)
3. The retrieval eval, then:
   `python evals/eval_gate.py --suite retrieval --cases evals/cases.json --results out/results.json --thresholds evals/thresholds.json --write-baseline evals/baseline.json`
4. A table with each ticket that has a correct section, and the rank of its first correct result

If fewer than 6 of the 7 are in the top 5, stop and show me the misses. **Don't change the manual, the
labels, the weights or the SQL to improve the number.**
