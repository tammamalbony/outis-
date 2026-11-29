# AgentSync 2 — Four-Agent Parallel Work Plan

**Target:** `https://github.com/tammamalbony/outis-`
**Coordination model:** Four independent implementation agents on isolated branches/worktrees; no agent merges to `main`.
**Start point:** Fetch `main` after this plan is pushed and record the exact base SHA. Branch names below are suggestions.
**Contract sources:** `docs/AGENTSYNC-2-WORKFLOW.md`, `docs/AGENTSYNC-2-STATE-MODEL.md`, `docs/AGENTSYNC-2-PROTOCOL-SCHEMAS.md`, `schemas/agentsync-v2-message.schema.json`, `docs/AGENTSYNC-2-PHASE-0-GAP-REPORT.md`.

This plan divides remaining work by component ownership. Agent prompts are below and can be copied separately. The agents have not been started by this document.

**Runtime limitation:** These four tracks refer to four independent implementation agents. The current AgentSync extension protocol still requires exactly five developer assignments (src/team-lifecycle.ts) and its completion gate requires all five developers to be accepted. Therefore, do not feed these four prompts into the current AgentSync batch launcher expecting an A5 NOT_REQUIRED slot to work; that behavior is part of the implementation gap. Use four separate agent tasks/worktrees, or wait until that runtime support lands.

## Shared start rules

1. Fetch the latest `main`; use a separate branch and worktree per agent. Never share a mutable worktree or edit `main`.
2. Read `AGENTS.md`, the checklist, gap report, workflow spec, state model, protocol guide, and JSON Schema before editing.
3. Preserve current behavior and local user changes. Keep each assignment within its owned paths. Do not edit another agent's owned files; send a written handoff instead.
4. Treat the protocol/state docs as the interface contract. If code reveals a necessary contract change, propose it to the supervisor and wait for agreement before changing shared contracts.
5. Commit and push only your own branch as required by `AGENTS.md`. Do not merge, publish a release, or perform unrelated GitHub actions.
6. Report completed checklist IDs, changed files, commits, checks actually run, failures, limitations, and remaining dependencies. A response or green unit test alone does not establish completion.
7. Coordinate through short written handoffs. Agent 1 publishes its MCP API mapping early; Agents 2 and 3 may inventory and build behind local interfaces first, then bind to that mapping.

## Dependency plan

| Wave | Agent 1 — Server | Agent 2 — Extension | Agent 3 — Desktop | Agent 4 — Integration QA |
|---|---|---|---|---|
| 0. Align | Inspect server paths and publish proposed MCP/API mapping. | Inspect extension pathways and list required server calls. | Inspect Desktop workflows and list required server calls. | Inventory existing tests and draft acceptance coverage. |
| 1. Foundation | Own phases 1.4–1.7 and server data/API design. | Implement client-side changes against approved contract or typed adapter boundary. | Implement Desktop-side changes against approved contract or client interface. | Draft protocol/state/failure tests without editing production code. |
| 2. Component work | Own Phase 2 and server portions of intake, security, and recovery. | Own extension intake, browser workers, GitHub/repository client flow, and browser recovery. | Own planning/A0 Desktop lifecycle, dashboard, and Desktop conversation cleanup. | Add tests and fixtures for the contract and component behavior as interfaces stabilize. |
| 3. Handoff | Document API/migrations and server evidence. | Document extension state/recovery behavior and evidence. | Document Desktop operations and evidence. | Reconcile test plan, run targeted suites when components are ready, report gaps. |
| Final | **Codex** reviews all branches together, resolves integration issues, runs the final verification set, and reports pass/fail/blocked evidence. No merge occurs without separate authorization. |

## Agent 1 — MCP server, workflow state, and APIs

**Branch:** `agentsync2/server-orchestrator`
**Owned paths:** `local-mcp-test-plugin/server/**`; new `docs/AGENTSYNC-2-MCP-API-MAPPING.md`.
**Do not edit:** `src/**`, `entrypoints/**`, `desktop/**`, `tests/**`, `schemas/**`, shared workflow/state/protocol specs.

### Phases

- **A — Contract map:** Complete checklist 1.4–1.7 for the server boundary. Map existing MCP and HTTP operations to the v2 message types, identify required request/response fields, auth/ownership checks, migration impacts, retry semantics, and deprecations. Commit the mapping doc early so the other agents can integrate.
- **B — Durable server foundation:** Implement checklist 2.1–2.9: SQLite schema/migrations; per-client registration and credentials; multi-extension and Desktop ownership; heartbeat and lease fencing; durable queues/events; state/version/idempotency handling; workflow-scoped pause/resume; task cursor; prompt/response records; validated MCP operations; bounded A0 summaries.
- **C — Intake and recovery:** Implement server-side portions of checklist 3.2/3.6/3.7, 9.7/9.8/9.11/9.12, and 10.1–10.4. Keep original TODO content and prepared task list distinct. Never advance the cursor on an unverified completion report.
- **D — Handoff:** Provide migration notes, endpoint/tool inventory, focused server checks, and a mapping from implemented items to checklist IDs. Identify client changes required from Agents 2 and 3.

### Acceptance evidence

Show independent extension credentials; idempotent duplicate upload/message behavior; ordered task release/advance; restart recovery; stale-epoch rejection; rejected invalid/unauthorized packets; scoped pause; durable response references; and migration behavior against existing local data. Do not claim external UI exactly-once behavior.

## Agent 2 — Chrome extension and worker execution

**Branch:** `agentsync2/extension-workers`
**Owned paths:** `src/**`, `entrypoints/**`.
**Do not edit:** `local-mcp-test-plugin/server/**`, `desktop/**`, `tests/**`, `schemas/**`, shared workflow/state/protocol specs.

### Phases

- **A — Client map:** Complete extension-side inventory for checklist 3.1, 4, 6, 8, 9, and 10.8–10.9. Identify current Dexie tables and behavior that must be preserved; send required MCP calls/fields to Agent 1.
- **B — Intake and client sync:** Implement extension upload of raw TODO/repository/policy context, duplicate-safe request IDs, workflow progress, client identity, status/blocker UI, and reconciliation of local Dexie state with server-authoritative state.
- **C — Worker lifecycle:** Implement browser conversation ownership; stages A–E; assignment validation; `NOT_REQUIRED`; dependency-aware dispatch; bounded concurrency; confirmed submissions; complete stable response capture; durable response upload; follow-up and finish handling.
- **D — Repository/recovery:** Connect existing GitHub/repository capabilities to the workflow's accepted task and closeout contract. Implement extension-side recovery for uncertain send/capture, tab loss, reconnect/restart, stale ownership, and provider limits. Do not merge unless explicitly authorized by the workflow policy.
- **E — Handoff:** Report path/file ownership, persisted-vs-server state behavior, UI changes, targeted checks, and checklist IDs completed/blocked.

### Acceptance evidence

Demonstrate multiple independent workflows on registered extension clients; safe duplicate upload; only owned chats operated; four/five assigned-worker outcomes handled correctly including `NOT_REQUIRED`; dependency/pause behavior; response persistence before reporting; and no blind resend after an uncertain send.

## Agent 3 — Desktop planning, A0, and dashboard

**Branch:** `agentsync2/desktop-orchestration`
**Owned paths:** `desktop/AgentSync.Desktop/**`.
**Do not edit:** `local-mcp-test-plugin/server/**`, `src/**`, `entrypoints/**`, `tests/**`, `schemas/**`, shared workflow/state/protocol specs.

### Phases

- **A — Desktop map:** Complete Desktop-side inventory for checklist 3.3–3.5, 4.1–4.5, 5, 10.5–10.7, and Desktop-owned parts of 9/11. Send required tool/API calls to Agent 1.
- **B — Planning/A0 lifecycle:** Implement registration, durable command recovery, dedicated planning conversation, validated task-list handoff, multiple A0 supervisors within capacity, initialization/instruction acknowledgment, repository preflight, blocker/decision flow, and task-specific summaries through the approved APIs.
- **C — Conversation reliability:** Reuse the verified temporary-chat test primitives where appropriate, but implement production A–E behavior separately. Verify conversation identity, drafts, submissions, completion, and stable response capture; reconcile before retry or replacement.
- **D — Dashboard and cleanup:** Implement multi-workflow status, agent/prompt/round state, blockers, recovery, repository and cleanup outcomes; pause/resume/stop/recover/open/respond/approve/history/report controls. Clean up only registered Desktop-owned conversations after server authorization and verified closeout.
- **E — Handoff:** Report supported UI states/actions, API contract dependencies, targeted checks, and checklist IDs completed/blocked.

### Acceptance evidence

Demonstrate independent A0/planning chats, restart recovery, blocker isolation, accurate dashboard state, pause semantics, exact conversation verification, and cleanup results that distinguish deleted/archived/present/uncertain.

## Agent 4 — Integration tests, failure injection, and documentation

**Branch:** `agentsync2/integration-qa`
**Owned paths:** `tests/**`, `scripts/**`, new `docs/AGENTSYNC-2-TEST-PLAN.md`.
**Do not edit:** production code under `src/**`, `entrypoints/**`, `desktop/**`, or server code; do not edit the shared schema/state/workflow contract files.

### Phases

- **A — Coverage map:** Map every mandatory acceptance scenario and recovery group to an existing or proposed test. Identify which checks are unit, integration, simulated failure, or live smoke.
- **B — Test fixtures:** Build reusable fixtures for protocol envelopes, multiple clients/workflows, task ordering, leases, idempotency, and old-to-new data migration. Add tests only against settled contracts or use explicit pending markers for unmapped behavior.
- **C — Failure tests:** Add failure-injection coverage for uncertain submissions, partial/missing responses, restarts, stale clients, duplicate/late messages, dependency failure, rate limits, repository uncertainty, and cleanup uncertainty.
- **D — Integration/release guide:** Document reproducible build/test commands, fixture setup, evidence requirements, unsupported/live-only checks, and known limits in the owned test-plan doc. Do not change implementation docs owned by other agents; submit precise doc-update suggestions.
- **E — Handoff:** Run targeted suites when corresponding branches are ready; provide exact command/output summaries and checklist IDs passed/failed/blocked. Avoid calling tests against unfinished interfaces “passing.”

### Acceptance evidence

Tests exercise cross-client/task boundaries and negative authorization cases, report deterministic results, and clearly distinguish simulated checks from live UI/provider checks. Final full-suite verification remains Codex-owned.

## Final integration check — Codex after all four handoffs

I will not mark the work complete when agents merely finish their prompts. After their branches are available, I will:

1. Verify each branch is based on the agreed baseline, inspect its complete diff, confirm file ownership, and reconcile the four handoffs against checklist items and the gap report.
2. Review the server API mapping, JSON Schema compatibility, migrations, and client calls together; identify and fix integration mismatches before considering acceptance.
3. Review new code and tests for state-transition, authorization, stale-owner, idempotency, correlation, recovery, security, and data-loss issues.
4. Run the relevant extension typecheck/build/test suites, Desktop build/tests, server tests, integration tests, and schema validation; record exact commands and outcomes. Add no claim for live behavior without a live check.
5. Exercise end-to-end and failure scenarios: multiple clients/workflows, ordered task cursor, dependencies, blocker isolation, restart/reconnect, uncertain prompt reconciliation, repository closeout/authorization, and cleanup of only registered conversations.
6. Check documentation and checklist accuracy, remote branch/commit state, and remaining blockers. Produce a final pass/fail/blocked matrix with evidence and state whether the definition of done is met.
7. Keep merge/release as a separate action; the confirmed policy requires explicit authorization and applicable repository rules.

## Start message

Use the four copyable agent prompts below as four separate tasks. Start them from the same updated `main` baseline, each in its own worktree/branch. The supervisor should collect Agent 1's API mapping early and have Agents 2–4 send their interface requirements and coverage plans before they integrate.

### Copyable prompt — Agent 1

```text
You are Agent 1 for AgentSync 2: MCP server, workflow state, and APIs. Work in a separate branch/worktree from the latest main of https://github.com/tammamalbony/outis-. Read AGENTS.md and docs/AGENTSYNC-2-IMPLEMENTATION-CHECKLIST.md, docs/AGENTSYNC-2-PHASE-0-GAP-REPORT.md, docs/AGENTSYNC-2-WORKFLOW.md, docs/AGENTSYNC-2-STATE-MODEL.md, docs/AGENTSYNC-2-PROTOCOL-SCHEMAS.md, and schemas/agentsync-v2-message.schema.json first. Your owned paths are local-mcp-test-plugin/server/** and the new docs/AGENTSYNC-2-MCP-API-MAPPING.md. Do not edit other agents' paths or shared contracts. Follow checklist phases A–D in your assignment in docs/AGENTSYNC-2-PARALLEL-WORK-PLAN.md: publish the MCP/API mapping early, then implement durable multi-client orchestration, state/migrations, task cursor, idempotent queues/messages, validation, recovery coordination, and bounded A0 summaries. Keep backward compatibility explicit; do not claim UI exactly-once behavior. Commit/push only your branch. Do not merge, publish, or touch production user data. At each handoff report checklist IDs, exact changed paths/commits, checks actually run, failures, limitations, and client API requirements.
```

### Copyable prompt — Agent 2

```text
You are Agent 2 for AgentSync 2: Chrome extension and worker execution. Work in a separate branch/worktree from the latest main of https://github.com/tammamalbony/outis-. Read AGENTS.md and the checklist, Phase 0 gap report, workflow spec, state model, protocol guide, and JSON Schema first. Your owned paths are src/** and entrypoints/** only. Do not edit server, Desktop, tests, schema, or shared contract paths. Follow checklist phases A–E in docs/AGENTSYNC-2-PARALLEL-WORK-PLAN.md: preserve and adapt current extension workflow behavior; implement server-synchronized TODO intake/progress, independent client identity, owned conversation handling, prompt stages A–E, assignment/dependency/NOT_REQUIRED scheduling, response capture/persistence, repo/closeout integration, and extension recovery. Send Agent 1 your exact API needs early; build behind an adapter until its mapping is published. Never blindly resend an uncertain prompt or operate another client's chat. Commit/push only your branch; do not merge or publish. Report checklist IDs, paths/commits, actual checks, failures, limitations, and required Desktop/server changes.
```

### Copyable prompt — Agent 3

```text
You are Agent 3 for AgentSync 2: Desktop planning, A0, and dashboard. Work in a separate branch/worktree from the latest main of https://github.com/tammamalbony/outis-. Read AGENTS.md and the checklist, Phase 0 gap report, workflow spec, state model, protocol guide, and JSON Schema first. Your owned paths are desktop/AgentSync.Desktop/** only. Do not edit server, extension, tests, schema, or shared contract paths. Follow checklist phases A–E in docs/AGENTSYNC-2-PARALLEL-WORK-PLAN.md: implement registered Desktop client behavior, planning and A0 lifecycle, task-list handoff, repository preflight, blocker/decision routing, conversation identity and recovery, multi-workflow dashboard/controls, and authorized cleanup of exact Desktop-owned conversations. Send Agent 1 your API needs early and bind to its mapping when available. Reuse verified test primitives but do not treat the temporary chat wizard as production workflow. Commit/push only your branch; do not merge or publish. Report checklist IDs, paths/commits, actual checks, failures, limitations, and required server/extension changes.
```

### Copyable prompt — Agent 4

```text
You are Agent 4 for AgentSync 2: integration tests, failure injection, and documentation. Work in a separate branch/worktree from the latest main of https://github.com/tammamalbony/outis-. Read AGENTS.md and the checklist, Phase 0 gap report, workflow spec, state model, protocol guide, and JSON Schema first. Your owned paths are tests/**, scripts/**, and the new docs/AGENTSYNC-2-TEST-PLAN.md only. Do not edit production code or the shared contract docs/schema. Follow checklist phases A–E in docs/AGENTSYNC-2-PARALLEL-WORK-PLAN.md: map acceptance and recovery cases, add contract/migration/idempotency/client-isolation/failure-injection coverage against settled interfaces, document reproducible checks and live-only limitations, then run targeted suites only when the relevant component branch is ready. Coordinate API expectations with Agent 1 and component behavior with Agents 2 and 3. Clearly label simulated versus live checks; do not report unfinished-interface tests as passing. Commit/push only your branch; do not merge or publish. Report checklist IDs, paths/commits, exact commands/results, failures, and untested cases. Codex performs the separate final full integration check after all four handoffs.
```
