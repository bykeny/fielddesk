# Milestone 3B: approving a reset and continuing the run

A human approves or rejects the agent's reset proposal. An approved reset runs once on a simulated device.
Then the paused run continues from its saved history and writes the reply. Replies are still not sent.

**Done means:** with the E-512 ticket I can approve the reset, see that the device was reset exactly once, and
get a draft that tells the customer what happened. I can also reject one, and the draft or escalation respects
my note.

## Read first

- `CLAUDE.md`, `docs/schema.sql`, `docs/prompts/milestone-3a.md`
- Everything in `Features/Agent/`, `Features/Evals/AgentEval.cs` and `Data/ProposedAction.cs`
- The E-512 and "Restart and remote reset" sections of the manual

Then show me a plan with anything unclear or contradictory, and wait for my approval. I expect no new packages
and no migration. If you think one is needed, say why.

## The one rule behind everything

**A reset deletes data for good, so when in doubt, never do it twice.** No crash, double click, retry or restart
may cause a second reset, and none may send a ticket back to `New` after a human has decided.

## Scope

### 1. Device gateway
- `IDeviceGateway.ResetAsync(deviceId, idempotencyKey, cancellationToken)`. The key is the proposal's ID.
- It can end in three ways: success, a definite failure, or unknown (for example a timeout, when the device may
  have been reset). Every unexpected error counts as unknown.
- `SimulatedDeviceGateway` acts like an external system, with its own scope and transaction. A reset clears the last
  error and sets `unsent_records` and `failed_syncs` to 0. The same key twice changes the device only once.
- `seed --reset-devices` restores the device rows from `seed/devices.json`. Without it, seeding still changes no
  device. I need this to repeat the demo, and because the E-512 eval case needs the original device data.

### 2. Approve
1. Refuse with 503 if there is no Gemini key, before anything changes, because the run could not continue.
2. Claim the proposal with one conditional update: `Pending` and not expired becomes `Executing`, with who and when.
   If no row changes, nothing else happens.
3. Read the device again and check the same reset rules as in `ProposeResetAsync`. Keep the rules in one place.
   If they no longer hold, don't call the gateway. The proposal becomes `Failed`.
4. Call the gateway with its own time limit, not the HTTP request's token.
5. On success, save these in one transaction: `Succeeded` with the result, the new tool result in the history, the run
   `Running` and the ticket `Processing`. Then continue the loop.
6. On a definite failure (`Failed`) or an unknown result (`Unknown`), don't ask the model. Escalate the run and the
   ticket in code, with a reason that says clearly whether the device may have been reset.

### 3. Reject
- One conditional update from `Pending` to `Rejected`, with who, when and the note. In the same transaction, update the
  history and set the run to `Running`. Then continue the loop. The gateway is never called.

### 4. Expiry
- Approving or rejecting an expired proposal marks it `Expired`, escalates the run and ticket, and returns 409.
- Startup recovery does the same for all expired proposals.

### 5. Continuing the run
- The history now has the result `waiting_for_approval`, which the model has never seen. Replace exactly that result
  with the real one: `reset_done`, or `rejected` with the note. Change nothing else, especially not the thought
  signatures. Results are matched by position, so keep their order.
- Use the same loop, tools and checks as a new run. Don't copy the loop.
- After a decision `ResetDevice` is not offered, and is refused if the model calls it anyway. A run has at most one
  proposal.
- **Step limit:** the loop checks `StepCount == MaxSteps`. A proposal made at step 8 would continue at step 9 and never
  stop. Give the continuation up to 4 more model calls, and make the check safe above the limit.
- The continuation gets a new time limit and doesn't stop when the HTTP client disconnects.
- **Failure after a decision:** a run that fails now must not set the ticket to `New`, because a new run could propose
  the same reset. Set the run and ticket to `Escalated`, keep the technical error in `error`, and say in the reason
  whether the reset was done.

### 6. Startup recovery
| Found at startup | Becomes |
|---|---|
| Proposal `Executing` | `Unknown`. Run and ticket `Escalated`. Never executed again |
| Run `Running` with a decided proposal | Run and ticket `Escalated` |
| Run `Running` without a proposal | As today: `Failed`, ticket `New` |
| Run `AwaitingApproval`, not expired | Unchanged |

### 7. Endpoints
| Endpoint | Body | Behaviour |
|---|---|---|
| `POST /proposed-actions/{id}/approve` | `customerAcceptedDataLoss`, optional `note` | 200 with the run after it continued |
| `POST /proposed-actions/{id}/reject` | `note` | 200 with the run after it continued |

- `customerAcceptedDataLoss` must be `true`, otherwise 400. Code can't check the consent, so the human confirms it.
- `note` is required for a rejection, at most 1,000 characters, without NUL characters.
- 404 for an unknown ID. 409 if already decided or expired. 503 without a key.
- There is no login yet, so `decided_by` comes from a setting (`SupportAgent:Name`), never from the request.
- The proposal in `GET /agent-runs/{id}` also shows the device's serial and label, its current unsent records, who
  decided, when, the note and the result.

### 8. Prompt, version 5
Add short general rules for what follows a decision:
- After `reset_done`: tell the customer that the reset was done and that unsent data was deleted, and what to check now,
  if the manual says so.
- After `rejected`: never say or suggest that a reset was done or will be done. Use the note to answer or escalate.
  Don't quote the note to the customer, because it is internal.

Don't mention any test ticket.

### 9. Docs
Update the README and `CLAUDE.md` briefly, including that approving changes the demo device and how to restore it.

## Tests

Use a fake gateway and the scripted chat client. Never call Gemini.

1. Approve: one gateway call with the proposal's ID, then a draft, with the right statuses everywhere.
2. Two approvals at the same time: one 200, one 409, one gateway call. The same for approve against reject.
3. Reject: no gateway call, the device is unchanged, and the model gets the note.
4. Only the one tool result changed in the history. Compare everything else, including the signature bytes.
5. The device no longer meets the rules at approval: no gateway call, escalated.
6. A definite failure and a timeout: `Failed` and `Unknown`, escalated, no model call, never retried.
7. The model fails after an approved reset: `Escalated`, never `New`, and a new run on the ticket gets 409.
8. Saving fails right after the gateway succeeded: nothing resets the device again, also after a restart.
9. An expired proposal can't be approved or rejected, and escalates.
10. Each row of the recovery table.
11. A proposal at step 8 can continue, and still stops at the new limit.
12. `ResetDevice` after a decision is not offered and is refused.
13. The HTTP client disconnects during approval: the work still finishes.
14. No key, missing consent, empty note and unknown ID give 503, 400, 400 and 404, and change nothing.
15. The simulated gateway with the same key twice changes the device once.
16. `seed --reset-devices` restores a reset device. Normal seeding doesn't.

For 7 and 8, show me that the test fails without the protection. Existing tests must keep passing. Don't change what
they check.

## Out of scope

React, sending or editing replies, login, real devices, background workers, notifications, more risky actions and new
eval cases. Put ideas in `docs/later.md`.

## How to work

Build in four steps, and stop after each one so I can review and commit:

1. Gateway, shared reset rules and `seed --reset-devices` (tests 15, 16)
2. Approve, reject, expiry and continuing the run (tests 1-9, 11, 12)
3. Endpoints and startup recovery (tests 10, 13, 14)
4. Prompt version 5 and docs

Where a test in step 2 needs an endpoint, test the class directly and add the HTTP test in step 3.

**I run everything that calls Gemini myself.** Never print the key or ask me to paste it.

At the end of each step give me:
- the test command you ran and its real output
- 3-5 sentences on the decisions you made and why, as you would explain them in an interview
- the git commands for me to run

## Final check

1. `dotnet build -warnaserror`, `dotnet test`, and the retrieval eval with its gate
2. Compose starts from an empty database without a key
3. Give me PowerShell commands to test one approval and one rejection with real Gemini, including restoring the device in
   between, and the command for one smoke eval with its gate. Then stop.

Don't change the labels, the manual or the thresholds.
