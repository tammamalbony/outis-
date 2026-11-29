# AgentSync 2 — MCP / HTTP API mapping (Agent 1)

Baseline: a6f5e7bd41d01d8ad18e6a8e823b07dfc3550ea0. Status: proposed integration boundary, not implementation evidence. Shared state and schema contracts remain unchanged. Checklist 1.4–1.7.

## Existing interface (v1 compatibility)
| Current operation | v2 replacement / disposition |
|---|---|
| POST /api/extension/pair, /heartbeat; GET /api/extension/outbox; POST /api/extension/items, /ack | Preserve the single legacy pairing and unscoped diagnostic queue; never grant v2 workflow access from a legacy token. New scoped registration/command APIs below. |
| POST /api/extension/workflow/batches | Preserve prepared-task legacy import; v2 upload separates one raw TODO from planning tasks. No automatic promotion of old batch data. |
| GET/POST /api/workflow/desktop/chats | Preserve legacy A0 initialization queue; v2 commands have owner and correlation. |
| MCP get_a0_task, confirm_a0_repository_ready | Preserve name-based first-task diagnostic behavior for v1 only. v2 active-task lookup uses authenticated workflow ID and canonical task; REPOSITORY_READY uses structured evidence. |
| MCP ping, get_server_status, get_message, send_message, send_to_extension, get_extension_messages, get_extension_status; test.message.created event | Legacy diagnostic transport only; never interpret generic strings/JSON as authorized v2 operations. |
| Legacy AGENT_STATUS, DISPATCH_ORDER, AGENTSYNC_PLAN, AGENTSYNC_CONTINUE | No implicit conversion; adapter must supply canonical correlation and complete response evidence from trusted state, then validate schema. |

## Proposed transport (one dispatcher)
HTTP POST /api/v2/{operation}; JSON request/response. Bearer credential in HTTP authorization header; never log it. MCP tools are a transport adapter, not independent state. Proposed MCP tool agentsync_v2 accepts operation and arguments; credential must be supplied by a trusted client/session binding, not placed in an agent prompt. Until such binding exists, client-mediated HTTP is the supported production path; legacy MCP remains diagnostic. No unauthenticated name lookup for v2.

All operations return {ok:true,...} or {ok:false,error:{code,path,message}}; HTTP 400 invalid, 401 unauthenticated, 403 unauthorized, 409 conflict/stale version, 429 capacity. No raw exception detail. Mutating requests include idempotencyKey and expectedVersion when changing an existing workflow; retry identical payload/key after lost acknowledgment, otherwise refresh state and use a new key. Protocol message IDs and correlation IDs must be server allocated or reserved; reuse an identical message for transport retries. Timestamps UTC; SHA-256 lowercase hex over exact UTF-8 bytes.

| Operation | Arguments (in addition to mutation metadata) | Result / access |
|---|---|---|
| register | kind DESKTOP or EXTENSION, installationId, one-time enrollment code | clientId, token once; code issued locally by trusted operator, never by agent |
| heartbeat | none | clientId, connectivity; does not restore or renew lease |
| upload | todo:{name,content}, repository, baseBranch, instructions, policy | workflowId, originalInputRef, version; extension |
| workflows | optional bounded cursor | only owned/member workflows, versions and state |
| status | workflowId | scoped workflow/task/agent state; no credentials or full raw bodies |
| commands | optional limit | unacknowledged commands for caller only; durable at-least-once |
| ack | commandId | delivery acknowledgment, not proof of action |
| reserve | workflowId, entity kind, correlation | server allocated ID for message/round/execution/etc; no arbitrary ID registration |
| conversation | workflowId, agentId, verified providerReference | canonical conversationId, epoch; only assigned owner |
| lease | workflowId, conversationId, ownershipEpoch, action | explicit renewal/reconciliation; no auto-transfer on heartbeat |
| record | workflowId, kind PROMPT/RESPONSE/EVIDENCE, content, correlation | durable ref and fingerprint; owner-scoped, complete content before reporting |
| message | message (exact v2 schema envelope), expectedVersion | accepted/rejected with state version and newly allocated IDs if applicable |
| active_task | workflowId | only currently released task, taskId and version; authorized Desktop supervisor |
| summary | workflowId | bounded current-task summary plus durable source refs |
| control | workflowId, action PAUSE/RESUME/STOP/RECOVER | authorized operator through Desktop; stop preserves uncertain actions |

Request shapes are transport wrappers, not additions to the shared envelope. The server is the only task cursor authority. Client registration, local enrollment, command issuance, lease transfer, and operator approval require explicit trusted server APIs; clients may not self-grant privileges. All listed operations are proposed; implementation availability will be recorded in later handoffs.

## Canonical message routing
| Message | Permitted origin / conditions |
|---|---|
| TASK_LIST_SUBMITTED | Assigned Desktop planning owner, originalInputRef matches, ordered unique source keys, dependencies precede dependents, nonempty criteria/deliverables. Allocate task IDs; TASK_LIST_ACCEPTED server output only. |
| INITIALIZATION_ACK, INSTRUCTIONS_ACK | Assigned conversation owner, verified identity/reference, matching epoch, stable captured response. |
| REPOSITORY_READY | Desktop/A0, exact repo/base, durable passing preflight evidence. Release cursor only after A0 ready. |
| EXECUTION_PLAN, FOLLOW_UP_PLAN | Desktop/A0, active task and reserved round, five distinct A1–A5 slots, explicit NOT_REQUIRED, no cycles/conflicting paths, bounded rounds. Allocate execution IDs. |
| PROMPT_SUBMISSION, AGENT_RESPONSE | Exact conversation owner/epoch, matching prepared prompt and fingerprint; intent before UI, response body durable before capture. UNCERTAIN blocks resend until reconciled. |
| WORKER_RESULT, FINISH_ACK | Exact execution owner, correlated complete response and artifact/check references; late evidence cannot advance newer round. |
| ROUND_RESULT | Server-derived from recorded outcomes, including unused slots; client reports cannot override facts. |
| BLOCKER, USER_DECISION | Assigned actor; unique options and recommended option membership; authorized Desktop operator resolves exact blocker. |
| TASK_COMPLETE, TASK_FAILED | Desktop/A0, current task/round; verify acceptance criteria, evidence, worker outcomes and all required finish acks before cursor advance. Failure does not advance. |
| REPOSITORY_CLOSEOUT | Desktop/A0, all tasks accepted, exact repo, verified checks and recorded merge authorization if merged; no implicit merge. |
| CLEANUP_RESULT | Exact owning client and authorized cleanup operation, verified outcome; ARCHIVED distinct from DELETED. |
| RECOVERY_REPORT | Affected owner, correlated scope and evidence; retry permission not inferred from claim alone. |
| STATUS_REQUEST | Authorized member, bounded scope; STATUS_RESPONSE server output only. |

## Persistence and transaction design (1.5)
Use additive, namespaced SQLite tables with independent schema version; do not reset PRAGMA user_version used by other components. Preserve legacy tables/data, auth slot and queue byte-for-byte. Never infer canonical IDs from chat names or migrate legacy task status as verified. Explicit reviewed promotion/import later if desired. Use transaction (BEGIN IMMEDIATE) for authorization, expected version, deduplication, transition, append-only event, command enqueue and cursor update. Store original TODO and normalized task list separately. Model clients, workflows, tasks, role generations, conversations/leases, rounds/executions, prompt/response/evidence records, decisions, repository/cleanup operations, commands and accepted messages. Idempotency uniqueness is client + operation + key, hash canonical request and retain original result. Immutable evidence refs scoped to workflow. Rejected packets do not partially mutate state. On restart pending commands remain pending; dispatched uncertain UI intent requires reconciliation, not reissue as a new send. Migrations tested on temp copies only.

## Auth, ownership and defaults (1.6–1.7)
Independent high-entropy tokens, store hashes only; one-use local enrollment grants, revoke independently. Do not expose secrets in UI prompts, generic queues, event history or summaries. Desktop planning/A0, extension workers by default; membership and role bindings are server issued. Heartbeat and lease expiry are distinct; monotonic owner epochs fence stale writes. Expired leases require explicit reconciliation; no takeover by polling. Reconcile last stored prompt/response against verified external conversation; stop new dispatch on pause while capture of in-flight work remains possible. Proposed conservative configurable defaults: heartbeat 15 s, stale after 60 s, lease 120 s, 4 active workflows globally, 2 per client, 1 active workflow per repository, 5 workers per workflow, 10 rounds/task, 3 correction attempts, 300 KiB JSON request limit, bounded summary 12 KiB. These are server configuration choices, not new shared schema constraints; clients should handle capacity and conflict errors and never assume timers guarantee completion. Account-level limits require trusted account identity; unsupported account-level enforcement must be surfaced. No UI exactly-once guarantee: server deduplicates records, clients verify actual external actions.

## Integration handoff
Agents 2/3: use a separate v2 adapter, keep legacy diagnostics intact; persist client credential securely, command IDs, workflow version, canonical IDs and lease epoch; poll/reconcile before any uncertain retry; upload raw TODO, then submit task list from planning; store response body first, submit matching AGENT_RESPONSE, then structured message. Do not treat command acknowledgment as action success. Agent 4: verify duplicate identical and conflicting requests, independent credentials, cross-workflow isolation, stale epoch, restart, cursor acceptance, pause, evidence refs, additive migration; distinguish live UI from simulated checks. This mapping is a proposal; do not mark checklist complete solely on its publication.
