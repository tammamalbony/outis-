# AgentSync 2 — Implementation To‑Do List

**Status:** Phases 0–13 audited on integration head `5908ba9`. Overall acceptance remains open. Each phase records verified work and its remaining acceptance gaps.

**How we’ll use it:** You can edit this file at any point. We’ll work through the remaining items in dependency order, inspect the repository before changing it, agree on consequential open choices, and record evidence here. A checked item means its acceptance check passed; it does not mean only that code was written. Partial implementation and unverified live behavior remain open.

### Current implementation status — 2026-11-28

- **Server:** durable SQLite orchestration, client credentials, scoped commands, task validation/cursor, prompt and response records, recovery fencing, bounded A0 summaries, operator-gated verification, and ARCHIVE-only cleanup are implemented on `agentsync2/server-orchestrator`. MCP identity is process-bound rather than bound to an A0 conversation; automatic recovery and independent external-evidence verification remain limited. Selected execution blockers have scoped decision and continuation coverage.
- **Extension:** TODO intake, worker A–E, server leases, response persistence, uncertain-send recovery, one-use worker blocker continuations, and owner/epoch-gated ARCHIVE cleanup are implemented on `agentsync2/extension-workers`. Live Chrome/provider and repository closeout behavior remain unverified or unsupported.
- **Desktop:** planning and A0 guided conversation runner, blocker decisions, active-task plan, round review, D_FOLLOW_UP, and E_FINISH/TASK_COMPLETE reporting across rounds are implemented on `agentsync2/desktop-orchestration`. Trusted preflight and task verification remain local operator gates; Desktop handles authorized archive for its owned conversations. Exact-title rename automation and live provider behavior remain open.
- **QA:** schema, dispatcher, worker recovery, and Desktop fixture checks are on the integrated branch. The complete live multi-client workflow and real cleanup are still open.
- **Evidence:** [integrated test results and limits](AGENTSYNC-2-TEST-PLAN.md#current-integrated-evidence--2026-11-28).

## Phase 0 — Confirm scope and baseline

- [x] 0.1 Confirm the repository, branch, and working copy to use.
- [x] 0.2 Inventory the extension, WPF desktop app, MCP server/plugin, task-preparation skill, docs, and existing tests.
- [x] 0.3 Compare the actual implementation with the pasted specification; mark each requirement **implemented / partial / missing / conflicting / unverified** with file and evidence.
- [x] 0.4 Review existing uncommitted work and protect it from accidental overwrite.
- [x] 0.5 Produce a dependency-ordered gap report and update this checklist to match what the audit finds.
- [x] 0.6 Resolve scope and policy choices listed under **Decisions to confirm** before the affected implementation begins.

**Gate:** Reviewed gap report, repository state, and revised checklist. No implementation assumptions are treated as facts before this gate.

## Phase 0 audit result — 2026-11-28

- **Repository:** `tammamalbony/outis-`; default branch `main`; local checkout `C:\Users\SW-13\Desktop\outis-`; baseline `7e66502` (`Move the repository test to the Local MCP bridge tab`). The checkout was clean and matched `origin/main` when inspected.
- **Inventory:** WXT/TypeScript Chrome extension, WPF Desktop app, Python SQLite local MCP server/plugin, project docs, test suites, and packaged release directories. The source tree also contains an existing Dexie-backed extension workflow/agent system.
- **Evidence-based comparison:** [Phase 0 gap report](AGENTSYNC-2-PHASE-0-GAP-REPORT.md).
- **Working-copy protection:** A separate prior audit checkout has unrelated uncommitted changes; it was not used. No repository code or tests were changed/run during this audit.
- **Decisions:** User confirmed the proposed defaults on 2026-11-28. The selected component boundaries and target policies are recorded in [the workflow specification](AGENTSYNC-2-WORKFLOW.md).
## Phase 1 — Architecture, contracts, and migration plan

**Audit evidence.** API mapping covers legacy compatibility, durable transactions, idempotency, auth and timing defaults. Prior review of the complete diagram set could not be established.

- [x] 1.1 Define component boundaries: MCP server owns workflow state; Desktop owns planning/A0 UI control; extension owns assigned browser conversations; MCP plugin is the communication interface.
- [x] 1.2 Define workflow/entity identifiers, ownership rules, state machines, event types, and state transitions.
- [x] 1.3 Define versioned JSON schemas for plans, worker results, blockers, user decisions, task completion, closeout, cleanup, and recovery.
- [x] 1.4 Map existing MCP tools/protocols to required capabilities; specify compatibility adapters instead of duplicating tools.
- [x] 1.5 Define durable data model, transaction boundaries, idempotency keys, event history, and migration/backward-compatibility approach.
- [x] 1.6 Define extension/desktop authentication, registration, heartbeats, ownership leases, fencing, and scoped permissions.
- [x] 1.7 Define configurable capacity limits, timeouts, retry/round limits, and timing settings.
- [ ] 1.8 Write and review the end-to-end workflow and state diagrams before implementation.

**Gate:** Approved contracts, state model, migration plan, and dependency plan.

## Phase 2 — Durable MCP orchestration foundation

**Audit evidence.** Dispatcher tests cover migration/restart, credentials, stale versions, replay and summaries. Complete state machines, external error evidence and broader recovery/closeout operations remain partial.

- [x] 2.1 Add or extend persistent storage for clients, TODO inputs, workflows, tasks/cursor, agents, conversations, prompts/responses, rounds, decisions, repository operations, cleanup, and events.
- [x] 2.2 Add migrations, version checks, and safe startup/restart behavior.
- [x] 2.3 Implement client registration, independent credentials, heartbeat, ownership leases, and stale-client fencing.
- [x] 2.4 Implement durable command/event queues, acknowledgments, idempotency, state-version checks, and duplicate delivery handling.
- [ ] 2.5 Implement workflow/task/agent/conversation/prompt/round/repository/cleanup state machines with transactional transitions.
- [ ] 2.6 Persist original TODOs, prompt bodies/fingerprints, complete raw responses/fingerprints, decisions, errors, and recovery evidence.
- [ ] 2.7 Implement workflow-scoped pause, resume, stop, cancellation, and failure states without affecting unrelated workflows.
- [ ] 2.8 Add validated, authorized MCP operations for workflow intake, task lists, assignments, responses, blockers, status, recovery, closeout, and cleanup.
- [x] 2.9 Add bounded task-specific A0 summaries with references to source records.

**Gate:** Server state survives restart; duplicate requests are safe; state transitions reject stale or unauthorized actions.

## Phase 3 — TODO intake and task preparation

**Audit evidence.** TODO intake, idempotent persistence, routing to an online Desktop, ordered task validation and scoped blockers are implemented. Desktop prompts the planning conversation to use the skill if available. Automatic skill invocation and live planning remain unverified. Task-level repository context is validated when present and is currently optional.

- [x] 3.1 Extend extension intake to capture TODO content, repository/branch, user instructions, requirements, preferences, permissions, and merge/cleanup policy.
- [x] 3.2 Persist each upload and acknowledge it; repeated request IDs must not create duplicate workflows.
- [x] 3.3 Route each workflow to an available registered Desktop instance.
- [ ] 3.4 Create a dedicated planning conversation and invoke the existing task-preparation skill/plugin.
- [ ] 3.5 Require ordered tasks with IDs, descriptions, dependencies, acceptance criteria, deliverables, capabilities, and repository context.
- [x] 3.6 Validate and persist the complete task list; block execution until valid.
- [x] 3.7 Pause only the affected workflow when planning needs clarification.

**Gate:** Multiple TODO files become separate, durable workflows with validated task lists.

## Phase 4 — Conversation lifecycle and prompt stages A–E

**Audit evidence.** Desktop and worker code implement the supported stages and checkpoint intent before UI interaction. Exact identity, uncertain send and stable capture have fixture coverage. Live A–E and conversation retention remain open.

- [ ] 4.1 Implement stage A initialization: verify empty new chat, send identity/wait prompt, capture stable reference, persist acknowledgment, retain chat.
- [ ] 4.2 Implement stage B instructions: verify identity/idle state, send versioned role/scope/protocol instructions, validate acknowledgment.
- [ ] 4.3 Implement stage C work prompts with all correlation IDs, scope, dependencies, branch/worktree, acceptance criteria, and deliverables.
- [ ] 4.4 Implement stage D follow-ups in the same conversation with prior-round references and bounded retries.
- [ ] 4.5 Implement stage E finish acknowledgments with files, artifacts, verification, limitations, blockers, and explicit completion status.
- [x] 4.6 Persist prompt intent before UI action; record confirmed or uncertain result after it.
- [ ] 4.7 Use verified URLs/references or a validated fallback; never invent a conversation identity.
- [ ] 4.8 Preserve production conversations until workflow closeout and authorized cleanup.

**Gate:** A0 and workers can be initialized, instructed, reused, and finished without losing verified conversation identity.

## Phase 5 — Desktop planning and A0 control

**Audit evidence.** Desktop exposes guided planning, A0, active-task context, packet parsing and blocker decisions. Trusted local preflight exists. Full preflight, setup locking, persistent multi-A0 operation and cross-process reconciliation remain open.

- [ ] 5.1 Register Desktop with the server and recover its assigned work after restart.
- [ ] 5.2 Manage independent planning chats and multiple persistent A0 supervisors.
- [ ] 5.3 Implement the A0 initialization/instructions lifecycle and persist ownership, identity, reference, acknowledgment, and instruction version.
- [ ] 5.4 Run repository preflight: accessibility, permissions, branch/commit, setup/version, skills, worktrees, build/tests, conflicts, and protection rules.
- [ ] 5.5 Prevent duplicate initialization with versioned setup records and repository-level locking.
- [x] 5.6 Deliver only the active task, relevant decisions, and needed context to A0.
- [x] 5.7 Detect valid protocol packets; save ordinary discussion without treating it as a command.
- [x] 5.8 Present blockers with the question, rationale, options, recommendation, consequences, and partial-work status.
- [ ] 5.9 Recover A0 conversations and reconcile state after Desktop restart.

**Gate:** A workflow cannot start execution before task preparation and repository readiness are accepted.

## Phase 6 — Extension client and worker execution

**Audit evidence.** Server enforces independent ownership and layered plan validation. Extension shows task progress and blockers, with incomplete conversation display and stale dispatch copy. Worker setup, results, dependencies and follow-ups have code or fixture evidence. Live capture, concurrency and bounded correction remain open.

- [x] 6.1 Register multiple extension installs/profiles independently and route commands by ownership.
- [ ] 6.2 Display uploaded workflows, progress, blockers, status, and assigned conversations.
- [ ] 6.3 Initialize only assigned workers; mark unused slots `NOT_REQUIRED`.
- [ ] 6.4 Send versioned worker instructions only when needed and wait for acknowledgment before work.
- [ ] 6.5 Validate A0 plans: all A1–A5 slots, assignments, prompts, dependencies, authorized IDs, repository/file scopes, branches, deliverables, and acceptance criteria.
- [ ] 6.6 Safely extract/validate JSON; reject malformed, stale, conflicting, cyclic, duplicate, or unauthorized plans; request bounded correction.
- [ ] 6.7 Dispatch independent work concurrently only within configured capacity and ownership/file-scope rules; honor dependencies and workflow pauses.
- [ ] 6.8 Confirm actual prompt submission, wait for generation and stable complete response, correlate to the prompt, persist locally and on server before reporting success.
- [ ] 6.9 Record round outcomes (complete, follow-up, blocked, failed, cancelled, not required); never count failure/blockage as success.
- [ ] 6.10 Reuse existing workers and A0 for ordinary follow-up rounds.

**Gate:** One workflow’s tasks run sequentially; independent workers/workflows can run concurrently within configured limits.

## Phase 7 — A0 review and task completion

**Audit evidence.** Server tests cover dependency rounds, cross-round finish references and ordered cursor advance behind trusted operator verification. Full handoff evidence coverage and independent verification of external evidence remain open. Desktop validates and submits TASK_FAILED from a captured A0 review. The server marks the task and round failed and leaves the cursor and later tasks unchanged.

- [ ] 7.1 Submit one consolidated round result referencing every worker response, execution, and artifact.
- [ ] 7.2 Generate a bounded A0 summary including completed/remaining work, files, branches/commits, tests, errors, blockers, dependencies, conflicts, and next actions.
- [ ] 7.3 Require A0 to choose `CONTINUE`, `BLOCKED`, `TASK_COMPLETE`, or `TASK_FAILED` with a valid structured packet.
- [x] 7.4 For `CONTINUE`, validate the next plan and increment the round without restarting preparation or agents.
- [ ] 7.5 For `BLOCKED` or `TASK_FAILED`, preserve state and pause/escalate only the affected workflow.
- [ ] 7.6 Before accepting task completion, verify acceptance criteria, blockers, worker outcomes, finish acknowledgments, artifacts/commits, and test evidence.
- [x] 7.7 Let only the server mark a task complete and advance its durable cursor.

**Gate:** No task advances on an unverified A0 completion claim.

## Phase 8 — Repository integration and closeout

**Audit evidence.** Desktop collects a scoped A0 closeout in the existing conversation, stores the captured observations and submits a structured report to the server. Passing reports enter operator approval. Incomplete reports stay in repository closeout and can be retried from Desktop. Branch/scope validation exists, with production worktree integration, remote verification, merge authorization and uncertain remote-operation reconciliation still open.

- [ ] 8.1 Define isolated worker branches/worktrees, file ownership, and A0-controlled integration.
- [ ] 8.2 Collect changes and resolve conflicts without losing worker results.
- [ ] 8.3 Verify required artifacts, full build/test results, outstanding issues, commits, remote synchronization, and pull request state.
- [ ] 8.4 Enforce configured merge authorization and branch protections; workers cannot merge directly to the target branch.
- [ ] 8.5 Reconcile uncertain push/PR/merge outcomes against actual remote state before retry.
- [ ] 8.6 Persist a structured closeout report and enter blocked/waiting-approval state if checks, authorization, or conflicts remain.

**Gate:** Repository outcome is evidenced and accepted before cleanup begins.

## Phase 9 — Recovery and reconciliation

**Audit evidence.** Simulations cover uncertain Send, provisional Stop, wrong chat, unstable reply, unsent draft, interrupted store/ACK, provider blocking and stale ownership. Chrome production journals use local storage. Cross-process recovery, missing-chat replacement, late-response capture, live provider/network reconciliation, takeover and remote operation recovery remain open. Archive uncertainty has local operator reconciliation.

- [ ] 9.1 Reconcile uncertain Send clicks using latest user message, prompt ID/fingerprint, and generation state before retry.
- [ ] 9.2 Recover provisional submission when Stop appears; recover completed responses without resending.
- [ ] 9.3 Detect page errors, interrupted generation, missing/partial/unstable responses, and wrong-conversation navigation.
- [ ] 9.4 Reopen closed tabs from saved references; preserve missing-conversation history and register a verified replacement only after reconciliation.
- [ ] 9.5 Preserve existing unsent drafts and pause for resolution instead of overwriting.
- [ ] 9.6 Restore extension, Desktop, and MCP state after restart; recover queues/cursors and reject stale responses.
- [ ] 9.7 Reconnect after internet loss and reconcile external conversation state before resuming.
- [ ] 9.8 Pause on usage limits, expired authentication, CAPTCHA, or human verification; require legitimate access restoration.
- [ ] 9.9 Record late responses as historical evidence; do not apply them to a newer round.
- [ ] 9.10 Handle invalid JSON, ordinary A0 discussion, unanswered blockers, failed dependencies, unused workers, incomplete results, timeouts, and retry-limit escalation.
- [ ] 9.11 Recover ownership loss and parallel file conflicts without split-brain writes.
- [ ] 9.12 Reconcile uncertain repository operations and failed/uncertain conversation deletion before retrying.

**Gate:** Failure injection demonstrates state preservation and safe reconciliation; uncertain external UI actions are never blindly repeated.

## Phase 10 — Security, concurrency, and user interface

**Audit evidence.** Client credentials, fencing, scoped packet validation, capacity limits and pause/stop exist. Dashboard and extension controls are partial. Account-level limits, MCP conversation identity, full secret exclusion, control coverage and timing telemetry remain open.

- [ ] 10.1 Add configurable concurrency limits at server, Desktop, extension, account, repository, and workflow levels.
- [ ] 10.2 Enforce independent client credentials, scoped authorization, heartbeat expiry, ownership epochs, and single active execution owner per conversation.
- [ ] 10.3 Protect secrets; exclude them from prompts, logs, and reports.
- [ ] 10.4 Treat uploaded content and agent responses as data; validate all plans/tool arguments against workflow scope.
- [ ] 10.5 Build a Desktop dashboard for clients, workflows, tasks, agents, prompt stage/round, conversations, blockers, recovery, repository, and cleanup.
- [ ] 10.6 Add controls for start/pause/resume/stop/recover/retry/open chat/respond/approve/view history/export report.
- [ ] 10.7 Ensure pause stops new dispatch while monitoring current responses; stop preserves and labels running/uncertain work.
- [ ] 10.8 Add compact extension progress and blocker interface.
- [ ] 10.9 Make timing configurable and record actual durations for future tuning.

**Gate:** UI reflects durable state and controls cannot bypass server authorization/state rules.

## Phase 11 — Cleanup and workflow completion

**Audit evidence.** The server checks unresolved tasks/prompts and pending closeout and queues archive by exact owner and epoch. Verified closeout follows the recorded policy. RETAIN completes without cleanup, ARCHIVE_AFTER_CLOSEOUT requires explicit selection, and DELETE_AFTER_CLOSEOUT stays pending. Server tests cover these cases and reject previously queued archive commands when the policy disallows them. Chrome has exact-URL archive checks and persists results. Desktop verifies the exact registered title, latest durable turn and idle empty composer before consuming a one-use archive authorization. Deletion and live archive verification remain open.

- [ ] 11.1 Require all tasks resolved, no active prompts, durable responses/reports, accepted closeout, and allowed policy before cleanup.
- [ ] 11.2 Send cleanup only to clients owning registered planning/A0/worker conversations.
- [ ] 11.3 Verify exact conversation identity and idle state before deletion; never touch unrelated chats.
- [ ] 11.4 Verify and persist each cleanup result; distinguish deleted, archived, present, and uncertain.
- [ ] 11.5 Recover failed cleanup by reconciliation; retain `CLEANUP_PENDING` until policy requirements pass.
- [ ] 11.6 Mark workflow `COMPLETED` only after required closeout and cleanup conditions are satisfied.

**Gate:** Cleanup evidence is stored and unrelated conversations remain untouched.

## Phase 12 — Verification, documentation, and release readiness

**Audit evidence.** Schema, dispatcher, migration, worker simulation and Desktop fixture checks cover a reproducible subset. Full integration, fault injection, live smoke, repository closeout/cleanup and release-ready operational documentation remain open. The manifest audit blocker was resolved. A clean run of `pnpm verify` passed on `e818fc6`, including the production build and permission audit.

- [x] 12.1 Add unit tests for schemas, transitions, idempotency, permissions, scheduling, summaries, and migrations.
- [ ] 12.2 Add integration tests across server, Desktop, plugin, and extension.
- [ ] 12.3 Add simulated failure tests for each recovery group in Phase 9.
- [ ] 12.4 Verify multi-client/multi-workflow scenarios, task ordering, worker dependencies, blockers, retries, restart recovery, and state isolation.
- [ ] 12.5 Verify repository closeout, unauthorized-merge prevention, uncertain-operation reconciliation, cleanup, and unrelated-chat protection.
- [x] 12.6 Run builds and relevant suites for all components; record exact commands and outcomes in the [integrated test plan](AGENTSYNC-2-TEST-PLAN.md#current-integrated-evidence--2026-11-28).
- [ ] 12.7 Run live smoke checks where supported and clearly mark anything not live-verified.
- [ ] 12.8 Update `docs/AGENTSYNC-2-WORKFLOW.md`, protocol/tool docs, setup/config docs, diagrams, limitations, and migration guidance.
- [x] 12.9 Produce an evidence-based completion report; do not claim features/tests/live checks that were not observed.

**Final gate:** Components communicate, workflow state survives interruption, tasks advance in order, repository results are verified, and cleanup follows the configured policy.

## Phase 13 — Final integration check by Codex

**Audit evidence.** Compared all four workstream diffs and verified the pinned base and each tip in the integration head. Supported contracts and guards were reviewed. MCP conversation binding and external evidence verification remain open, as do full live/failure scenarios.

- [x] 13.1 Inspect all four agent branches/diffs, verify shared baseline and file ownership, and reconcile handoffs against this checklist.
- [ ] 13.2 Review API/schema/migration/client compatibility together and resolve integration mismatches.
- [ ] 13.3 Review authorization, ownership fencing, idempotency, state transitions, correlation, data preservation, and recovery behavior.
- [x] 13.4 Run relevant extension, Desktop, server, schema, and integration checks; record exact commands and outcomes in the [integrated test plan](AGENTSYNC-2-TEST-PLAN.md#current-integrated-evidence--2026-11-28).
- [ ] 13.5 Verify end-to-end and failure scenarios across multiple clients/workflows, task order/dependencies, blockers, restarts, uncertain submissions, repository closeout, and cleanup.
- [x] 13.6 Reconcile documentation, completion evidence, remote commits, and remaining blockers; report pass/fail/blocked status against definition of done.
- [x] 13.7 Keep merge/release separate until explicitly authorized under the confirmed policy. The user authorized the branch merge to `main`. Release acceptance remains open.

**Final gate:** Codex verifies evidence across all four workstreams after their handoffs. Agent completion alone does not close the project.
## Decisions to confirm

The user confirmed these target decisions on 2026-11-28. They define intended behavior and do not claim it is already implemented:

- [x] One persistent A0 supervisor per TODO workflow.
- [x] A separate planning conversation prepares the ordered task list.
- [x] A1–A5 workers are persistent per workflow and initialized only when needed.
- [x] Chrome extension controls workers by default; Desktop worker control is optional.
- [x] MCP server is the authoritative workflow-state store; clients keep only recovery journals/temporary state.
- [x] Tasks are sequential within one workflow; separate workflows may run concurrently.
- [x] Independent workers run in parallel when dependencies, permissions, and isolation allow.
- [x] Conversation URL is preferred; verified Desktop reference is fallback.
- [x] A0 controls integration; merge happens only when explicitly authorized and repository rules permit.
- [x] Cleanup occurs after verified repository closeout; archive is not equivalent to deletion.

## Completion report

Use the [remaining-work TODO](AGENTSYNC-2-REMAINING-WORK.md) to track the open acceptance items in execution order.

The [audit rerun](AGENTSYNC-2-TEST-PLAN.md#phase-audit-rerun) records the commands and results. The remaining acceptance work includes verifying repository integration and closeout against a live repository, and proving the end-to-end workflow with dedicated live clients. Deletion still requires implementation. The live run also needs verified repository outcomes and evidence that unrelated chats are untouched.
