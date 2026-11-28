# AgentSync 2 target workflow

This document describes the intended behavior. It is a specification, not a claim that the workflow is implemented.

## Component responsibilities

- **Chrome extension:** Select multiple task files, preserve file and task order, assign chat names, and send the batch and its chat names to the server. Execute prompts only for chats assigned to that Chrome profile.
- **AgentSync Server:** Own the task queue, chat registry, prompt stages, and response history. Pair multiple Chrome profiles independently, with separate credentials, heartbeats, command queues, and reply routing.
- **AgentSync Desktop:** Create chats assigned to the ChatGPT Windows app, find and track them by the names received from the server, send prompts, and report replies. Show batches, agents, connections, blockers, and cleanup outcomes.
- **ChatGPT plugin / MCP:** Give A0 tools to read the current task and compact summary, submit structured plans and blockers, and report task and repository outcomes.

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
