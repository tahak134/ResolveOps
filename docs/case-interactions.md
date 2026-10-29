# Case messages and intake commands

This slice adds persistent case interaction to the [local replacement workflow](manual-replacement.md). It remains Development/Testing-only: tenant URLs are record scoping, not authentication, and `local-operator` is a fixed development actor.

## Append a message

Use the case Location returned by creation, replacing `<case-location>` below (for example `http://localhost:18180/api/v1/tenants/11111111-1111-1111-1111-111111111111/cases/<case-id>`).

```bash
curl '<case-location>'
curl -i -X POST '<case-location>/messages' \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: message-example-1' \
  -d '{"body":"Customer reports a cracked handle.","origin":"customer_reply","expectedVersion":1}'
```

`expectedVersion` must be the current case version from GET; `1` above is valid only for an untouched case. Origins are `operator_note` and `customer_reply`. Both are recorded by the server-assigned `local-operator`; customer origin does not claim an authenticated customer session. Bodies are trimmed, nonempty text up to 8,000 UTF-16 characters with no NUL. Actor/status/extra fields cannot be supplied.

First submission returns 201 with a readable message Location. Reusing its key and canonical content returns the original record with 200, even if the supplied version is now stale. Changed body/origin with that key returns 409 `idempotency_conflict`. Keys are scoped to the case and message endpoint. A correction is a new record/key, not an edit/delete.

Messages, their audit references, and the incremented case version commit atomically. Message sequence is the case version at append time; it may have gaps because commands and replacement events also increment that version. Text is untrusted evidence only: recording a reply does not execute a remedy, grant approval, resume a case, or resolve it. Notes may be appended to terminal cases without reopening them.

## Version-checked intake

```bash
curl -i -X POST '<case-location>/workflow/commands' \
  -H 'Content-Type: application/json' -H 'Idempotency-Key: intake-example-1' \
  -d '{"action":"start_investigation","reason":"Review the reported damage.","expectedVersion":1}'
```

Read the current version before each new command. Supported transitions:

| Action | From | To |
|---|---|---|
| start_investigation | open | investigating |
| request_information | investigating | awaiting_information |
| resume_investigation | awaiting_information | investigating |
| escalate | open / investigating / awaiting_information | escalated |

Reason is required, trimmed, at most 1,000 characters, and recorded in audit history. Successful commands return their persisted ID, action, reason, resulting status, and committed version with 200. Read a command at `<case-location>/workflow/commands/<command-id>`.

An identical command/key replays its original result, not a newer case projection. Changed action/reason on the same key returns 409. A new request using a stale version returns 409 `version_conflict` with `current_version`; re-read the case and decide whether the command is still appropriate. Do not blindly change a stale command's version and retry it. Concurrent different writes cannot both consume the same version.

Invalid transitions return 409 `invalid_transition`. Intake commands are locked once any proposal exists (`workflow_locked`), keeping them separate from action/approval/recovery state. There is no arbitrary status setter, manual resolve, reopen, cancellation, or pause command in this slice. A newly escalated case cannot start a replacement. Only `open` or `investigating` can create a proposal; an information-waiting case must be explicitly resumed first. Existing stable-key action recovery and dispatch reconciliation remain available through the replacement endpoints.

## Bounded, ordered history

```bash
curl -i '<case-location>/messages?limit=25&afterSequence=0'
curl -i '<case-location>/timeline?limit=25&afterSequence=0'
```

Both return arrays in ascending sequence order. Default/max limit is 100; valid range is 1–100. `afterSequence` is exclusive, defaults to 0, and must be nonnegative. Invalid query values return 400.

- `X-Has-More: true` means another page was present at read time.
- `X-Next-After-Sequence` is supplied only when another page exists; use it as the next `afterSequence` with the same limit.
- `X-Has-More: false` omits the next-cursor header. Later appends may still arrive; this is a live history, not a frozen export.

The timeline retains its original array format and adds nullable `reason` and `referenceId` fields. Message and command audit events reference their persisted record IDs. Tenant and case filters apply to every read, cursor query, append, and command. Production sessions/RBAC/RLS remain P03 work.
