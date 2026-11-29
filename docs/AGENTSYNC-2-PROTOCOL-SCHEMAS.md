# AgentSync 2 — Versioned Message Protocol

**Status:** Phase 1.3 schema draft. The JSON Schema is a design contract, not a claim that current clients implement it.

## Canonical envelope

Every server-mediated message uses `schemaVersion: "2.0"` and carries a server-recognized `messageId`, `workflowId`, `type`, `actor`, `sentAt`, and typed `payload`. `idempotencyKey` protects retryable requests. `correlation` carries applicable task, agent, round, execution, prompt, conversation, ownership-epoch, and (for a one-use execution-decision continuation) blocker-message IDs. Internal IDs are allocated by AgentSync; agents cannot advance state by inventing IDs.

The machine-readable schema is [agentsync-v2-message.schema.json](../schemas/agentsync-v2-message.schema.json). It validates envelope shape and bounded payload structure. Authorization, current state, owner epoch, task dependencies, task-list order, recommended blocker option membership, exact five unique worker slots, and acceptance evidence are semantic checks the server must enforce after schema validation.

## Message registry

| Type | Direction / purpose | Required payload |
|---|---|---|
| `TASK_LIST_SUBMITTED` | Planning → server; submit ordered task definitions and original-input reference. | `originalInputRef`, `tasks[]` |
| `TASK_LIST_ACCEPTED` | Server → planning/Desktop; return canonical task IDs and count. | `taskIds[]`, `taskCount` |
| `INITIALIZATION_ACK` | Agent/client → server; confirm identity and wait state. | `agentId`, `conversationId`, `acknowledgedIdentity`, `waitConfirmed` |
| `INSTRUCTIONS_ACK` | Agent/client → server; confirm installed instruction version and readiness. | `agentId`, `conversationId`, `instructionVersion`, `ready` |
| `REPOSITORY_READY` | A0/Desktop → server; report preflight evidence. | `repository`, `baseBranch`, `baseCommit`, `checks[]` |
| `EXECUTION_PLAN` | A0 → server; plan one task round and name every A1–A5 slot. | `taskId`, `roundId`, `strategy`, `assignments[5]` |
| `BLOCKER` | Planning/A0/worker → server; request scoped user/external intervention after a captured planning/work response. | `question`, `why`, `options[]`, `recommendedOptionId`, `blockedScope`, `partialWork`; execution reports require exact execution correlation |
| `USER_DECISION` | User/client → server; resolve one recorded blocker. | `blockerMessageId`, `selectedOptionId`, `decision` |
| `PROMPT_SUBMISSION` | Owning client → server; record intent and observed submission state. | `promptId`, `agentId`, `conversationId`, `stage`, fingerprint, `submissionState` |
| `AGENT_RESPONSE` | Owning client → server; reference a complete durable response. | `promptId`, `agentId`, `conversationId`, response reference/fingerprint, `complete`, `capturedAt` |
| `WORKER_RESULT` | Worker/extension → server; structured outcome and evidence references. | `agentId`, `executionId`, `outcome`, completed/remaining work, artifacts, checks, blockers |
| `ROUND_RESULT` | Extension/server → server/A0; consolidate worker outcomes. | `taskId`, `roundId`, `outcomes[5]`, `summaryRef` |
| `FOLLOW_UP_PLAN` | A0 → server; define the next round for the same task. | `taskId`, prior/next round IDs, `plan` |
| `FINISH_ACK` | Participating agent → server; explicitly report completion and limitations. | `agentId`, `executionId`, `scopeComplete`, completed/remaining, artifacts/checks, limitations/blockers |
| `TASK_COMPLETE` | A0 → server; request evidence-based acceptance. | `taskId`, acceptance results, finish-ack references, evidence references |
| `TASK_FAILED` | A0 → server; report unresolved failure. | `taskId`, reason, remaining work, blockers, evidence references |
| `REPOSITORY_CLOSEOUT` | A0/Desktop → server; report observed repository outcome. | repository/branches/commit, PR, merge state, checks, blockers |
| `CLEANUP_RESULT` | Owning client → server; record exact conversation cleanup outcome. | operation/conversation/agent IDs, result `ARCHIVED/PRESENT/FAILED/UNCERTAIN`, evidence reference; exact owner epoch correlation |
| `RECOVERY_REPORT` | Owning client/server → server; report reconciliation outcome. | scope, action, outcome, evidence references, retry eligibility |
| `STATUS_REQUEST` | Authorized client → server; query bounded state. | scope, optional entity ID |
| `STATUS_RESPONSE` | Server → authorized client; return a versioned state snapshot. | scope, entity ID, state, state version, observation time |

The complete field constraints and enums are in the JSON Schema. Raw prompt and response bodies are stored as durable records and referenced by ID/fingerprint; they are not copied into every control packet.

Conversation archive intent is a separate authenticated HTTP operation, not a message type: `cleanup_intent` requires the exact authorized cleanup ID, owner, epoch, and durable evidence before the client attempts ARCHIVE. Ambiguous cleanup is reconciled only by the local operator CLI; it never triggers automatic UI retry.

## Validation and rejection

1. Enforce byte-size limits before JSON parsing, then validate against this schema version.
2. Reject unknown schema versions, unknown message types, additional fields, invalid IDs, invalid timestamps, oversized strings/lists, and invalid enum values.
3. Verify the authenticated actor, assigned workflow, exact source conversation, ownership epoch, and role permission.
4. Verify correlations against the current workflow/task/round/execution/prompt and current state version.
5. Apply semantic checks: unique task keys and worker slots, valid references, acyclic dependencies, blocker recommendation membership, five explicit worker-slot outcomes, no conflicting file scopes, and valid acceptance evidence.
6. Persist accepted message and state transition transactionally. A duplicate idempotency key with identical content returns its prior result; the same key with changed content is rejected.
7. Return structured validation errors with field paths and stable error codes. A corrected packet is a new message; do not mutate or partially execute the invalid packet.
8. Treat content fields as untrusted data. A valid schema does not authorize arbitrary shell commands, repository writes, merges, or cleanup.

## Compatibility with existing AgentSync protocol

The extension currently validates local `AGENT_STATUS`, `DISPATCH_ORDER`, `AGENTSYNC_PLAN`, and `AGENTSYNC_CONTINUE` payloads in `src/protocol.ts`, `src/team-lifecycle.ts`, and `src/agent-bridge.ts`. Those contracts are not silently reinterpreted as server v2 messages.

- A version adapter may map a legacy `AGENT_STATUS` to a v2 `WORKER_RESULT` only when it can supply canonical workflow/task/round/execution IDs, the owning client, complete response reference, and current ownership epoch from trusted stored state.
- A legacy `DISPATCH_ORDER` may become a v2 `FOLLOW_UP_PLAN` or assignment only after server validation of A0 identity, target, dependencies, task scope, and prompt ownership.
- `AGENTSYNC_PLAN` is local planning state; map it to `EXECUTION_PLAN` only after all five slots are made explicit (`ASSIGNED` or `NOT_REQUIRED`) and server-assigned IDs are attached.
- `AGENTSYNC_CONTINUE` remains a local continuation command unless a reviewed adapter can bind it to a v2 task, round, execution, and exact captured response.
- Preserve original legacy message bytes and IDs as evidence. Never guess a missing mapping or treat a schema-valid legacy packet as server authorization.

## Version changes

A breaking field or semantic change requires a new `schemaVersion` and a migration/adapter. Additive fields are not implicitly forward-compatible because v2 rejects unknown fields. During rollout, the server may accept a documented set of versions through explicit adapters and persist the original version plus the canonical normalized message.
