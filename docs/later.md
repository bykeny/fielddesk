# Later

Ideas and known issues that are outside the current milestone.

## API

- Empty `?page=` and `?pageSize=` return 400, while an empty `?status=` is accepted.
- Device serials are case-sensitive.
- `/tickets` returns 500 after about 4 seconds when the database is down. 503 would be better.

## Evals

- Set `hit_at_5` in `evals/thresholds.json` back to `min` 0.90 once 50 cases have an expected source.
- Once there are 50 cases, set `outcome_accuracy` back to `min` 0.88 / `min_n` 50 and `escalation_recall` back to `min`
  0.95 / `min_n` 15.
- Starting the API during an agent eval marks the eval's active run as `Failed`, because startup recovery assumes that
  nothing else runs the agent.
- The eval traces have no timings or retry counts, so a slow case can't be explained.
- Killing the agent eval (not Ctrl+C, which is handled) leaves one ticket in the inbox.

## Agent

- A draft can tell the customer to update the firmware without the conditions: about 15 minutes, main power, ignition on
  and a network connection.
- A ticket without a device that names a variant with a space, such as "TrackPro X2 Pro", is treated as a TrackPro X2.
  Variants with a hyphen are not. Any normal word can follow the name, so this needs a list of known variants.
- After a rejection whose note asks the customer to do something the manual doesn't explain, such as exporting trips, the
  agent escalates instead of passing the request on. This is safe, but more cautious than intended.

## Resets

- If the database answer is lost while a decision is saved, the request fails and the ticket waits for the next API start,
  which escalates it. A check while the API is running would find it sooner.
- An expired proposal is only escalated when somebody tries to decide on it, or at the next API start.
- After a reset with an unknown result, approvals for the same device are blocked for 25 hours. Let a human record that
  the device was checked, which ends the block early.
- While a reset runs, the ticket still has the status `AwaitingApproval`, so the inbox shows "Reset to decide" for these
  seconds. The ticket itself shows that the reset is running.
- Restoring the devices also deletes the idempotency keys of the simulated gateway, because they are in the same column.

## Manuals

- Removing a manual from `manuals.json` leaves its rows in the database. Renaming its `file` fails, because the old
  rows still use the same source keys. Until then, run `docker compose down -v` and seed again.
