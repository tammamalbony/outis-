# AgentSync 2 — Agent 3 Desktop handoff

Status: **partial implementation, not acceptance-tested; do not merge or publish as production-ready.**

Base: `a6f5e7bd41d01d8ad18e6a8e823b07dfc3550ea0`; branch: `agentsync2/desktop-orchestration`. Only Desktop-owned files were changed. The API requirements were published early in AGENTSYNC-2-API-NEEDS.md (65694af); no direct inter-agent delivery receipt is available. The transport and preparation protocol were aligned with Agent 1's server implementation inspected at 98150f862c59052236520c8a3d071ae38a3b6ed2, not an integrated build.

## Implemented source slices

- WorkflowV2Client.cs: per-origin installation registration and DPAPI credential storage, authenticated loopback v2 calls, heartbeat, workflow listing/status, command metadata, version-checked controls and durable exact-request control retry. Legacy bridge remains separate.
- WorkflowDashboard.cs / MainWindow.xaml.cs: multi-workflow dashboard with registration, status, queue metadata, pause/resume/stop/recover and pending-control reconciliation. RECOVER is enabled only in server-supported states, asks for confirmation and explains that uncertain prompts must be reconciled before resuming. RESUME is offered from RECOVERING and the server enforces prompt and client-liveness prerequisites. Status is explicitly stale on refresh failure. Queue remains read-only and does not send delivery acknowledgment.
- DesktopPromptJournal.cs: encrypted per-command/per-prompt checkpoints, ownership/epoch correlation, A–E stage labels, exact prompt identity and fingerprint, durable send intent and response observation reconciliation. No automatic repeat of uncertain send.
- ProductionConversation.cs / DesktopChat.cs: separate production observation boundary, unique exact-title search, prior/current turn verification, draft preservation, empty-view observation. Legacy search default unchanged.
- WorkflowPlanning.cs: v2 planning prompt builder and strict task-list/blocker JSON parsing, dependency and scope checks; no invocation of a verified production planning conversation yet.
- WorkflowV2Protocol.cs: typed owned conversation correlation, server-reserved message IDs, encrypted idempotency receipts, lease calls, evidence and prompt records, submission intent/status, verified identity fallback, raw response persistence before AGENT_RESPONSE, initialization/instruction ACKs and validated planning packet handoff. This adapter is not connected to an active UI execution loop.
- AgentSync.Desktop.csproj: conditional orchestrator.py and shared schema content in Desktop build output. Server must resolve the packaged schema path.

## Checklist / phases

| Assignment | Checklist | Status |
|---|---|---|
| A Desktop inventory/API handoff | 3.3–3.5, 4.1–4.5, 5, 10.5–10.7, Desktop parts of 9/11 | Inventory and written requirements delivered; direct receipt unverified |
| B planning/A0 | 3.3–3.5, 5 | Partial: transport, registration, planning validation, protocol adapter; production planner/A0 runner, preflight, summaries, blocker/decision UI and concurrent execution remain unfinished |
| C conversation reliability | 4.1–4.5, 9 | Partial: journal and read-only observation; no active A–E runner, creation/rename, submission automation, full capture proof or restart/epoch recovery acceptance |
| D dashboard/cleanup | 10.5–10.7, 11 | Partial dashboard; cleanup API is unavailable and no cleanup action is exposed |
| E handoff | All owned IDs | This report; no checklist acceptance boxes changed |

## Integration dependencies

Agent 1: finalize owned conversation title/identity contract, command/prompt recovery and response retrieval, decision command correlation and blocker detail APIs, lease epoch migration rules, task cursor and round dispatch, trusted repository preflight/locking, closeout, merge approval and exact cleanup authorization/results. Ensure schema resolution from bundled Desktop Server/schemas directory. Registration lost-response recovery and terminal rejection of a pending control need explicit semantics.

Agent 2: supply raw TODO and workflow policy; honor owner/correlation/fencing, return round and artifact evidence; clean up only extension-owned conversations. Desktop never operates extension-owned chats.

Agent 3 remaining: wire a production scheduler with independent planner/A0 contexts, bounded capacity and fresh ownership/state checks before each UI operation; implement exact verified creation/rename, A–E dispatch and durable completion, restart recovery without blind resend, isolated blockers and decisions, repository preflight, reporting, authorized cleanup. Test primitives alone are not production verification. Exact title search is a conservative fallback and still needs Windows live validation.

Agent 4: build on Windows with .NET SDK, test DPAPI/registration and restart, separate workflow identity, draft preservation, uncertain send, stable full response, stale lease and pause semantics, blocker routing, repository preflight, and cleanup authorization and outcome distinction.

## Continuation evidence (2026-11-28)

- Reviewed Agent 1's published API mapping and `orchestrator.py` control handler in the sibling server branch. Desktop now follows the implemented RECOVER transition (`PREPARING_TASK_LIST`, `INITIALIZING_A0`, `REPOSITORY_PREFLIGHT`, `EXECUTING_TASKS`, or `REPOSITORY_CLOSEOUT` → `RECOVERING`) and exposes RESUME from `RECOVERING`; the server rejects resume while prompts are unresolved or either assigned client is stale/revoked.
- `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj` succeeded with 0 warnings and 0 errors on the available Windows .NET SDK.
- No live ChatGPT UI/provider recovery or cleanup was executed. Automatic planning/A0 and production A–E execution remain disconnected from the read-only production observation boundary. Cleanup remains unsupported by the mapped server API. This is not acceptance-tested and is not production-ready.

## Original handoff evidence and limitations

GitHub remote commits and compare were used because local Git access to GitHub failed DNS resolution (git ls-remote exit 128) and dotnet was unavailable. No local worktree was created. Source inspection checks confirmed registration fields, command limit, control version/key, bearer header, read-only queue, no cleanup action, durable control intent before send and no backward transition from SendIntended. These are source checks, not executed C# tests. No build, unit/integration test, live ChatGPT UI run, real repository mutation or conversation deletion was performed. No accepted checklist item is asserted on this evidence. No merge, release or publication was performed.
