# Milestone 4: the review screen

Build the web app where a support agent works through tickets: read the problem, check the AI's draft against its
sources, then send, edit or reject it, and decide on reset proposals.

**Done means:** a stranger can open http://localhost:8080 after `docker compose up --build` and, without help, run the
agent on a ticket, check a draft against the manual, send it, and approve or reject a reset.

## Read first

- `CLAUDE.md`, `docs/schema.sql`, `docs/later.md`
- `Features/Tickets/`, `Features/Agent/AgentContracts.cs`, `AgentEndpoints.cs`, `ProposalDecisions.cs` and `Program.cs`
- `seed/manuals/trackpro-x2-manual.md` and the `input` of the tickets in `evals/cases.json`, for real content

Load the `frontend-design` skill before you plan the design. Then show me a plan with exact package versions and
anything unclear or contradictory, and wait for my approval.

## Scope

### 1. API additions
The screen needs a few things that the API doesn't offer yet.
- `GET /tickets/{id}` also returns `latestRunId` (null if there is none), and in `device` the current operating values:
  mode, ignition, power source, supply voltage, network, unsent records and failed syncs. Return named fields, not the
  raw JSON, because it also holds the simulated gateway's keys.
- One migration: nullable `decided_by` and `decided_at` on `ticket_messages`. Update `docs/schema.sql`.

| Endpoint | Body | Behaviour |
|---|---|---|
| `POST /messages/{id}/send` | optional `body` | Only for an `Ai` `Draft`. It becomes `Sent`. If the text was changed, keep the original in `ai_body` |
| `POST /messages/{id}/reject` | none | Only for an `Ai` `Draft`. It becomes `Rejected` and the ticket `Escalated`, so a person takes over |
| `POST /tickets/{id}/replies` | `body` | Only for an `Escalated` ticket. Saves an `Agent` `Sent` message. The ticket becomes `Resolved` |

- After sending, a draft makes the ticket `Resolved` and a question makes it `AwaitingCustomer`.
- Change message and ticket in one transaction with conditional updates, so two people can't both decide. The second gets
  409. Validate text like the other endpoints. `decided_by` comes from `SupportAgent:Name`.
- "Send" is simulated: no email leaves the app. Say so in the README and on the screen.

### 2. Web app (`web/`)
- React, TypeScript in strict mode, Vite, React Router and TanStack Query. Plain CSS with custom properties and CSS
  modules. **No component library and no Tailwind**, so the look is ours and I can explain all of it.
- Generate the API types from the OpenAPI document, commit them, and give me the command to update them.
- In development, Vite proxies to the API. In Docker, the API serves the built files, so there is one address and no CORS.
- The API already uses `/tickets`, so the pages use `/` and `/inbox/{ticketId}`. Only those paths may return the app. An
  unknown API path must still return a 404 ProblemDetails.

### 3. Screens
**Inbox:** subject, vehicle, customer, status, urgency and age, a status filter in the URL, and paging. Tickets that wait
for a human must be easy to spot.

**Ticket:** the main screen. The customer's message, the draft and its sources are visible together on a laptop at
1366 x 768, without switching tabs. Also the device's current values, and what the agent did, in plain words
("Checked the tracker", "Searched the manual for ..."), with refused steps shown as refused.

| Ticket status | What the person can do |
|---|---|
| New | Run the agent |
| Processing | Watch it work. Refresh every few seconds, also after a page reload |
| DraftReady | Send, edit then send, or reject. Without citations it is a question to the customer |
| AwaitingApproval | Approve or reject the reset |
| Escalated | See why, and write a reply |
| AwaitingCustomer, Resolved | Read only, including who decided, when, and the AI's original text if it was edited |

### 4. Deciding on a reset
This is the most dangerous action in the app, so the screen must make the consequence clear.
- Show the vehicle and serial, how many unsent records will be deleted, the agent's reason, the customer's own message
  and when the proposal expires.
- Approving needs a checkbox, never ticked in advance: the customer accepted losing these records. The button names the
  consequence, for example "Reset Truck 9 and delete 2,610 records".
- Rejecting needs a note. Say that the agent reads it, that it is sent to Google, and that it should be an instruction.
- Disable the buttons while a request is running. **Never retry a decision automatically.** After an error or a lost
  connection, load the current state first and show what really happened.
- Show the API's own message for 409 and 503.

### 5. Quality
- Ticket text, drafts and notes are untrusted: render them as text. Manual sections are Markdown with tables: render them
  without raw HTML.
- Works with the keyboard, has visible focus, labelled fields, WCAG AA contrast and `prefers-reduced-motion`. Status is
  never shown by colour alone. Usable down to 380 px wide.
- Real loading, empty and error states. An error says what happened and what to do.
- No invented data: no fake charts, statistics, avatars, confidence scores or activity.

## Design brief

**Who:** a support agent at a vehicle tracker company who handles tickets all day, mostly on a laptop, and is
responsible for what the AI sends. **The one job:** decide quickly and safely whether this draft is right. So the
relation between the draft and its evidence is the centre of the design. Spend the boldness there and keep the rest quiet.

**Where it should come from:** the real world of the product. Service manuals, wiring, fuses, LEDs, fleet vehicles and
workshops. Not "AI", and not a generic SaaS dashboard. It is a work tool: dense but calm, fast to scan, no marketing.

**Avoid, because these make it look generated:**
- purple or blue gradients, glass effects, glows, sparkle or robot icons, and "AI-powered" wording
- cream background with serif headlines and terracotta, or near-black with one neon accent
- everything in identical rounded cards with the same soft shadow, and rows of statistic tiles
- all-caps spaced labels, pill badges everywhere, monospace for small labels, emoji as icons
- a dot-separated line of metadata, arrows after link texts, and fade-in or hover-lift on everything
- the default font choice: choose a typeface for this product, host it locally, and say why

Wording: plain verbs and sentence case. A button says what happens, and the result uses the same word: "Send reply", then
"Reply sent".

**Two directions first.** Before building any React, make two clearly different static versions of the ticket screen as
plain HTML in `web/design/`, using the real ferry ticket ("Truck 2 offline since Friday") and its real manual sections.
For each one: 4-6 named colours, typefaces, layout idea, and the one memorable element. Take screenshots at 1366 and
380 px, criticise your own work against the list above, and fix it before you show me. Then stop, and I choose. Write the
chosen rules to `web/DESIGN.md` and delete both prototypes.

## Tests

API, with the existing setup:
1. Send, edited send and reject set message, ticket, `ai_body` and `decided_by` correctly.
2. Two people decide at the same time: one succeeds, one gets 409.
3. Each endpoint refuses the wrong message or ticket status, and invalid text.
4. The device values never contain the gateway's keys.
5. `/` and `/inbox/{id}` return the app, and an unknown API path still returns a 404 ProblemDetails.

Web, with Vitest, Testing Library and a mocked API:
6. Every ticket status shows the right actions, and only those.
7. Approving is impossible without the checkbox, and a double click sends one request.
8. After a failed approval the app loads the current state and doesn't send it again.
9. An edited draft sends the edited text. An unchanged one sends no body.
10. HTML in a ticket is shown as text.
11. The messages for 409 and 503 are shown.

CI builds the web app, checks types and runs these tests. Existing tests must keep passing. Don't change what they check.

## Out of scope

Login, real email, customer replies, SignalR, streaming, search, dark mode, statistics, uploads, Azure, and asking the
agent for a second draft. Put ideas in `docs/later.md`. Don't change the agent, its prompt, the labels or the thresholds.

## How to work

Build in five steps, and stop after each one so I can review and commit:

1. API additions (tests 1-4)
2. Two design directions. **I choose one**
3. Inbox and ticket screen, read only, plus running the agent
4. Sending, editing, rejecting, escalated replies, and the reset decision (tests 6-11)
5. Docker, CI, README and `CLAUDE.md` (test 5)

In steps 3-5, look at the real app in a browser at 1366 and 380 px, and show me screenshots. **I run everything that calls
Gemini myself.** For your own checks use tickets that already have a run, or mocked data. Never print the key.

At the end of each step give me:
- the test commands you ran and their real output
- 3-5 sentences on the decisions you made and why, as you would explain them in an interview
- the git commands for me to run

## Final check

1. All .NET and web tests, the web build, and the retrieval eval with its gate
2. Compose from an empty database without a key: the app opens, shows the tickets, and explains why the agent can't run
3. A list of what I should click through myself with real Gemini. Then stop.
