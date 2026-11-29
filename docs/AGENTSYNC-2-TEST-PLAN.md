# AgentSync 2 — integration QA plan and interface handoff

Baseline: a6f5e7bd41d01d8ad18e6a8e823b07dfc3550ea0 (main). Agent 4 owns tests/**, scripts/** and this document only. This is a test plan, not a completion certificate. Shared contracts remain unchanged. Acceptance gates are from the implementation checklist, workflow, state model, protocol guide and Draft 2020-12 schema. Phase 13 belongs to Codex after all handoffs.

## Evidence classifications

- CONTRACT: validate the checked-in schema, not the implementation.
- LEGACY: existing component tests; evidence for reusable primitives only.
- INTEGRATION: real production component/API plus disposable stores, no provider UI.
- SIMULATED: production component with injected external observation/failure; assert side-effect counts and durable state, not a mock that merely reproduces the desired algorithm.
- LIVE: actual Chrome/Windows ChatGPT, MCP connection or sandbox repository; requires explicit operator authorization and test account.
- PENDING / BLOCKED: not executed or interface not settled. Never infer pass from schema validation, code inspection, a skipped test or a temporary wizard.

## Phase A — acceptance traceability

All IDs below are planned until a pinned run supplies evidence. Existing files are baseline candidates, not v2 passes. New schema suite: tests/agentsync2/test_protocol_schema.py. Legacy database seed: tests/agentsync2/legacy_fixture.py.

| Scenario | Checklist | Existing baseline candidate / new check | Classification and owner dependency |
|---|---|---|---|
| Envelope and packet registry, malformed/unknown/bounded fields, conditional assignments/outcomes | 1.2–1.4, 2.8, 12.1 | new schema suite; legacy protocol.test.mjs, json-cleanup.test.mjs | CONTRACT; semantic rejection separately Agent 1 |
| Migration and restart, original TODO and prepared list remain distinct | 1.5, 2.1–2.2, 2.6, 3.2, 3.6 | new legacy SQLite seed; database.integration.test.ts for Dexie only | INTEGRATION A1/A2; migrated DB must preserve bytes and references or explicitly quarantine |
| Independent credentials, lease fencing, queue ACK, replay and version conflicts | 1.6–1.7, 2.3–2.5, 6.1, 10.1–10.4 | two extension + two Desktop clients; duplicate same/different key, revoked credential, expired epoch, version race, queue restart | INTEGRATION A1; test both API and MCP |
| Multiple TODOs, desktop capacity/routing, independent planning, invalid and corrected task list | 3.1–3.7, 5.1–5.2 | project-preparation.test.mjs; upload W1/W2, two tasks each, exact original bytes, unique planning chat, reject empty/duplicate/cycle/missing dependency | INTEGRATION A1/A2/A3; LIVE planning skill/plugin |
| A–E lifecycle, durable intent, verified identity, reuse | 4.1–4.8, 5.3, 5.9, 6.3–6.4, 6.8, 6.10 | injected-bridge-send.test.mjs, conversation-tabs.test.mjs, chat-monitor.test.mjs, desktop-composer (temporary fixture only); compare exact prompt and response IDs, one chat per generation, no premature deletion | SIMULATED A2/A3; LIVE each UI |
| Repository preflight and setup locking | 5.4–5.5, 8.1 | github.test.mjs, github-writer.test.mjs; two workflows same repository, deny conflicting setup, failed permissions/protection/build | INTEGRATION A1/A3; simulated remote |
| Bounded active task context, ordinary discussion, structured blockers | 2.9, 5.6–5.8, 7.2–7.3 | protocol.test.mjs; reject mismatched decision, ordinary text does not mutate state, preserve full responses but bounded summary references | INTEGRATION A1/A3 |
| Five explicit slots, four/five workers, dependencies, scope and concurrency | 6.3–6.7, 6.9–6.10, 7.1 | team-lifecycle.test.mjs, database.integration.test.ts; A5 NOT_REQUIRED never gets a prompt, all five assigned case, reject duplicate slot/cycle/overlap/stale plan | INTEGRATION A1/A2; legacy gate currently requires all five accepted |
| Follow-up/review/completion and sequential cursor | 2.5, 7.1–7.7 | database.integration.test.ts; one consolidated round, CONTINUE same chat new round, BLOCKED/TASK_FAILED preserve state, reject claim without checks/finish/evidence, valid completion advances exactly once | INTEGRATION A1/A2/A3 |
| Scoped pause/stop, dashboard and timings | 2.7, 6.2, 10.5–10.9 | timing-settings.test.mjs, execution.test.mjs; W1 pause while W2 proceeds; monitoring continues for existing prompt; stop labels uncertainty; controls require server authorization | SIMULATED A1/A2/A3; LIVE dashboard |
| Closeout and merge policy | 8.1–8.6 | github-writer.test.mjs, github-completion.test.mjs; missing/failed checks, stale approved SHA, conflicts, push/PR/merge lost ACK, no unauthorized merge | SIMULATED A1/A2/A3; LIVE disposable repository only |
| Cleanup exact owner/identity and policy completion | 11.1–11.6 | conversation-tabs.test.mjs, desktop-composer; active prompt/failed closeout denies cleanup, foreign chat untouched, archived != deleted, uncertain remains pending, verified outcomes persisted | INTEGRATION + SIMULATED A1/A2/A3; LIVE controlled chats |
| Verification and release documentation | 12.1–12.9 | commands below, scoped evidence matrix and handoff | All component branches ready first; no release; shared docs suggestions only |

## Phase C — failure injection matrix

Each case uses an isolated workflow, two clients and a second unrelated workflow where relevant. Save pre/post state versions, cursor, event IDs, owner epoch, original correlation IDs, evidence references, operation counts, and unaffected workflow state. Use deterministic fault hooks, fake clock and barriers rather than sleeps wherever possible. A rejected mutation must leave the protected state unchanged; a retry may add audit evidence but not repeat the side effect. Pending until production seams are settled.

| ID | Injection | Required observation / recovery action |
|---|---|---|
| R01 (9.1) | click Send then lose acknowledgment | persist UNCERTAIN, inspect exact last user message/fingerprint in verified chat; matching message means no second Send; mismatch/ambiguity blocks until proven not submitted |
| R02 (9.2) | Stop visible immediately after click, user message delayed; completed reply already present on reconnect | treat as provisional/in progress, monitor; recover correlated reply, no resend; require actual submission evidence |
| R03 (9.3) | Stop persists, page error, interrupted generation, truncated or changing reply, wrong chat | never report complete; reopen/verify correct identity and stable full capture; preserve partial evidence |
| R04 (9.4) | tab closed, reference missing/redirected, duplicate title | reopen exact saved identity, reconcile before replacement, preserve previous generation; no action on ambiguous/unrelated chat |
| R05 (9.5) | pre-existing unsent draft | preserve draft and pause; legacy setup test that clears stale draft is not v2 acceptance |
| R06 (9.6) | kill extension/Desktop/server before/after intent, send, capture, commit and queue ACK | restart from durable journal, reconcile external action and server cursor, no blind retry or dropped commands |
| R07 (9.7) | network disconnect while send/capture/ACK pending | reconnect, compare last submitted and captured messages, re-authenticate, reconcile ownership before dispatch |
| R08 (9.8) | rate limit, expired auth, CAPTCHA, human verification | pause affected scope and request legitimate operator restoration; never bypass; unrelated allowed work continues |
| R09 (9.9) | response arrives after round advances or worker replaced | retain as historical evidence at original IDs, reject stale mutation |
| R10 (9.10) | invalid JSON, ordinary discussion, unanswered blocker, dependency failure, unused worker, incomplete result, timeout, exhausted retry/round limit | no unauthorized dispatch/advance; bounded correction, explicit outcomes, only affected scope blocked; no NOT_REQUIRED chat |
| R11 (9.11) | expired ownership during action, competing claim or conflicting file scopes | reject stale epoch/version, stop dispatch, reconcile before fenced transfer; no split brain |
| R12a (9.12, 8.5) | remote push/PR/merge commits before ACK drops | inspect actual remote ref/head/PR and approval; no duplicate write or unauthorized merge |
| R12b (9.12, 11.5) | deletion succeeds but ACK lost; ambiguous deletion, archive fallback, foreign conversation | verify exact owner and identity; report DELETED/ARCHIVED/PRESENT/FAILED/UNCERTAIN distinctly; retry only after evidence, retain CLEANUP_PENDING where required |

## Phase B — cross-component test contract handoff

**Agent 1:** publish exact HTTP/MCP endpoints, auth method, caller/client binding, command polling/ack schemas, idempotency scope and conflicting-key error, expected version/epoch location, test DB injection, clock/lease controls, migration invocation and legacy preservation/re-pair behavior. Need create/upload, register/revoke/heartbeat, retrieve authorized state, submit task list, grant/fence ownership, prepare/submit/capture prompts, plan/round/finish/accept, pause/resume/stop, closeout/approve/cleanup and raw evidence lookup. Need structured errors and snapshot/event access to assert nonmutation. Explicitly state transaction boundaries and crash recovery. No guessed endpoints or fabricated API tests. Legacy IDs/token hashes must not silently confer v2 authority.

**Agent 2:** expose injectable browser observations/send/close actions and server adapter, durable journal and replay boundary; report fake-clock stable capture behavior, exact conversation verification, draft preservation, retry eligibility and provider-limit classification. Provide dependency and NOT_REQUIRED scheduling seam, side-effect counts and scoped repo operation adapter.

**Agent 3:** expose testable production planning/A0 orchestration port, UI observation and journal seams (not the temporary composer wizard), recovery at each prompt stage, scoped dashboard/control queries, cleanup owner gate and test isolation. Provide Windows target/build requirements and how to drive fake UI observations without a live account.

Supervisor: this branch is the written coordination handoff; other agents must consume it or relay feedback. At initial observation server branch had no changes, API mapping returned 404; extension and Desktop had preliminary interface work. No direct cross-chat delivery or acknowledgment verified. Semantic tests remain pending until mappings and implementations are pinned.

## Phase D — reproducible checks

Run in a clean disposable checkout. Record repository/branch and exact SHA for every component, OS, Python/Node/pnpm/.NET versions, dependency lock hashes, command, UTC time, stdout/stderr, exit code, counts including skip, fixture seed, observed state/evidence IDs, and whether simulated or live. Do not copy user TODO/chat bodies or secrets into reports. Never use the default LocalMcpTest DB or real profile for fault injection.

- Schema only (Python 3, isolated virtual environment): install `jsonschema==4.26.0` then `python -m unittest discover -s tests/agentsync2 -p 'test_protocol_schema.py' -v`. This is a separate explicit suite; existing pnpm test script does not discover it.
- Legacy fixture generator: `python tests/agentsync2/legacy_fixture.py /path/to/new/disposable.sqlite3`. It refuses an existing target. Inspect the seed before running the mapped migration; then migrate twice and compare legacy input, chat, queue and readiness records plus canonical v2 state. Do not treat seed generation as migration verification.
- Extension (Node >=22.13, pinned pnpm lock): `pnpm install --frozen-lockfile`; targeted `node --experimental-transform-types --test tests/protocol.test.mjs tests/team-lifecycle.test.mjs tests/injected-bridge-send.test.mjs tests/chat-monitor.test.mjs tests/conversation-tabs.test.mjs`; `pnpm test:integration`; `pnpm test:parser`; `pnpm typecheck`; `pnpm build`. Codex final may use `pnpm verify` (existing script records evidence, runs broader suites and manifest audit).
- Desktop on Windows with .NET 10 SDK: `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj`; `dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj` in a disposable interactive Windows session. Existing fixture validates UI primitives, not production multi-workflow orchestration.
- Server: use Agent 1's published targeted suite and isolated storage startup command after mapping. Do not run the existing test_repository_run.py against an unapproved remote; it reads a configured external smoke repository and is not an isolated v2 migration test.
- Cross-component: run only once each relevant component branch is ready; use disposable integration checkout created by Codex, not a merge to main. Record versions and API compatibility. If no production adapter or required environment is available, mark BLOCKED.

### Live-only smoke procedure

With dedicated profiles, two disposable TODO/repository pairs and explicit cleanup policy, pair two extensions and a Desktop, submit two workflows, prepare ordered tasks, run A–E in exact registered chats with 4 and 5 workers, pause/restart/reconnect one workflow, check ordinary unrelated chat is untouched, verify bounded A0 summaries and cursor, record remote closeout without merge unless explicitly authorized, and clean up only the named test chats. Record observable IDs, redacted screen evidence and server events. Repeat with interruption after Send and after cleanup, plus provider-limit observation if naturally encountered; do not induce CAPTCHA or bypass access controls. No live result is asserted here.

## Phase E — evidence and status

## Current integrated evidence — 2026-11-28

Codex integrated the four component branches on the separate `agentsync2/integration-qa` branch, based on main `a6f5e7bd41d01d8ad18e6a8e823b07dfc3550ea0`. No changes were merged to `main` or released. Component branch heads verified against origin:

| Component | Branch | Commit |
|---|---|---|
| Server | `agentsync2/server-orchestrator` | `c14ad694152a3e64ac00c3759ec150ef5f519717` |
| Extension | `agentsync2/extension-workers` | `7abf648c1e8d288a391180680d2c92981730965d` |
| Desktop | `agentsync2/desktop-orchestration` | `ac52f317e991894b061ec91a804886c782b96975` |
| QA test authoring | `agentsync2/integration-qa` | `ea615d95112268d9e76dca3ed675ea3cdf50626b` (QA-only commit before Codex integration merges) |

The combined implementation and final verification report are maintained on `agentsync2/integration-qa`; no merge to `main` was made.

The following checks passed on the integrated tree unless otherwise noted:

| Command | Result | Classification |
|---|---|---|
| `python -m unittest discover -s tests/agentsync2 -p test_protocol_schema.py -v` | 9/9 | Contract schema |
| `python -m unittest discover -s tests/agentsync2 -p test_server_foundation.py -v` | 9/9 | Direct production dispatcher with disposable SQLite |
| `python -m unittest discover -s local-mcp-test-plugin/server -p test_orchestrator.py -v` | 10/10 | Server state/migration/blocker continuation/cleanup/cross-round summary |
| `node --experimental-transform-types --test tests/agentsync2/worker-recovery.test.mjs` | 8/8 | Simulated browser/server fault injection |
| `pnpm typecheck` | passed | Extension static check |
| `pnpm test` | 84/84 | Existing extension suite |
| `pnpm build` | passed; large-chunk advisory (>500 kB) | Production extension build |
| `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj` | passed; 0 warnings/errors | Windows Desktop build |
| `dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj` | passed | Desktop UIA fixture and production-runner transitions, including A0 plan, blocker continuation, D/E review and evidence gates |
| `git diff --check` | passed | Integrated source whitespace check |

Agent 1 also passed Python compilation, authenticated HTTP heartbeat, MCP dispatch/rejection, and MCP hidden-by-default/explicit-boundary smoke checks. These were local smoke checks, not a live ChatGPT or full HTTP-to-Chrome end-to-end workflow.

## Current limits and open acceptance gates

- No live Chrome/ChatGPT, provider recovery, real archive, or external repository closeout was executed. The full multi-client, multi-workflow A–E scenario remains unverified.
- Desktop implements planning, active task plans, blocker decisions, D_FOLLOW_UP/FOLLOW_UP_PLAN, and E_FINISH/TASK_COMPLETE after validating worker results and latest finish IDs across rounds. It pauses before dispatch until the trusted local preflight gate runs; task cursor advancement remains behind trusted local `verify-task`. TASK_FAILED is supported from captured review responses. Desktop supports owner-scoped archive. Exact chat-title rename requires the operator.
- Extension worker lifecycle, simulated uncertain-send recovery, worker blocker continuation, and owner/epoch-gated ARCHIVE cleanup are implemented. The production worker journal uses Chrome local storage. The recovery fixture substitutes an in-memory journal. Live provider identity, response capture, archive UI, and real cross-process crash recovery remain unverified. Extension repository closeout remains unsupported.
- Server manual preflight/task verification and closeout authorization remain operator gates. MCP is hidden by default; if enabled, its token is process-bound and not bound to a particular A0 conversation. Cleanup supports authorized ARCHIVE only, with no automatic uncertainty resolution. Selected execution-stage blocker continuations are covered. Independent verification of external evidence remains incomplete.
- Therefore Phases 12–13 and the overall definition of done remain **PARTIAL / NOT COMPLETE**. The component commits are available for review on separate branches and the integration branch; no merge to `main` is authorized by this work.

### Subsequent interface review and targeted additions

Agent 1's mapping is implemented for the supported operations and documents operator gates and unsupported cases. Final review compared it with `orchestrator.py`, Agent 2's `v2-worker-port.ts`/`v2-worker-executor.ts`, and Agent 3's API needs and runner. QA calls `orchestrator.dispatch(path, operation, body, token)` directly for deterministic disposable-store tests; separate HTTP and MCP smoke checks were also reported by Agent 1. `issue_enrollment`, `revoke_client`, preflight/task verification, and cleanup authorization are trusted local operator helpers, not client-authorized routes. Cross-component tests validate the supported subset and do not claim live MCP conversation binding, actual provider UI, or external repository truth.

| New test artifact | Cases authored | Run prerequisite |
|---|---|---|
| tests/agentsync2/test_protocol_schema.py | 9 unittest methods; all 21 registered packet shapes, conditional and bounded payloads, semantically unsafe but schema-valid cases, multi-client/replay shapes | shared schema and jsonschema with date-time format checking |
| tests/agentsync2/legacy_fixture.py | synthetic two-batch DB, chat references, readiness, legacy pairing/registration, inbox/outbox, event and message evidence | disposable nonexisting path; migration assertion in server tests |
| tests/agentsync2/test_server_foundation.py | 9 unittest methods; credential independence/revocation, cross-extension and Desktop authorization, upload replay/conflict, queue ACK/reopen, scoped pause and version rejection, invalid-list transactional rollback/order, invalid actor/shape, evidence fingerprint, additive repeatable migration | Agent 1 foundation ready with compatible dispatcher and checked-in schema; direct integration only |
| tests/agentsync2/worker-recovery.test.mjs | 8 node tests; uncertain send and provisional Stop, incomplete/unstable capture, wrong URL, existing draft, interrupted store and ACK, provider blocked, stale fence, pause/monitor | Agent 2 executor ready; browser and server ports simulated; in-memory journal survives executor recreation only |

Commands on pinned disposable checkouts, not on production profiles:
```sh
python -m unittest discover -s tests/agentsync2 -p 'test_protocol_schema.py' -v
python -m unittest discover -s tests/agentsync2 -p 'test_server_foundation.py' -v
node --experimental-transform-types --test tests/agentsync2/worker-recovery.test.mjs
```
These suites were run after the component branches were committed and integrated. The baseline extension `pnpm test` does not include the three `tests/agentsync2` suites, so run them explicitly. Missing dependencies/production imports must fail visibly rather than be treated as skipped success.

Remaining test gaps: production A0/Desktop workflow with trusted preflight, real provider UI identities, actual closeout/repository mutations, cleanup against controlled real chats, cross-process crash recovery, and HTTP/MCP-to-Chrome end-to-end. The worker test uses simulated browser/server ports and an in-memory journal that survives executor recreation only; it does not prove crash durability or provider behavior. Do not promote these cases to PASS from this branch alone.

Interface concern reviewed: server-reserved IDs, scoped actor identity, owner epochs, lease grants, and observed conversation references are wired through the extension adapter and Desktop API. The code-level checks pass on the integrated branch; real HTTP/MCP conversations and UI actions remain unverified. No shared protocol schemas were modified during component integration.

## Phase audit rerun

On November 28, 2026, the audit used clean integration checkout `5908ba9eeee41072488fe94aadae7f67c05513d9` on Windows with Node 22.17.0, pnpm 11.25.0, Python 3.13.5, jsonschema 4.26.0 and .NET SDK 10.0.404. The server suites used disposable SQLite stores. The four pinned workstream tips were verified as descendants of the documented base and ancestors of the audit head.

| Command | Observed result |
|---|---|
| `pnpm install --frozen-lockfile` | Passed |
| `python -m unittest discover -s tests/agentsync2 -v` | 18/18, including 9 schema and 9 dispatcher tests |
| `python -m unittest discover -s local-mcp-test-plugin/server -p test_orchestrator.py -v` | 10/10 |
| `node --experimental-transform-types --test tests/agentsync2/worker-recovery.test.mjs` | 8/8 simulated cases |
| `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj` | Passed with zero warnings and errors |
| `dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj` | Passed on the fixture |
| `pnpm verify` | **Failed** at the manifest audit. Its 84 standalone, 6 parser and 11 database tests, TypeScript check and production build all passed. |

The built manifest declares mandatory `storage`, `alarms` and `http://127.0.0.1:8765/*` in addition to the permissions allowed by the current audit. That mismatch was resolved in the follow-up below. No live service, chat or external repository operations were exercised in this rerun.

### Manifest audit follow-up

The audit now requires `storage` for settings, credentials and recovery journals, `alarms` for the background heartbeat, and the declared Local MCP host pattern `http://127.0.0.1:8765/*`. The production manifest is unchanged. The audit rejects extra mandatory permissions and host patterns, and still requires ChatGPT and GitHub host access to be optional.

On November 28, 2026, a clean-tree `pnpm verify` run passed on `e818fc6`. The report recorded all six steps as passed, including the generated manifest audit, with `commitEvidence: true`.

### Cleanup policy follow-up

Disposable server tests cover explicit and default retention, explicit archive authorization, rejection of unknown policies, unsupported deletion remaining pending, and refusal to dispatch or reauthorize an old archive command for a retention workflow. Existing cleanup already attempted before the policy guard requires operator reconciliation. Live provider cleanup remains open.

### Desktop task failure follow-up

The Desktop fixture validates failure packet shape, task correlation and evidence references alongside the existing follow-up and completion routes. The disposable server fixture rejects premature and mismatched failure reports and confirms that a valid review failure leaves the cursor and next task unchanged. The operator verification gate for successful task completion remains in place.

### Desktop repository closeout follow-up

The Desktop fixture covers repository scope, full commit IDs, passing observations and rejection of claimed merges. A disposable server fixture captures the scoped A0 response and checks the transition to operator approval without queuing cleanup. The recorded A0 observations require independent repository verification. No live repository or ChatGPT closeout was run.

### Desktop archive follow-up

The Windows Desktop build and composer fixture passed. The fixture checks the exact registered title and latest durable turn, matching operation/conversation/epoch in the one-use server receipt, and rejecting a replay. Live ChatGPT archive, expired-lease recovery and unrelated-chat assertions remain pending.

### R01 smoke baseline

On November 28, 2026, Windows Desktop built with zero warnings and errors and a clean `pnpm verify` passed on `7c2c151`. A fresh loopback dashboard process on a disposable port used a temporary SQLite store. It accepted independent enrollment and HTTP requests from one Desktop-role client and two extension-role clients driven by the smoke harness.

- Two `RETAIN` workflows on different repository identifiers reached `PREPARING_TASK_LIST`. The Desktop role received both dispatchable planning commands.
- Each extension role received HTTP 403 when reading the workflow belonging to the other. A concurrent upload using an already active repository returned HTTP 429. The live test therefore needs two distinct disposable repositories.
- Live execution stopped before opening a planning conversation. The fixed extension port (8765) is occupied by the existing local server and the running Desktop is the packaged build. Neither was changed. Dedicated extension profiles with provider access and disposable live repository targets were not available for this run. The two TODOs and seed repositories were prepared locally. Task ordering, workers, A0 review, and the blocker path remain unverified in live clients.

#### Approved live fixture and isolated builds

The operator approved [AgentSyncTest](https://github.com/tammamalbony/AgentSyncTest) for smoke and demo data. The remote default was verified as `main` at `62ed811ee8969b8e06cb461d7f9ae3a5a2247e4d`. A local two-task TODO uses a read-only README verification followed by an operator choice, with `RETAIN` cleanup and no merge. A detached test worktree built the Desktop and unpacked extension for `http://127.0.0.1:18765`. The generated manifest passed the audit with the isolated host permission, and the isolated HTTP enrollment/upload harness passed on that port using the approved repository identifier for its first workflow. The harness stopped its temporary server. The existing installation on port 8765 was left available.

The next live check requires a dedicated signed-in Chrome profile. A second disposable repository is needed for simultaneous workflows. No provider conversation or repository mutation occurred in this follow-up.

#### First live TODO intake

The operator loaded the isolated extension in Chrome's test profile, registered the staged Desktop app on port 18765, and uploaded the AgentSyncTest TODO from the Chrome side panel. The isolated server showed one registered client of each role with recent heartbeats. The workflow entered `PREPARING_TASK_LIST` with `RETAIN` and `NEVER` merge policy. A `PREPARE_TASK_LIST` command was present and unacknowledged. Provider conversation creation and the planning response were still pending at this checkpoint.

#### First live planning stop point

After **Run next supported command** was clicked, the server still showed `PREPARING_TASK_LIST` at version 1. The planning command was unacknowledged, its owner lease had expired, and the server held neither a prompt record nor a provider conversation reference. Both clients had recent heartbeats. The first live stop point is dispatch of the initial planning command after lease expiry. R01 remains open. Fix or exercise an owner-scoped recovery path for an expired, unused lease before rerunning this case. Keep the existing workflow as evidence.

The Desktop run action can now reclaim an expired, unused planning or A0 initialization for its assigned owner. The same command is fenced to a new epoch and repolled before Desktop can proceed. A recorded prompt or provider reference blocks this shortcut. All 16 orchestrator tests, all 18 schema/dispatcher checks, and the Windows Desktop build passed. The isolated server was updated and restarted with its original test database. The same live workflow is still queued for retry from the updated Desktop build.

#### HTTP recovery rerun

On `c35c143`, a fresh real loopback HTTP server and disposable SQLite store used a two-second lease to reproduce the stall. The extension role could not reclaim the Desktop command. The assigned Desktop reclaimed the same command at epoch 2, and replay returned the same result. The second workflow stayed at epoch 1. Epoch 1 could not prepare a prompt, epoch 2 persisted an `A_INITIALIZE` prompt, and the recorded prompt prevented subsequent reclaim. The harness stopped at durable prompt preparation without opening or submitting to a provider conversation. The queued AgentSyncTest provider run remains open.

#### Live reclaim and blank-chat stop point

The operator ran the existing workflow in the recovery build. The server recorded `UNUSED_INITIALIZATION_RECLAIMED` at version 2 and `PROMPT_PREPARED` at version 3. The planning lease advanced from epoch 1 to 2. The operator observed a newly opened chat, and Desktop reported: “A unique blank ChatGPT view was not verified after New Chat; reconcile manually.” The initialization prompt remains `PREPARED`; the server has no registered conversation, submission, or response. Live reclaim passed. The next R01 blocker is verifying the provider's blank view and safely reconciling the interrupted creation before another attempt.

#### Detailed test blank-chat check

The workflow runner and Desktop Test tab now share the detailed blank-chat and empty-composer check, including its placeholder handling and evidence. The workflow reports the view, composer, workspace, mode and Stop status when paused. With a hidden workspace switcher it still requires an explicitly selected ChatGPT mode and rejects a known Codex workspace. The Detailed test also exposes **Check current empty chat** for read-only diagnosis of the existing view. The Desktop fixture passed. Live confirmation and recovery of the already interrupted creation remain pending.
