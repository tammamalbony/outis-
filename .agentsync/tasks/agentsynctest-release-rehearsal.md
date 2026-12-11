---
repository: tammamalbony/AgentSyncTest
baseBranch: main
reasoningEffort: high
agentsPerTeam: 5
maxConcurrentTeams: 1
executionMode: event-driven
autoMerge: false
---

# Feature 001 — Deliver and verify a release status file

A release manager needs a one-line status file and independent evidence of delivery. Use the Desktop coordinator, the Chrome supervisor and assigned workers. Keep the implementation and all GitHub test activity in tammamalbony/AgentSyncTest. At workflow start, select the paired Chrome installation for the raghid profile and enter raghid as the profile label. Select RETAIN so the operator can inspect the conversations.

## Task 1 — Plan and check the release

Read main's AGENTS.md and verify that .agentsync/smoke-version contains 1. Capture the remote main SHA. Assign this rehearsal a fresh 32-character lowercase hexadecimal run ID. Record the ID, baseline and exact branch agentsync-test/<run-id> in the released task, substituting the actual values. Verify that the branch is unused and that the server permits that exact head for the workflow PR before creating any GitHub resources. If the required head differs, report both branch names to the operator and stop. Record the coordinator review and pass the approved values into task 2.

## Task 2 — Deliver the change

On the exact released branch, starting at the recorded baseline, add only status.txt. Its UTF-8 bytes must be the ASCII text AgentSync pass <run-id> with the actual ID substituted, followed by one LF. Push one ordinary commit, directly parented by the baseline. Use the workflow draft PR targeting main for review. If setup requires an additional seed commit, surface the conflict before making it. Return the PR URL and pushed SHA to the coordinator.

## Task 3 — Independently verify and close

Have a different worker fetch the remote head and inspect its parent, changed paths, file mode and blob bytes. Require exactly one added regular file (100644), the expected bytes and the reported SHA. Verify that main still points to the baseline and the PR is open on the expected head and base. Report any mismatch with observed values. Leave the branch and PR available for review.

## Operator acceptance

Pass only after the dashboard records all three task results in order, the coordinator receives the worker evidence, the independent Git checks pass, and the operator approves closeout. Retain the workflow ID, run ID, baseline and head SHAs, PR URL and final dashboard state. For a blocked run, record the last completed stage and the specific blocker. Leave unexecuted stages marked untested.
