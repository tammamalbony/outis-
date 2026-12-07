# AgentSync 2 — pending tests and acceptance handoff

**Status: local automated checks run; live acceptance remains pending.** This file is the operator's checklist; keep it until the evidence is recorded. Do not run destructive cases against production chats or repositories.

## 1. Local automated checks

Run these commands from the checkout being tested. Record its exact HEAD, environment, exit codes and logs below.

```powershell
git rev-parse HEAD
python -m pip install -r local-mcp-test-plugin/server/requirements-v2.txt
python -m py_compile local-mcp-test-plugin/server/orchestrator.py local-mcp-test-plugin/server/test_orchestrator.py
python -m unittest discover -s local-mcp-test-plugin/server -p test_orchestrator.py -v
python -m unittest discover -s tests/agentsync2 -p test_protocol_schema.py -v
python -m unittest discover -s tests/agentsync2 -p test_server_foundation.py -v
python -m unittest discover -s tests/agentsync2 -p test_http_transport.py -v
node --experimental-transform-types --test tests/agentsync2/worker-recovery.test.mjs
pnpm install --frozen-lockfile
pnpm test
pnpm test:parser
pnpm test:integration
pnpm typecheck
pnpm build
dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj
dotnet run --project tests/desktop-composer/DesktopComposer.Check.csproj
git diff --check
```

- [ ] Correlated coordinator review rejects an old response, rejects premature ACK, and supports multiple sequential reviews in one task.
- [ ] RETAIN: two dependent tasks advance with new Chrome A0 identities, old conversations and raw responses retained, no cleanup commands.
- [ ] ARCHIVE_AFTER_CLOSEOUT: no task-level deletion or archive; final verified closeout queues archive only for exact owned registered chats.
- [ ] DELETE_AFTER_CLOSEOUT: verify task-specific cleanup before advancing; archive coordinator only after final approval.
- [ ] Final approval rejects wrong task/version/confirmation, unresolved evidence, and a mismatched or unavailable PR. No automatic merge.
- [ ] No stale/duplicate prompt or reply causes a second external action.

## 2. Controlled live acceptance (R01–R12)

Use a disposable SQLite database, dedicated Chrome profiles, one Desktop client, disposable GitHub repositories, and test chats only. Begin with RETAIN. Use DELETE only after explicitly authorizing deletion of the disposable task chats. Keep an unrelated control chat open. Record all tested IDs and screenshots without tokens or secrets.

| ID | Pending check | Expected evidence |
|---|---|---|
| R01 | Two TODOs, two profiles, one Desktop | Separate workflow/owner IDs; independent progress; no cross-chat access |
| R02 | Coordinator planning, skill use and repository preflight | Ordered tasks, exact chat identity, matching open PR, task dependencies |
| R03 | Live A–E stages | One verified chat per active role, exact prompt/response IDs, no blind resend |
| R04 | A0 review, multiple follow-ups, user blocker | Correct report-to-prompt binding; required worker evidence and finish ACKs |
| R05 | Repository checks, PR state, commit, branch/worktree isolation | Independently inspected artifacts and checks; no unauthorized merge |
| R06 | Interrupted Send, Stop state, incomplete capture, existing draft | Reconciliation evidence; no duplicate message or overwritten draft |
| R07 | Restart each process, disconnect, lease expiry, missing chat | Durable state, correct owner/epoch, safe recovery or explicit blocker |
| R08 | Retain and final archive | No unintended delete; exact owner/identity and archive evidence |
| R09 | Approved disposable chat deletion | One-use intent and verified result; uncertain deletion blocks next task |
| R10 | Auth, MCP identity, replay, cross-client isolation | Rejected unauthorized or stale operations; no secret disclosure |
| R11 | Pause/resume, capacity and Dashboard | No new dispatch when paused; in-flight monitoring; correct task and agent state |
| R12 | Full live workflow, build, docs and acceptance | Exact commit, reproducible logs, explicit remaining gaps |

## 3. Final coordinator closeout gate

For a coordinator-based workflow the last task now reaches WAITING_FOR_APPROVAL before final archive or completion. Independently inspect the repository, current PR and all task evidence first. The server rechecks the exact open PR; it does not independently run the tests or prove the artifacts correct, and does not merge.

Use the actual disposable database path, final task ID, workflow ID and current workflow version:

```powershell
python local-mcp-test-plugin/server/orchestrator.py --db "<DB>" approve-coordinator-closeout "<WORKFLOW_ID>" "<FINAL_TASK_ID>" <VERSION> --confirmation "I independently verified the repository and task evidence"
```

Do not enter the confirmation unless the independent inspection was actually performed. The legacy operator closeout command is separate. This newer gate is CLI-only until a trusted Desktop approval control is implemented. The Desktop tracking details display the final task ID, current workflow version, and cleanup policy when approval is pending.

## 4. Record results

At `a71fa62`, Desktop source and composer fixtures include the coordinator rename acknowledgment change. The recorded one-click readiness result below used Desktop build `987a56d`. Live coordinator initialization with the rename change and the full R01-R12 run remain unverified.

| Date | Tested commit | Check ID | PASS / FAIL / BLOCKED | Command / evidence / first failure |
|---|---|---|---|---|
| 2026-11-29 | `4fcd1e22ae065c0a52300afa5b65bef67fc93789` plus coordinator reply guard | Server, protocol, worker recovery | PASS | Python 3.13.5: orchestrator (21 tests), protocol and foundation (18 tests); Node 22.17.0: worker recovery (8 tests). Fixture-based, not live acceptance. |
| 2026-11-29 | `4fcd1e22ae065c0a52300afa5b65bef67fc93789` | Extension | PASS | Frozen pnpm install, `pnpm test` (84), parser (6), database integration (11), typecheck and build. Build warns of a chunk over 500 kB. |
| 2026-11-29 | `4fcd1e22ae065c0a52300afa5b65bef67fc93789` | Desktop | PASS | .NET SDK 10.0.404: Desktop build and desktop-composer fixtures. |
| 2026-11-29 | `90a0f1ccee5b70e04dfc5774beb216a7573b73cd` plus HTTP test | HTTP transport | PASS | Real local dashboard subprocess and disposable SQLite: authentication, two-client isolation, idempotent upload and restart persistence. Synthetic clients; no provider UI or MCP identity. |
| 2026-11-29 | Desktop/server `d85e4c9940e999984b8a4b3fd54f10914a516c60`; installed Chrome extension revision unverified | Live setup | BLOCKED | Isolated server and Desktop started with an empty database; the existing Chrome installation paired, but its v2 panel rejected the new server client identity and requested reconciliation. No TODO submitted or live workflow executed. Existing extension state must be preserved or explicitly reconciled. |
| 2026-11-29 | Desktop/server `d85e4c9940e999984b8a4b3fd54f10914a516c60`; extension built from `22148de` | Live coordinator initialization | FAIL | A fresh extension installation paired and uploaded the disposable AgentSyncTest TODO with RETAIN and NEVER merge. Workflow `e6933abd-04e5-4475-b121-896e8ec315af` reached planning; Desktop targeted the visible Codex workspace, then stopped because draft readback was 47 characters rather than 713. UI reported no send. Global dispatch was paused; inspect and reconcile the resulting draft and conversation before any retry. No task list or end-to-end result was verified. |
| 2026-11-29 | `506e74915d7ddf522f8fe5c43a9e45e0dc70ff24` plus multiline input guard | Desktop guard | PASS | Desktop build and composer fixture checks passed. The keyboard fallback now refuses multiline draft insertion; this mitigates uncertain newline behavior but does not diagnose or resolve the live readback failure. The interrupted workflow remains paused. |
| 2026-11-29 | `2d1e6c545f9e3fcde92e91c4901359eaf1fbbd3b` plus multiline paste change | Desktop multiline fixture | PASS | Built Desktop and verified full multiline paste, readback and clear in the Windows fixture. Updated Desktop launched with the isolated database; global dispatch remains paused. The original interrupted provider draft and live coordinator initialization still require reconciliation and retest. |
| 2026-11-29 | Desktop build `987a56dcfecf9a06613e62e4a782677904ec8af1`; extension built from `22148de` | Desktop one-click readiness | PASS | UI report: server identity/nonce, bundled MCP isolated fixture, Desktop window detection, extension pairing, queued diagnostic and matching extension acknowledgement all passed in one run. This is a connection/readiness check, not the 11-step ChatGPT walkthrough or end-to-end workflow; one older extension registration was offline and the active test installation acknowledged the probe. |
| 2026-11-29 | — | R01–R12 | NOT RUN | Controlled live acceptance and destructive cleanup are still pending. |

**Known implementation gaps still open:** complete automatic repository closeout and merge authorization, trusted Desktop final approval UI, independently verified task artifacts and checks, MCP conversation-bound identity, full provider and crash recovery, and end-to-end acceptance. Existing in-flight reviews from before the correlation change can require manual reconciliation. The historical workflow docs and older acceptance checklist need reconciliation with the coordinator architecture. Do not mark the full checklist complete merely because this branch is pushed.

References: [remaining work](AGENTSYNC-2-REMAINING-WORK.md), [implementation checklist](AGENTSYNC-2-IMPLEMENTATION-CHECKLIST.md), [test plan](AGENTSYNC-2-TEST-PLAN.md).
