# AgentSync 2 target workflow

This document describes the original intended behavior. It is a specification, not a claim that the workflow is implemented. The newer coordinator-based path on the implementation branch differs in the areas below; see [pending tests and operator handoff](PENDING-TESTS.md) for acceptance status.

## Coordinator-based implementation update

- Desktop owns one persistent planning/coordinator conversation per workflow. Chrome owns the task-specific A0 and assigned A1–A5 workers.
- The coordinator prepares the task list and PR; the server verifies the open PR and releases one task at a time.
- Each A0 report is reviewed in the registered Desktop coordinator chat. The server binds a review to the exact prompt and captured response, rejects overlapping reviews, and waits for delivery of the reply to A0.
- After approved Finish and required worker evidence, the DELETE policy waits for verified removal of task chats. RETAIN and ARCHIVE policies retire role slots without removing conversations and release the next task with the previous summary.
- After the final task, the workflow waits for independent local operator approval. The server rechecks the exact open PR; no automatic merge is performed. RETAIN completes without cleanup, ARCHIVE queues registered conversations for archive, and DELETE queues archive of the persistent coordinator. Required cleanup must be confirmed.
- The newer path is not yet fully verified; prior specifications below describe historical design decisions and should not be used as evidence of current live behavior.

## Component responsibilities

These are the selected target boundaries, confirmed on 2026-11-28. The server is authoritative for shared workflow state; the existing extension database and local journals may support client operation and recovery, but they cannot independently advance or override server workflow state.

- **AgentSync Server / MCP server:** Own durable workflow state, ordered task cursors, client and conversation ownership, command queues, prompt/response records, protocol validation, event history, retries, recovery coordination, repository closeout, and cleanup state. Authenticate multiple extension and Desktop clients independently. Route each operation only to its registered owner.
- **Chrome extension:** Upload TODO files and associated repository/policy context, show workflow progress, and control assigned ChatGPT browser conversations, principally A1–A5 workers. Confirm submissions, capture full responses, and report evidence to the server. It must not operate on conversations assigned to Desktop or another extension.
- **AgentSync Desktop:** Own planning conversations and A0 supervisor control. Prepare ordered task lists from raw TODO input, manage multiple independent A0 workflows within configured capacity, monitor assigned conversations, surface user questions and recovery state, and report observations to the server. It may control workers only when explicitly configured.
- **ChatGPT plugin / MCP tools:** Provide a validated communication interface for planning agents and A0 supervisors to read their authorized workflow/task context and submit plans, blockers, decisions, results, and closeout reports. The plugin does not maintain a second workflow state machine.
- **Existing extension workflow code:** Reuse compatible task parsing, plan validation, dependency scheduling, conversation monitoring, and history behavior. Adapt it to the server-owned contract; do not introduce a competing source of truth.
- **Release directories:** Treat source as the implementation target. Update packaged release copies only as part of an explicitly verified packaging/release step.

## Confirmed workflow defaults

- Each TODO file creates an independent workflow with one persistent A0 supervisor, one dedicated planning conversation, and up to five persistent workers initialized only when assigned.
- Tasks run sequentially within one workflow. Independent workflows may run concurrently within configured limits; independent workers may run in parallel when dependencies and repository isolation permit.
- The Chrome extension controls worker conversations by default; Desktop controls planning and A0 conversations.
- Repository closeout is A0-controlled. Merge requires explicit authorization and repository rules to permit it.
- Production conversation cleanup follows verified repository closeout and durable report storage. Deletion must target only registered conversations; archiving is reported separately.

## Desktop chat creation and naming

```mermaid
sequenceDiagram
    participant E as Chrome extension
    participant S as AgentSync Server
    participant D as AgentSync Desktop
    participant C as ChatGPT Windows app
    E->>S: Upload task files and agent chat names
    S-->>E: Acknowledge batch and chat registrations
    S->>D: Create chat command with agent ID and exact name
    D->>C: Create a new chat and send the initialization prompt
    D->>C: Verify the registered chat name and capture a stable reference if available
    C-->>D: Initialization acknowledgment
    D->>S: Report chat name, reference, and acknowledgment
    S->>D: Send later prompts for the same registered chat
    D->>C: Reopen and verify that chat before sending
```

1. At upload, the extension sends the requested chat name for every agent that may run in the Windows app, including workers whose assignments are still pending. Each registration carries the project, batch, agent ID, requested name, and intended client. A worker name can be registered before any chat is created.
2. The server persists the names and sends the exact registered name to Desktop when an assigned agent needs a chat. Desktop creates a new chat in the ChatGPT Windows app and establishes and verifies the expected title. If the title cannot be set or verified, Desktop reports the mismatch and pauses dispatch for that agent.
3. Desktop uses the name received from the extension to find and track the chat. Store a stable conversation reference when the Windows app exposes one. Verify the reference or the unique exact name before later prompts. A missing or ambiguous match needs resolution before sending.
4. The server records the owning client and creation outcome for each agent. A retry must reconcile an uncertain creation or send against the registry and chat before creating another chat or resending. The extension leaves Windows chat creation to Desktop.
5. Reuse registered chats through later tasks in the batch. Keep them until repository closeout and delete only the registered chats assigned for cleanup.

## Prompt lifecycle

| Stage | Behavior |
|---|---|
| A · Initialize | Create the chat on its assigned client. Send the registered name, agent ID, and an instruction to wait. Save the Chrome URL or verified Desktop chat identity and wait for acknowledgment. |
| B · Instructions | Reopen the same chat, send the prepared identity and role instructions, and wait for acknowledgment. |
| C · Work | Reopen the same chat, send the prepared task prompt, and save the completed reply against the task and prompt ID. |
| D · Follow-up | Send the prepared follow-up in the same chat and wait for that round's reply. |
| E · Finish | Ask the agent to confirm its work is complete and record the explicit confirmation. Retain the chat until batch cleanup. |

## Task flow

1. **Steps 0–1:** Import multiple files and their chat names. The server validates and acknowledges the batch, then releases one task at a time within that batch.
2. **Steps 2–3:** Initialize A0 if needed. Ask A0 to check the repository and initialize it if required. Wait for confirmation before sending the current task.
3. **Steps 4–7:** Let A0 ask blocking questions with choices and a recommended answer. Forward the user's reply to the same chat. Ordinary replies leave workflow state unchanged. Clean and validate A0's structured plan for the current task, including dependencies, agent assignments, and the prepared prompts. Report validation errors and wait for a corrected packet.
4. **Steps 8–11:** Set up only assigned workers who need initialization and instructions. Record `No work` for unassigned agents. Dispatch work when dependencies are met and wait only for agents assigned to the current round.
5. **Steps 12–15:** Save the A0–A5 replies and submit one combined round result to the server. The server keeps the full replies and returns a compact summary for the current task. A0 can request follow-up, raise a blocker, or explicitly confirm completion. Repeat the round as needed and release the next task only after completion and the required finish confirmations.
6. **Steps 16–17:** After all tasks finish, record A0's actual commit, sync, and merge outcomes. Once repository closeout succeeds, have each owning client delete its registered batch chats and report each outcome. Keep unresolved deletions visible until confirmed.

Record each command, acknowledgment, reply, and failure against its batch, task, agent, and client so a restart can resume at the correct stage.

## Identifier and state contract

See [AGENTSYNC-2-STATE-MODEL.md](AGENTSYNC-2-STATE-MODEL.md) for the selected identifiers, ownership rules, entity state machines, event families, and transition invariants. That document is the design contract; the current source implementation remains separately assessed in [the Phase 0 gap report](AGENTSYNC-2-PHASE-0-GAP-REPORT.md).

## Message protocol schemas

See [AGENTSYNC-2-PROTOCOL-SCHEMAS.md](AGENTSYNC-2-PROTOCOL-SCHEMAS.md) and the machine-readable [v2 message JSON Schema](../schemas/agentsync-v2-message.schema.json) for the envelope, message registry, compatibility adapters, and semantic validation rules.
