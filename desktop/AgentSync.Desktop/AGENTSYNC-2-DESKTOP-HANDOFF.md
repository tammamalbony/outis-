# AgentSync 2 — Agent 3 Desktop handoff

Status: **partial implementation; component checks pass, but live end-to-end acceptance is pending. Do not treat as production-ready.**

Base: `a6f5e7bd41d01d8ad18e6a8e823b07dfc3550ea0`; branch: `agentsync2/desktop-orchestration`. Only Desktop-owned files were changed. The API requirements were published early in AGENTSYNC-2-API-NEEDS.md (65694af); no direct inter-agent delivery receipt is available. The transport and preparation protocol were aligned with Agent 1's server implementation inspected at 98150f862c59052236520c8a3d071ae38a3b6ed2, not an integrated build.

## Implemented source slices

- WorkflowV2Client.cs: per-origin installation registration and DPAPI credential storage, authenticated loopback v2 calls, heartbeat, workflow listing/status, command metadata, version-checked controls and durable exact-request control retry. Legacy bridge remains separate.
- WorkflowDashboard.cs / MainWindow.xaml.cs: multi-workflow dashboard with registration, status, queue metadata, pause/resume/stop/recover, pending-control reconciliation, a deliberate **Run next supported command** action, and a separate user-triggered **Plan active task (A0)** action gated by server state `EXECUTING_TASKS`. RECOVER follows server-supported state gates; uncertain prompts must be reconciled before resuming. Status is explicitly stale on refresh failure.
- DesktopPromptJournal.cs: encrypted per-command/per-prompt checkpoints, ownership/epoch correlation, A–E stage labels, exact prompt identity and fingerprint, durable send intent and response observation reconciliation. No automatic repeat of uncertain send.
- ProductionConversation.cs / DesktopChatAdapter.cs / DesktopChatService.cs: separate production observation boundary, unique exact-title search, prior/current turn verification, draft preservation, empty-view observation. Legacy search default unchanged.
- WorkflowPlanning.cs: v2 planning prompt builder and strict task-list/blocker JSON parsing, dependency and scope checks; no invocation of a verified production planning conversation yet.
- WorkflowV2Protocol.cs: typed owned conversation correlation, server-reserved message IDs, encrypted idempotency receipts, lease calls, evidence and prompt records, submission intent/status, verified identity fallback, raw response persistence before AGENT_RESPONSE, initialization/instruction ACKs and validated planning packet handoff. This adapter is not connected to an active UI execution loop.
- AgentSync.Desktop.csproj: conditional orchestrator.py and shared schema content in Desktop build output. Server must resolve the packaged schema path.

## Checklist / phases

| Assignment | Checklist | Status |
|---|---|---|
| A Desktop inventory/API handoff | 3.3–3.5, 4.1–4.5, 5, 10.5–10.7, Desktop parts of 9/11 | Inventory and written requirements delivered; direct receipt unverified |
| B planning/A0 | 3.3–3.5, 5 | Guided runner covers planning/A0 setup, initial A0 C_WORK plans, first-round D_FOLLOW_UP/FOLLOW_UP_PLAN, and first-round E_FINISH/FINISH_ACK/TASK_COMPLETE after exact evidence gates. Task-wide completion after round 1 is fail-closed pending server history summary |
| C conversation reliability | 4.1–4.5, 9 | The prompt journal models A–E; Desktop drives planning and A0 conversations with guarded draft/send/capture checks. Extension retains worker execution. Deterministic title must be set manually after initial response. Restarted uncertain sends are never repeated; live recovery/epoch acceptance remains pending |
| D dashboard/cleanup | 10.5–10.7, 11 | Partial dashboard with blocker option dialog and recovery control. Cleanup API is unavailable and no cleanup action is exposed |
| E handoff | All owned IDs | This report; no checklist acceptance boxes changed |

## Integration dependencies

Agent 1: finalize owned conversation title/identity contract, command/prompt recovery and response retrieval, decision command correlation and blocker detail APIs, lease epoch migration rules, task cursor and round dispatch, trusted repository preflight/locking, closeout, merge approval and exact cleanup authorization/results. Ensure schema resolution from bundled Desktop Server/schemas directory. Registration lost-response recovery and terminal rejection of a pending control need explicit semantics.

Agent 2: supply raw TODO and workflow policy; honor owner/correlation/fencing, return round and artifact evidence; clean up only extension-owned conversations. Desktop never operates extension-owned chats.

Agent 3 remaining: wire a production scheduler with independent planner/A0 contexts, bounded capacity and fresh ownership/state checks before each UI operation; implement exact verified creation/rename, A–E dispatch and durable completion, restart recovery without blind resend, isolated blockers and decisions, repository preflight, reporting, authorized cleanup. Test primitives alone are not production verification. Exact title search is a conservative fallback and still needs Windows live validation.

Agent 4: build on Windows with .NET SDK, test DPAPI/registration and restart, separate workflow identity, draft preservation, uncertain send, stable full response, stale lease and pause semantics, blocker routing, repository preflight, and cleanup authorization and outcome distinction.

## Continuation evidence (2026-11-28)

- Reviewed Agent 1's published API mapping and `orchestrator.py` control handler in the sibling server branch. Desktop now follows the implemented RECOVER transition (`PREPARING_TASK_LIST`, `INITIALIZING_A0`, `REPOSITORY_PREFLIGHT`, `EXECUTING_TASKS`, or `REPOSITORY_CLOSEOUT` → `RECOVERING`) and exposes RESUME from `RECOVERING`; the server rejects resume while prompts are unresolved or either assigned client is stale/revoked.
- Added `ProductionConversationRunner.cs`, a separate production command path that consumes `PREPARE_TASK_LIST`, `PLANNING_DECISION`, and `INITIALIZE_A0`. It derives deterministic workflow/agent titles, journals server prompts and local send phases, uses guarded UIA draft/send primitives, checks unique exact-title identity and stable responses, handles planning JSON and blocker choice, and leaves unsupported/uncertain work paused. It can continue from server-confirmed submitted prompts without resending. The current runner executes A/B/C stages only; D/E rounds and worker chats are not Desktop-owned.
- Planning can reach the server's task-list or blocker transition. A0 completes A/B initialization and then pauses: Desktop cannot independently verify repository state, and the mapped contract requires a trusted preflight verifier before task dispatch. Worker assignments remain extension-owned; Desktop orchestrates A0 review and submits repository closeout reports for trusted operator verification.
- After the server has transitioned to `EXECUTING_TASKS` through the trusted local `verify-preflight` gate, Desktop reads `active_task` and `summary`, prompts A0 for a structured EXECUTION_PLAN, validates all five worker slots, safe/disjoint file scopes, isolated branches and acyclic dependencies, reserves a server round ID, and submits the plan. A0 execution BLOCKER packets and exact one-use `EXECUTION_DECISION` continuations are supported with blocker, task, conversation and epoch correlation.
- The ChatGPT provider exposes no verified rename action in this branch. After the initial identity response, the runner waits for an operator to rename the active chat to its deterministic exact title, then verifies that title by unique search. No cleanup operation is present in the current API.
- `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj --no-restore` succeeded with 0 warnings and 0 errors. `dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj --no-restore` passed, including focused production-runner state-transition checks and the existing UIA composer fixture.
- A0 round review supports D_FOLLOW_UP/FOLLOW_UP_PLAN and E_FINISH/FINISH_ACK/TASK_COMPLETE. The server summary now exposes each worker slot's latest task execution, result and finish message IDs, and captured source response refs across rounds. Desktop verifies the referenced messages and durable prompt/response/evidence records before using the exact latest finish-ID set. The server still pauses at WAITING_FOR_APPROVAL; only the trusted local `verify-task` operation advances the task cursor. The runner also reports TASK_FAILED from a captured D_FOLLOW_UP or E_FINISH review. The server records the failure without releasing the next task.
- No live ChatGPT UI/provider recovery or cleanup was executed. This remains unverified for acceptance and is not production-ready.

## Execution blocker continuation update (2026-11-28)

- Desktop now accepts only a dispatchable `EXECUTION_DECISION` with `scope:EXECUTION`, `continuationStage:C_WORK`, a listed selected option, and exact A0/task/conversation/epoch correlation with no round or execution IDs. It also verifies the workflow is still executing that task, the A0 lease is live, and the captured original A0 C_WORK prompt/response remains available.
- The decision is presented through the existing operator blocker dialog and submitted as the server's `USER_DECISION`. The subsequent one-use continuation prompt, captured response, BLOCKER, or validated EXECUTION_PLAN all carry the exact `blockerMessageId`; the decision is explicitly treated as planning input, never permission for repository operations.
- Focused tests now cover dispatch authorization, blocker option binding, task correlation and the C_WORK-only boundary. Build and composer checks pass (see final integration report for the exact run).
- The preceding blocker-continuation checkpoint predates the A0 round-review slice below.

## A0 round review update (2026-11-28)

- Added a separate user-triggered **Review round (A0)** dashboard action. The runner requires `EXECUTING_TASKS`, the exact active task, server summary `round.state == REVIEW`, a live A0 owner/epoch, and an untruncated round summary.
- Before interacting with A0, Desktop fetches each participating worker's exact server `WORKER_RESULT` and `FINISH_ACK` message, verifies task/round/execution/agent/conversation/epoch and prompt correlation, and reads the linked captured response and evidence records. `WORK_COMPLETE` without a finish ID pauses. A0 uses E_FINISH only when each current-round worker is NOT_REQUIRED or WORK_COMPLETE with `scopeComplete:true`; otherwise it may produce a bounded D_FOLLOW_UP plan using a server-reserved next round. The server enforces its round limit and prior-finish gates.
- A0 task completion is locally validated for exact task criteria, all passed, unique existing evidence references, captured E_FINISH response, and the exact participating worker plus A0 finish IDs. The server moves the workflow to WAITING_FOR_APPROVAL; Desktop never runs `verify-task` or advances the task cursor.
- **Repository closeout:** Once all tasks pass operator verification, select **Collect repository closeout (A0)**. Desktop uses the exact owned A0 conversation, captures read-only repository observations and submits an evidence-linked report. A passing report enters `WAITING_FOR_APPROVAL`. Review its durable records against the repository before using the local `authorize-cleanup` command. An incomplete response remains recorded and can be replaced with a new review on the next click.
- **Desktop archive:** After an operator approves archive-policy closeout, select **Run next supported command** for the workflow. A live owner lease, unique registered title, exact latest captured turn, idle state and empty composer are required. Desktop records server intent before invoking Archive once. A provider archive notice confirms the result. An interrupted or uncertain attempt requires local operator reconciliation.
- **Current limitations:** exact chat-title renaming remains an operator action; Desktop pauses at repository preflight until a trusted verifier is run; live Desktop archive behavior and deletion remain open. No live provider, real repository truth, or cleanup result is claimed.
- Focused parser/transition checks cover E-vs-D selection, missing worker finish IDs, task-wide completion history requirement, follow-up task/round identity, exact acceptance criteria, and evidence references. Build and composer-test results are recorded in the branch handoff/commit report.

## Original handoff evidence and limitations

GitHub remote commits and compare were used because local Git access to GitHub failed DNS resolution (git ls-remote exit 128) and dotnet was unavailable. No local worktree was created. Source inspection checks confirmed registration fields, command limit, control version/key, bearer header, read-only queue, no cleanup action, durable control intent before send and no backward transition from SendIntended. These are source checks, not executed C# tests. No build, unit/integration test, live ChatGPT UI run, real repository mutation or conversation deletion was performed. No accepted checklist item is asserted on this evidence. No merge, release or publication was performed.
