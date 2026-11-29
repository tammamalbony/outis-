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
- Extension (Node >=22.13, pinned pnpm lock): `pnpm install --frozen-lockfile`; targeted `node --experimental-strip-types --test tests/protocol.test.mjs tests/team-lifecycle.test.mjs tests/injected-bridge-send.test.mjs tests/chat-monitor.test.mjs tests/conversation-tabs.test.mjs`; `pnpm test:integration`; `pnpm test:parser`; `pnpm typecheck`; `pnpm build`. Codex final may use `pnpm verify` (existing script records evidence, runs broader suites and manifest audit).
- Desktop on Windows with .NET 10 SDK: `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj`; `dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj` in a disposable interactive Windows session. Existing fixture validates UI primitives, not production multi-workflow orchestration.
- Server: use Agent 1's published targeted suite and isolated storage startup command after mapping. Do not run the existing test_repository_run.py against an unapproved remote; it reads a configured external smoke repository and is not an isolated v2 migration test.
- Cross-component: run only once each relevant component branch is ready; use disposable integration checkout created by Codex, not a merge to main. Record versions and API compatibility. If no production adapter or required environment is available, mark BLOCKED.

### Live-only smoke procedure

With dedicated profiles, disposable TODO/repo and explicit cleanup policy, pair two extensions and a Desktop, submit two workflows, prepare ordered tasks, run A–E in exact registered chats with 4 and 5 workers, pause/restart/reconnect one workflow, check ordinary unrelated chat is untouched, verify bounded A0 summaries and cursor, record remote closeout without merge unless explicitly authorized, and clean up only the named test chats. Record observable IDs, redacted screen evidence and server events. Repeat with interruption after Send and after cleanup, plus provider-limit observation if naturally encountered; do not induce CAPTCHA or bypass access controls. No live result is asserted here.

## Phase E — evidence and status

At branch creation, main SHA above verified through GitHub connector. Direct git ls-remote failed DNS in execution environment. Remote branch writes through GitHub API are used in lieu of local worktree/push. No component suite, live check, migration or integration pass established. See final Agent 4 handoff for exact commits and any independently executed fixture/schema checks. Checklist 12.1–12.9 remains open; partial artifacts do not satisfy gates. Shared documentation update suggestions: clarify canonical raw vs prepared intake and replace first-task-only/single-pair statements after A1; reconcile old workflow diagram with planning step, production lifecycle vs temporary test, NOT_REQUIRED and cleanup policy after A2/A3. Codex owns 13.1–13.7; no merge/release authorized.

### Subsequent interface review and targeted additions

Agent 1 published docs/AGENTSYNC-2-MCP-API-MAPPING.md after initial inventory. Read the mapping and orchestrator.py; Agent 2's v2-worker-port.ts and v2-worker-executor.ts; Agent 3's AGENTSYNC-2-API-NEEDS.md. The mapping is explicitly proposed and implementation availability is incremental. Direct calls against orchestrator.dispatch(path, operation, body, token) use actual production dispatcher, not HTTP; issue_enrollment and revoke_client are local operator-only helpers. Current mapped foundation allows register/heartbeat/upload/workflows/status/commands/ack/reserve/record/message/control with constrained supported operations. Tests intentionally do not claim full production coverage of lease transfer, active-task cursor progression, MCP authenticated binding, round/finish/closeout/cleanup, or summary.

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
node --experimental-strip-types --test tests/agentsync2/worker-recovery.test.mjs
```
Run server and worker tests only after their respective handoff. No integration-ready branch or test runner execution was established in Agent 4's connector-only session. Direct Git clone/fetch is blocked by DNS. Explicitly run these new suites; baseline package.json does not include them. Missing dependencies/production imports must fail visibly rather than be treated as skipped success.

Additional test seam requests: Agent 1 must confirm structured error code stability, lease expiry controls, bounded summary/evidence read and full state machine gates; Agent 2 must confirm executor observation fixture semantics, durable storage rather than in-memory journal, stage-A binding/creation interruption and exact command fence before any side effect; Agent 3 must provide injectable production planning/A0 browser/UIA and journal seams. The current worker test fake simulates calls/observations, not actual persistence of raw evidence on the server. Cross-process crash, real transport failures, late response/cursor, repository closeout, Desktop, cleanup, and full end-to-end remain PENDING. Do not promote these cases to PASS from this branch alone.

Known contract integration concern: Agent 1 mapping reserves IDs and requires scoped actor identity and server-owned transitions; Agent 2's worker port and Agent 3's Desktop API needs require command-level grants including owner epoch and observed conversation reference. These must be reconciled on the component branches before end-to-end runs. No shared contract files modified.
