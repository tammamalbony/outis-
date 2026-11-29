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


## Implementation handoff (branch checkpoint)

This section supersedes the proposed availability statements above. It describes committed source, not a completed acceptance gate. The legacy endpoints and MCP tools are unchanged. Only the HTTP dispatcher is implemented; do not give v2 credentials to ChatGPT prompts or use the legacy unscoped MCP tools to mutate v2 state.

### Actual HTTP transport

Use POST /api/v2/{operation} on the existing loopback dashboard port, Content-Type: application/json, Authorization: Bearer <client token> except register. Response {ok:true,...} or {ok:false,error:{code,path,message}}. HTTP adapter rejects duplicate JSON keys, negative/oversized bodies, non-JSON bodies, transfer encoding, and unauthorized browser origins. JSON limit 300 KiB; unsupported operations return 501. The v2 message schema is loaded from the source checkout and validated by jsonschema with date-time checking; dependency file is server/requirements-v2.txt. Missing dependency/schema fails closed with 503. Packaging/inclusion of the schema in installed binaries remains an integration dependency.

Local operator enrollment (do not run on production during testing):
- python local-mcp-test-plugin/server/orchestrator.py --db <disposable-db> enroll DESKTOP
- python local-mcp-test-plugin/server/orchestrator.py --db <disposable-db> enroll EXTENSION
- python local-mcp-test-plugin/server/orchestrator.py --db <disposable-db> revoke <clientId>

The actual dashboard uses its existing database path; use an isolated LOCALAPPDATA environment for development. Enrollment grants expire after ten minutes, are role-bound and consumed once; raw tokens are returned only on registration. Lost registration response/re-enrollment of same installation needs operator recovery (not implemented). Legacy pairing tokens are intentionally not accepted by v2.

| Operation | Exact body / result notes |
|---|---|
| register | {kind,installationId,code}; returns clientId, token. Independent credentials, role-bound grants. |
| heartbeat | {}; returns clientId/connectivity. Does not renew leases. |
| upload | {idempotencyKey,todo:{name,content},repository,baseBranch,instructions,policy}; returns workflowId, originalInputRef, version. One TODO per upload. Requires an online available Desktop; if none, 429 and no accepted upload. |
| workflows | {}; returns up to 100 member workflows (no pagination yet). |
| status | {workflowId}; state/version/cursor, task count, agent/epoch IDs, current round/executions and caller-owned conversation references, recent prompt states/fingerprints, pending verification ID for Desktop. |
| commands | {limit?:1..10,includeAcknowledged?:boolean}; returns commandId, workflowId, kind, payload, acknowledged, dispatchAllowed, currentOwnershipEpoch. Historical mode is read-only. Original queued epoch is preserved; mismatch/expired lease makes dispatchAllowed false. Reconcile from status and exact prior records, never repeat blindly. |
| ack | {commandId,idempotencyKey}; records delivery only; owner-scoped, does not confirm execution. |
| reserve | {workflowId,kind,idempotencyKey,expectedVersion,taskId?}; kind MESSAGE (no taskId), or ROUND (Desktop, current taskId). Returns id/version. |
| conversation | {workflowId,agentId,conversationId,ownershipEpoch,verifiedProviderReference,evidenceRef,idempotencyKey,expectedVersion}; owner binds exact observed reference. Reference replacement/transfer is not implemented. |
| lease | {workflowId,agentId,conversationId,ownershipEpoch,action,idempotencyKey,expectedVersion,evidenceRef?}; RENEW only unexpired; RECONCILE only expired same owner with durable evidence, increments epoch, marks unresolved submissions uncertain. Returns new epoch, expiresAt, version, retryAllowed:false. |
| record | {workflowId,kind,content,idempotencyKey,expectedVersion,correlation?,stage?,providerMessageId?}; EVIDENCE has no prompt metadata; PROMPT requires exact applicable correlation and stage, RESPONSE requires promptId and exact correlation. Returns ref/fingerprint/version; exact UTF-8 content retained. |
| read_record | {workflowId,kind,ref,offset?,limit?}; kind MESSAGE/EVIDENCE/PROMPT/RESPONSE, 1–4096 character page; returns content/fingerprint/nextOffset. Desktop can read member workflow evidence, extension only own records. |
| message | {idempotencyKey,expectedVersion,message}; use exact shared v2 envelope, reserved MESSAGE id, envelope idempotencyKey same as wrapper, actor exactly {kind:"DESKTOP" or "EXTENSION",clientId:<registered clientId>}. Agent role and ownership inferred from canonical correlation, never self-asserted role. |
| active_task | {workflowId}; assigned Desktop only. Returns task only during EXECUTING_TASKS. |
| summary | {workflowId}; assigned Desktop only. Bounded current task/round snapshot, five worker outcomes, compact completed/remaining/blockers/artifacts/checks, response/finish references, fallback to references if over 12 KiB. Preparation-only summary before execution. |
| control | {workflowId,action,idempotencyKey,expectedVersion}; assigned Desktop only. PAUSE/RESUME/STOP/RECOVER; stop cancels future dispatch, preserves records. RECOVER requires reconciled pending prompts and live clients before RESUME. |

Mutating operations (except register/heartbeat) deduplicate per client/operation/key and hash canonical body. Auth precedes dedup; identical authenticated replay returns original result even after version changes. New mutation requires fresh heartbeat. Version is currently workflow-wide rather than per-entity, so concurrent worker reports may conflict; refresh and submit corrected packet with new idempotency key only after an explicit rejection. Version must not be guessed. A lost acknowledgment is a retry with identical body/key. The server uses additive tables (v2_schema version 1; existing PRAGMA user_version and legacy tables untouched) and BEGIN IMMEDIATE. No automatic migration/promotion of legacy batches, clients, or tasks. No v2 export/import/clear integration with legacy dashboard yet.

### Client sequence and verification gates

1. Upload raw TODO; Desktop gets PREPARE_TASK_LIST command with canonical planning agent/conversation and epoch. Record prompt and INTENDED before UI action; record observed CONFIRMED/UNCERTAIN/REJECTED; store raw response before AGENT_RESPONSE. INITIALIZATION_ACK and INSTRUCTIONS_ACK require captured A/B response and verified chat reference. Planning C_WORK response must be captured before TASK_LIST_SUBMITTED or planning BLOCKER. TASK_LIST_SUBMITTED validates original input, ordered source dependencies, criteria/deliverables, repository context; returns canonical task IDs and queues INITIALIZE_A0. USER_DECISION is mediated by assigned Desktop and resolves exact option.
2. A0 repeats A/B, captures C preflight response, submits REPOSITORY_READY with passing durable check references. This enters WAITING_FOR_APPROVAL rather than trusting a report alone. The source has no independent GitHub/repository verifier; a trusted local operator must actually inspect repository evidence and then run:
   python local-mcp-test-plugin/server/orchestrator.py --db <db> verify-preflight <workflowId> <messageId> <expectedVersion>
   This activates the first task atomically. Never run these approvals merely because the agent claims success. This extra manual checkpoint is a conservative implementation choice pending supervisor agreement on a trusted automated verifier.
3. A0 reads active_task, captures C_WORK with taskId, reserves ROUND with taskId, submits EXECUTION_PLAN using that round ID. Initial C correlation has no round/execution IDs yet. Exact five distinct A1–A5 slots; NOT_REQUIRED must contain only agentSlot/status. Assigned slots get worker execution IDs, existing conversation IDs or newly allocated ones. Explicit repository-relative file scopes only, isolated branches, no overlapping exact/prefix paths, acyclic dependencies. WORKER_ASSIGNMENT commands are scoped to the uploader extension; downstream commands blocked until prerequisites have WORK_COMPLETE. Failed prerequisites produce explicit BLOCKED results for undispatched dependents. The client must enforce real repository/file permissions and worktree isolation.
4. Worker A/B (only when uninitialized), C_WORK or D_FOLLOW_UP, E_FINISH records require task/round/execution/agent/conversation/epoch correlation. Store complete raw response then AGENT_RESPONSE before WORKER_RESULT or FINISH_ACK. No client ROUND_RESULT override: server derives outcomes. Follow-up plan uses reserved next round and prior A0 D response; maximum rounds configured. Successful workers must finish before next round; latest participating worker outcomes/finish acknowledgments gate final acceptance.
5. A0 reads summary, captures E_FINISH after successful worker outcomes/finish evidence, submits FINISH_ACK and TASK_COMPLETE with exact task criteria, all passed, durable scoped evidence, and exactly all participating finish IDs. Server enters WAITING_FOR_APPROVAL; cursor does not advance on this report. Trusted local operator independently checks evidence and runs:
   python local-mcp-test-plugin/server/orchestrator.py --db <db> verify-task <workflowId> <messageId> <expectedVersion>
   Only then cursor advances and next dependent task activates, or workflow enters REPOSITORY_CLOSEOUT. No implicit merge.
6. A0 may capture a closeout C_WORK response and submit REPOSITORY_CLOSEOUT with passing durable checks and no blockers; server records report, enters WAITING_FOR_APPROVAL, pendingVerification.kind=CLOSEOUT_UNSUPPORTED. Merge approval, closeout acceptance, cleanup authorization/operation/result lifecycle and workflow completion are NOT implemented. No automatic deletion, archive, merge, repository action or retry is possible through this v2 server slice.
7. Recovery: prompt UNCERTAIN blocks new sends. Same-owner lease reconciliation fences old epoch and preserves uncertainty. RECOVERY_REPORT with exact prompt correlation, scope PROMPT, action SUBMISSION_CONFIRMED, outcome RECONCILED, durable evidenceRefs and retryAllowed:false can record observed send and permit capture; other blocked/uncertain/failed reports preserve reconciliation. No automatic resend, no verified-missing replacement, no transfer. CLIENT/WORKFLOW blocked recovery reports can enter RECOVERING; trusted Desktop may resume only after unresolved prompts are reconciled and both assigned clients are live. Repository and cleanup uncertainty resolution not implemented.

### Explicit limits / follow-up
- Direct v2 MCP plugin identity binding, automatic recovery/reassignment of stale clients, re-enrollment/replacement, per-account caps, canonical repository alias locking, per-entity versioning, full state vocabulary, correction/retry scheduling, duration metrics and complete operator/audit event families remain incomplete. Actual v2 configurable limits: MAX_WORKFLOWS (4), MAX_PER_CLIENT (2), STALE_SECONDS (60), LEASE_SECONDS (120), MAX_ROUNDS (10); heartbeat cadence 15 s is client guidance. Repository limit currently compares repository strings case-insensitively, not aliases. Five worker slots per workflow. No automatic timeout sweep.
- Planning blockers are supported; full execution-stage blocker and decision routing is not implemented. Worker reports with blockers remain unresolved rather than silently successful. STATUS_REQUEST/STATUS_RESPONSE, client ROUND_RESULT, CLEANUP_RESULT and other unimplemented protocol operations fail closed. Server does not verify external UI exactly-once behavior, actual GitHub actions or external evidence truth.
- No branch merging, release packaging, production database use or changes outside Agent 1 owned paths. Shared contracts/checklist unchanged.

### Checks at checkpoint
- Remote branch compared against exact main baseline; changed paths restricted to Agent 1.
- In isolated Python SQLite fixture, all 27 DDL statements extracted from orchestrator.py were applied twice, creating 25 v2 tables and two indexes; original legacy row and PRAGMA user_version=42 preserved; integrity_check returned ok. This is a DDL smoke check, not execution of the server migration function.
- Focused unittest file covers credentials/revocation, duplicate upload, cross-client access, queue ACK/history, scoped pause, stale workflow version, uncertain prompt and expired lease, task validation, explicit NOT_REQUIRED, file-scope overlap, dependency order, finish IDs and operator-gated cursor. These tests are committed but NOT executed in this environment: direct Git checkout fails DNS, authenticated connector can read/write remote source but cannot execute Python, raw web retrieval unavailable. No full runtime, HTTP, MCP, live UI or production migration check claimed.
- Reproduce from an actual checkout, using a disposable database only: python -m pip install -r local-mcp-test-plugin/server/requirements-v2.txt ; python -m unittest discover -s local-mcp-test-plugin/server -p test_orchestrator.py -v. Also run existing server/desktop/extension integration checks under Agent 4/Codex.
