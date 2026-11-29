# AgentSync 2 — Identifier, Ownership, and State Model

**Status:** Phase 1.2 design draft, based on the defaults confirmed on 2026-11-28. This defines the target contract; it does not claim that these states or identifiers are implemented.

## 1. Identity and correlation

The MCP server allocates persistent IDs. IDs are opaque, immutable, and never reused. Human-readable labels such as `A0`, task order, and TODO filenames are display data, not global identity.

| Entity | ID and allocation rule | Correlation / uniqueness rule |
|---|---|---|
| Client | `clientId`: server-issued ID for a registered Desktop or extension installation. | Installation/profile ID is a client attribute. Each credential belongs to one client and can be revoked independently. |
| Workflow | `workflowId`: server-generated UUID when a non-duplicate TODO upload is accepted. | A client-supplied idempotency key identifies the upload request. Reusing it with the same payload returns the original workflow; reusing it with different content is rejected. |
| Task | `taskId`: server-allocated when a validated ordered task list is accepted. | Preserve submitted order and any stable source key. A task belongs to exactly one workflow. |
| Agent | `agentId`: workflow-scoped identity for role slot A0–A5 plus generation. | Suggested form: `<workflowId>:A<n>:G<generation>`. A replacement worker increments generation; the stable role slot remains A<n>. |
| Conversation | `conversationId`: server ID for one registered conversation generation. | Store provider URL/reference, owner client, owning agent generation, and verified identity separately. Never infer or invent a provider reference. |
| Round | `roundId`: server ID for one A0 plan/worker-result cycle on one task. | Unique within a task; round sequence number is display/order metadata. |
| Execution | `executionId`: server ID for one agent assignment attempt. | One execution belongs to one workflow, task, round, and agent generation. Retries are new executions linked to the prior attempt. |
| Prompt | `promptId`: server ID allocated before an external submission. | Store stage, exact content, fingerprint, target conversation, and execution. A retry/revision gets a new ID. |
| Message / response | `messageId`: server ID for each accepted protocol message; capture a provider message reference/fingerprint when available. | Deduplicate by source client plus source message key/fingerprint and idempotency key; retain late responses as historical evidence. |
| Repository operation | `repositoryOperationId`: server ID per setup, commit, push, PR, merge, or verification operation. | Correlate intended action, target repository/ref, observed result, and reconciliation attempts. |
| Cleanup operation | `cleanupOperationId`: server ID per registered conversation cleanup attempt. | Correlate exact conversation generation, owning client, policy authorization, and observed outcome. |

Agents may return proposed task content and identifiers, but the server validates and allocates canonical IDs before dispatch. Every command and response carries the applicable workflow, task, agent, round, execution, prompt, and message IDs. Missing or mismatched correlation data blocks state advancement.

## 2. Ownership rules

- The server is the durable source of truth and sole authority for workflow/task advancement.
- A workflow has one persistent A0 role slot and at most five worker role slots. A role slot may have a replacement generation, but only one generation is active at a time.
- A0 and planning conversations are owned by Desktop by default. Worker conversations are owned by the registered Chrome extension by default. An explicit configured reassignment changes ownership through a fenced transfer.
- Each conversation has at most one active execution owner. Server-issued ownership leases carry a monotonically increasing epoch. Every command/result includes the epoch; stale epochs are rejected.
- Client heartbeats update connectivity only. A heartbeat does not renew a conversation lease unless the server confirms the current epoch.
- The MCP plugin is a transport/API surface. It cannot create a competing workflow state or bypass server transitions.
- Extension-local Dexie records and Desktop journals are recoverable client state. On reconnect, reconcile them against server records before acting; server state wins conflicts.
- A user decision or merge approval is recorded against the exact workflow/operation. It does not authorize unrelated workflows or operations.

## 3. State machines

Each entity has its own lifecycle. Do not compress these into one generic `status` field.

### Client connection

`REGISTERED → ONLINE → SUSPECT → STALE`
`REGISTERED | ONLINE | SUSPECT | STALE → REVOKED`

A successful authenticated heartbeat can restore `STALE → ONLINE` only after credentials and client identity are verified. Reconnect never restores an expired ownership lease automatically.

### Workflow

`UPLOADED → PREPARING_TASK_LIST → TASK_LIST_READY → INITIALIZING_A0 → REPOSITORY_PREFLIGHT → EXECUTING_TASKS → REPOSITORY_CLOSEOUT → CLEANUP_PENDING → COMPLETED`

From an eligible active state, workflow may enter `PAUSED`, `WAITING_FOR_USER`, `WAITING_FOR_CLIENT`, `WAITING_FOR_APPROVAL`, or `RECOVERING`, then return only to the recorded resumable state after its blocker is resolved. Terminal alternatives are `FAILED` and `CANCELLED`. Repository or cleanup failures retain their specific blocked/pending state; they cannot be represented as successful completion.

### Task

`PENDING → ACTIVE → REVIEW → COMPLETED`

`ACTIVE | REVIEW → BLOCKED | FAILED | CANCELLED`; `BLOCKED → ACTIVE` only after its blocker is resolved. `REVIEW → ACTIVE` means follow-up is required. The server advances the task cursor only after acceptance criteria, required worker outcomes, finish acknowledgments, and evidence pass validation.

### Agent role slot and generation

`UNINITIALIZED → INITIALIZING → INITIALIZED → INSTRUCTING → READY → WORKING → READY`

A task-level finish acknowledgment returns a reusable agent to `READY`; it does not delete its conversation. Other allowed states are `NOT_REQUIRED`, `WAITING_FOR_DEPENDENCY`, `WAITING_FOR_USER`, `BLOCKED`, `FAILED`, `RECOVERING`, and `RETIRED`. `NOT_REQUIRED` is a resolved slot for that round and is excluded from worker wait conditions. A replacement generation is created only after reconciling the previous generation and its external conversation.

### Conversation

`REGISTERED → CREATION_PENDING → INITIALIZED → READY ↔ ACTIVE`

Uncertain or interrupted outcomes enter `RECONCILING`; a confirmed loss may enter `MISSING`, followed by a verified replacement generation. After accepted repository closeout, an authorized conversation may enter `CLEANUP_PENDING → DELETED` or `CLEANUP_PENDING → ARCHIVED`. `ARCHIVED` is not `DELETED`. Ambiguous identity or cleanup outcome stays `UNCERTAIN` and blocks final completion as policy requires.

### Prompt / external submission

`PREPARED → SUBMISSION_PENDING → SUBMITTED → GENERATING → RESPONSE_CAPTURED`

If send or response evidence is ambiguous, enter `RECONCILING`; do not resubmit until the actual conversation is inspected. A verified provider rejection may enter `FAILED`; an authorized stop may enter `CANCELLED`. Captured content is durable before it is parsed, summarized, or forwarded.

### Round

`PLANNED → DISPATCHING → RUNNING → COLLECTING → REVIEW → RESOLVED`

`BLOCKED`, `FAILED`, and `CANCELLED` are explicit outcomes. A round resolves when each assigned worker has a recorded outcome or formally resolved terminal failure and every unused slot is `NOT_REQUIRED`. A0 selects `CONTINUE`, `BLOCKED`, `TASK_COMPLETE`, or `TASK_FAILED` from the consolidated evidence.

### Repository operation and cleanup

Repository operations use `PLANNED → INTENT_RECORDED → IN_PROGRESS → CONFIRMED`, with `RECONCILING`, `BLOCKED`, `FAILED`, and `CANCELLED` alternatives. A lost acknowledgment is reconciled against the actual repository before retry.

Cleanup uses `NOT_AUTHORIZED → AUTHORIZED → PENDING → IN_PROGRESS → CONFIRMED`, with terminal outcomes `DELETED`, `ARCHIVED`, `FAILED`, or `UNCERTAIN`. Cleanup is authorized only after the workflow-level closeout gate passes and the configured policy permits the action.

## 4. Transition and event invariants

1. Persist an intent event before any external UI or repository action; append its confirmation, rejection, or uncertainty afterward.
2. Apply state changes transactionally with the expected entity version and owner epoch. Reject stale writes and out-of-order transitions.
3. Duplicate delivery with the same idempotency key returns the recorded outcome and never repeats an external action by itself.
4. A prompt is not `SUBMITTED` without correlated submission evidence; a response is not complete until the complete stable response is durably stored and correlated.
5. A task cannot complete from an agent claim alone. Validate acceptance criteria, artifacts, required tests/evidence, blockers, and finish confirmations.
6. A workflow cannot complete while a required repository operation, active prompt, unresolved blocker, or policy-required cleanup remains pending or uncertain.
7. A workflow pause blocks new dispatches but does not discard monitoring of already-submitted prompts.
8. Failure and recovery are scoped to the affected client, conversation, agent, task, or workflow; independent workflows continue within capacity limits.
9. Late responses are stored with their original round/execution and cannot mutate a newer round.
10. Events are append-only audit evidence; state is a validated projection over those events and current entity versions.

## 5. Event families

Initial event families (exact payload schemas are Phase 1.3):

- **Client/ownership:** `CLIENT_REGISTERED`, `CLIENT_HEARTBEAT`, `CLIENT_STALE`, `CLIENT_REVOKED`, `OWNERSHIP_GRANTED`, `OWNERSHIP_RENEWED`, `OWNERSHIP_LOST`, `OWNERSHIP_TRANSFERRED`.
- **Workflow/task preparation:** `TODO_UPLOADED`, `WORKFLOW_STATE_CHANGED`, `TASK_LIST_SUBMITTED`, `TASK_LIST_ACCEPTED`, `TASK_LIST_REJECTED`, `TASK_ACTIVATED`, `TASK_BLOCKED`, `TASK_ACCEPTED`, `TASK_CURSOR_ADVANCED`.
- **Agent/conversation:** `AGENT_STATE_CHANGED`, `CONVERSATION_CREATION_REQUESTED`, `CONVERSATION_REGISTERED`, `INITIALIZATION_CONFIRMED`, `INSTRUCTIONS_CONFIRMED`, `CONVERSATION_REPLACED`, `CONVERSATION_MISSING`.
- **Prompt/round:** `PROMPT_PREPARED`, `PROMPT_SUBMISSION_INTENDED`, `PROMPT_SUBMISSION_CONFIRMED`, `PROMPT_RECONCILIATION_REQUIRED`, `RESPONSE_CAPTURED`, `PROTOCOL_MESSAGE_ACCEPTED`, `PROTOCOL_MESSAGE_REJECTED`, `ROUND_STARTED`, `ROUND_RESOLVED`, `BLOCKER_RAISED`, `USER_DECISION_RECORDED`, `FINISH_CONFIRMED`.
- **Repository/cleanup:** `REPOSITORY_OPERATION_INTENDED`, `REPOSITORY_OPERATION_CONFIRMED`, `REPOSITORY_RECONCILIATION_REQUIRED`, `REPOSITORY_CLOSEOUT_ACCEPTED`, `CLEANUP_AUTHORIZED`, `CLEANUP_INTENDED`, `CLEANUP_CONFIRMED`, `CLEANUP_FAILED`.

Every event includes a server event ID, event type/version, occurrence and persistence times, actor/client, ownership epoch when applicable, entity IDs, expected/new entity version, idempotency key when applicable, and references to durable evidence. Sensitive credentials and secrets are never event payloads.

## 6. Schema handoff to Phase 1.4

The event names and lifecycle labels above are the proposed vocabulary. Phase 1.3 now defines the versioned envelope and payload schemas, required fields, enums, bounds, compatibility adapters, and rejection behavior in [the protocol schema document](AGENTSYNC-2-PROTOCOL-SCHEMAS.md) and [machine-readable JSON Schema](../schemas/agentsync-v2-message.schema.json). Phase 1.5 will map this contract onto SQLite/Dexie entities and migrations.
