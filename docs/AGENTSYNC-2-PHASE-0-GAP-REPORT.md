# AgentSync 2 — Phase 0 Baseline and Gap Report

**Audit date:** 2026-11-28
**Repository:** `tammamalbony/outis-`
**Branch / baseline:** `main` at `7e66502` (`Move the repository test to the Local MCP bridge tab`)
**Working tree:** Clean and aligned with `origin/main` at inspection time.
**Scope:** Read-only inspection of the source checkout and repository guidance. No code changed and no tests were run.

## Executive summary

The repository already has substantial AgentSync functionality worth reusing: a browser-extension workflow and A0–A5 team model, structured plan validation, task/worker scheduling, conversation monitoring, prompt histories, recovery controls, a Desktop chat queue and verified temporary-chat test, and a local MCP bridge with persistent queues and a limited TODO-batch intake path.

The pasted target prompt describes a broader production orchestration system. The existing `docs/AGENTSYNC-2-WORKFLOW.md` explicitly labels itself a target specification rather than proof of implementation. The most significant verified gaps are that the Local MCP workflow path currently has a single extension authentication slot, a batch payload rather than a workflow/task state machine, only an A0 Desktop initialization queue, and an MCP task tool that always returns the first task. The Desktop chat lifecycle is a manually guided temporary test, not production A–E execution and cleanup. The extension's existing Dexie-based team workflow is a distinct local workflow implementation, so Phase 1 must define how it and the server-owned workflow state fit together before extending either.

## Repository and current implementation

| Area | Observed implementation | Status against target |
|---|---|---|
| Extension workflow | `src/database.ts` persists batches, teams, agents, orders, messages, notifications, bridge observations, events, and history in Dexie. `src/team-lifecycle.ts` parses an A0 plan with five assignments and dependency checks; scheduling, pause/resume, task file intake, and completion checks exist. | **Partial / reusable.** This is meaningful existing workflow state, but it is browser-local and has its own team/cycle protocol. It does not by itself provide the target server-authoritative multi-client workflow state machine. |
| TODO intake | `src/local-mcp-client.ts` parses selected Markdown files into ordered feature prompts, assigns a deterministic batch ID, creates A0–A5 Desktop chat names, and uploads the batch. `local-mcp-test-plugin/server/workflow.py` validates and stores files, tasks, and names; repeating the same ID/content is safe and conflicting content is rejected. | **Partial.** Intake and basic idempotency exist. The server intake accepts already-prepared tasks; the extension parser produces prompt tasks. The extension has a task-file preparation prompt builder in `src/project-preparation.ts`, but the batch server path expects already-prepared tasks; a separate Desktop planning conversation and richer validated task-list contract are not present in this path. No dedicated AgentSync task-preparation `SKILL.md` was found in the source inventory. |
| MCP workflow storage | `workflow.py` persists `workflow_batches`, `workflow_desktop_chats`, and `workflow_repository_ready` in SQLite. The batch JSON contains files, tasks, and chat names. | **Partial.** Persistence exists, but there is no durable per-task cursor, execution/round/prompt state, client ownership lease, full agent lifecycle, or full closeout/cleanup state machine in this workflow module. |
| Extension authentication | `server.py` uses one `extension_auth` row constrained by `id=1`; pairing installs/replaces the one token. It also records installation metadata in `extension_registrations`. | **Missing for multi-extension auth.** The registration table is plural, but the active auth token/ownership slot remains singular. The Desktop README says pairing another profile replaces the current pairing. |
| Desktop chat registration | Server queues only pending A0 Desktop chats. Desktop's Chat Queue gives a user the exact name and initialization prompt and lets the user record initialization. | **Partial / manual.** A0 registration and a stable reference field exist; automatic planning/A0/worker lifecycle execution and restart reconciliation do not appear in this path. The `DesktopChatLifecycle` flow is for a temporary control-test chat. |
| Task release | `workflow.a0_task()` gates access on A0 registration and a repository-ready confirmation, then returns `tasks[0]`. The README says the tools release the first task only. | **Missing task cursor.** It does not advance after completion or release sequential tasks based on verified acceptance. |
| Worker execution | The extension has five worker slots, plans, dependency gates, order confirmation, worker monitoring, and structured reports within its own team model. | **Partial / integration gap.** Those capabilities are not yet tied into the server's uploaded batch and A0 task-release lifecycle. Server-directed, per-workflow A0–A5 execution and response persistence need an explicit integration contract. |
| Prompt and response handling | Existing extension and Desktop test code includes prompt submission confirmation, response observation, recovery warnings, and history. The server stores generic extension inbox/outbox items. | **Partial.** Existing checks are reusable, but the full production A–E prompt protocol, prompt correlation/state machine, complete response acknowledgments, and per-workflow reconciliation are not implemented end-to-end in the batch path. |
| Desktop UI | Desktop has status/connections/reports, Chat Queue, ChatGPT test, and chat search. | **Partial.** The requested central multi-workflow dashboard and controls for production blocker, recovery, approvals, history, and cleanup state remain a gap. |
| Repository closeout | The extension has GitHub context/writer utilities and completion/review support. | **Partial / needs scope audit.** The target workflow's server-coordinated closeout, evidence gate, authorized merge policy, uncertain-operation reconciliation, and connection to the batch workflow need to be verified and integrated. |
| Cleanup | Desktop can verify cleanup of its temporary test chat and offers Archive fallback. Target prompt requires exact production-workflow cleanup across planning, A0, and workers after repository closeout. | **Partial.** Test cleanup is not production workflow cleanup; there is no server-coordinated closeout gate for all registered conversations in the observed batch path. |
| Documentation | `docs/AGENTSYNC-2-WORKFLOW.md` defines intended responsibilities and flow and warns it is not proof. Desktop/local MCP README documents current limitations, including one active extension pairing and first-task-only release. | **Present, needs reconciliation.** Update the primary workflow document as behavior changes; keep target requirements and implementation evidence distinct. |

## Key evidence

- `AGENTS.md:3` requires each completed AgentSync update to be committed and pushed to the configured upstream, then fetched and checked.
- `docs/AGENTSYNC-2-WORKFLOW.md:3` says the document is a specification, not a claim of implementation.
- `src/database.ts:16-30, 95-107, 118-145, 228-285` shows the extension-local Dexie data model, prompt/order tracking, pause, protocol import, and team finalization paths.
- `src/team-lifecycle.ts:3-36` validates the existing five-worker assignment plan, dependencies, and team completion conditions.
- `src/local-mcp-client.ts:47-98` parses and uploads batch files/tasks with six registered chat names; `:100-129` saves completed chat replies to the local MCP bridge.
- `local-mcp-test-plugin/server/workflow.py:11-19, 25-72` defines the three batch/chat/readiness tables and validates/idempotently imports the batch; `:75-102` queues/acknowledges only A0 Desktop chat initialization; `:105-137` gates and returns the first task.
- `local-mcp-test-plugin/server/server.py:98-108, 154-196` defines one active extension auth row plus a separate registration table and pairing/heartbeat operations.
- `desktop/AgentSync.Desktop/README.md:3-14, 16-26` documents current Desktop screens and explicitly says one active pairing per server; its chat lifecycle is a detailed temporary test.
- `local-mcp-test-plugin/README.md:68-70` documents that A0 MCP tools release only the first task.

Line numbers refer to the audited `main` baseline above; update them if files move.

## Dependency-ordered next work

1. **Resolve Phase 0 decisions:** define which existing workflow implementation owns planning, state, and execution; clarify source versus release artifact scope; confirm concurrency, merge, and cleanup policy. Recommended: retain the extension's tested workflow/team primitives, make the MCP server authoritative for cross-client workflow state, and connect clients through a versioned protocol in small migrations.
2. **Phase 1 contracts:** map current DB/entities and protocols; define workflow/task/agent/conversation/prompt/round states and IDs; define client ownership/leases, task cursor rules, schema adapters, migration plan, and acceptance evidence.
3. **MCP foundation:** evolve the current SQLite server from batch storage into durable multi-client workflow orchestration with task advancement and idempotent correlated operations.
4. **Integrate intake and planning:** distinguish raw TODO preparation from prepared task upload and keep original input plus structured tasks.
5. **Connect Desktop A0 and extension workers:** implement production A–E lifecycle, correlation, response storage, dependency scheduling, and recovery around existing verified UI primitives.
6. **Add closeout, cleanup, dashboard, and end-to-end failure verification.**

## Decisions to confirm before implementation

The pasted prompt proposes defaults; code inspection does not settle these product choices:

- **Workflow ownership:** Should the extension's existing Dexie team model remain the planning/execution engine with server synchronization, or should the server become the active orchestrator and the extension become a client? **Recommendation:** server owns durable cross-client workflow state; reuse existing extension/desktop logic behind that contract.
- **Planning:** Should the extension's current parser/preparation flow be retained, or should each uploaded TODO be converted by a separate Desktop planning conversation before execution? **Recommendation:** use the existing `src/project-preparation.ts` task-file preparation flow where possible, but persist and validate its structured result server-side.
- **Repository scope:** Should updates target source only first, with release copies updated only during packaging? **Recommendation:** source-first; update release artifacts only for a verified package/release step.
- **Merge:** Keep merge gated by explicit authorization and branch rules? **Recommendation:** yes; never merge merely because an agent reports completion.
- **Cleanup:** Delete production chats only after accepted repository closeout and durable report/response storage? **Recommendation:** yes; report archive distinctly and never touch unrelated conversations.

No answer to these choices is required to review the report. Phase 1 should record the chosen behavior before affected code changes begin.
