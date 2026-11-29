# AgentSync 2 — remaining work

The [implementation checklist](AGENTSYNC-2-IMPLEMENTATION-CHECKLIST.md) is still open. This file tracks the remaining work in execution order. Baseline: `agentsync2/integration-qa` at `786cf12`. The manifest fix, cleanup policy guard, Desktop task-failure reporting, closeout reporting, and Desktop archive handling already have local evidence. Live acceptance remains pending.

Use the original checklist IDs beside each TODO to find its full acceptance criteria. Add the tested commit, result, and evidence in the [test plan](AGENTSYNC-2-TEST-PLAN.md) as work closes. A TODO with partial evidence stays open. Update the linked checklist boxes as their individual criteria pass.

## 1. Establish a live baseline

- [ ] **R01 · Set up and run the first controlled smoke test.** Use two independently enrolled extension profiles, one Desktop client, a disposable repository, two TODOs, and the `RETAIN` policy. Test planning, task order, worker dependencies and unused slots, A0 review, a blocker, and isolation between workflows. Record the tested commit, observable IDs, and the first failure or stop point. Checklist: 12.4, 12.7, 13.5.
- [ ] **R02 · Verify planning and repository preflight.** Prove dedicated planning and persistent A0 chats across workflows and restarts. Confirm task-preparation skill invocation and the required per-task repository context. Complete preflight coverage and add versioned setup records and repository locking. Checklist: 3.4–3.5, 5.1–5.5, 5.9.
- [ ] **R03 · Verify the live A–E conversation lifecycle.** Prove exact chat identity, versioned instructions, correlated prompt submission and complete durable capture, bounded correction, worker selection and reuse, and coverage of all round outcomes. Confirm independent workers stay within their configured scope. Checklist: 4.1–4.5, 4.7–4.8, 6.3–6.10.
- [ ] **R04 · Complete round review and task evidence.** Verify consolidated round references and bounded summaries, accept the supported structured A0 outcomes, and confirm failed or blocked work affects only the current workflow. Independently verify artifacts, commits and checks before accepting task completion. Checklist: 7.1–7.3, 7.5–7.6.

## 2. Close repository, recovery, and cleanup gaps

- [ ] **R05 · Finish repository integration and closeout.** Verify worker branch and worktree isolation, file ownership, conflict handling, build/test and artifact evidence, remote refs, and PR state. Complete explicit merge authorization and branch protection enforcement. Reconcile uncertain pushes, PRs, and merges against the actual remote before any retry. Confirm incomplete closeout stays open and passing reports wait for approval. Checklist: 8.1–8.6, 9.12, 12.5.
- [ ] **R06 · Verify Send, capture, and draft preservation under interruption.** Exercise ambiguous Send, provisional Stop, partial or unstable replies, wrong navigation, and existing drafts. Prove there is no blind resend, dropped evidence, or false success. Checklist: 2.6, 9.1–9.3, 9.5, 12.3.
- [ ] **R07 · Complete restart and provider recovery.** Restart Desktop, the extension, and the server independently. Test disconnect/reconnect, expired access and provider limits, missing-chat replacement, late response history, blocked dependencies, retry limits, and lease loss. Cover expired cleanup leases and ownership/file-conflict reconciliation. Checklist: 2.5–2.7, 5.9, 9.4, 9.6–9.11, 12.3–12.4.
- [ ] **R08 · Verify retention and archive on controlled chats.** Exercise extension and Desktop owners. Confirm policy, closeout gate, exact identity, idle state, one-use intent, durable outcomes, uncertain archive reconciliation, completion rules, and the absence of changes to an unrelated control chat. Checklist: 11.1–11.6, 12.5, 12.7.
- [ ] **R09 · Complete the deletion policy.** Implement verified deletion authorization and distinct outcomes for deleted, archived, present, and uncertain. Prove identity, ownership, idle state, and safe reconciliation in fixtures. Use explicitly approved disposable chats for live deletion verification. Checklist: 9.12, 11.3–11.6, 12.5.

## 3. Close security, controls, and release acceptance

- [ ] **R10 · Resolve MCP identity and authorization gaps.** Verify conversation binding, independent credentials, heartbeat and ownership fencing, secret exclusion, and workflow-scoped validation of untrusted content. Recheck API/schema/migration/client compatibility and mutation idempotency. Checklist: 2.8, 10.2–10.4, 13.2–13.3.
- [ ] **R11 · Finish concurrency, timing, and client controls.** Validate limits across clients, accounts, repositories, and workflows. Track timing, show assigned chats and blockers in the extension, and complete Desktop status, history, recovery, and operator controls. Verify pause monitors in-flight work and stop preserves uncertain work. Checklist: 6.2, 6.7, 10.1, 10.5–10.9.
- [ ] **R12 · Complete integration evidence and operational docs.** Add cross-component and fault-injection coverage for remaining cases. Update the workflow diagrams, protocol, setup, and migration guidance. Run the final checks and record remaining exceptions. Merge and release require separate authorization. Checklist: 1.8, 12.2–12.5, 12.7–12.8, 13.2–13.3, 13.5.

**Next item:** R01. Start with retention so the baseline can be run without changing any chat lifecycle state during closeout.
