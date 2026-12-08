# AgentSync Desktop MCP

The **Server** sidebar has Overview, Connections, and Reports tabs. **Live status** shows **Open ChatGPT** when it detects no ChatGPT Desktop window.

1. If the local server is offline, choose **Start server** in **Live status**. The same control is under **Server → Overview**. Python 3 and the Windows Python launcher (`py`) are required. The default endpoint is `http://127.0.0.1:8765`, which is also the address expected by the AgentSync Chrome extension.
2. In **Connections**, select **New code** and **Copy code**. In the AgentSync extension, open **Local MCP bridge**, paste the code, and pair.
3. Select **Scan Chrome profiles** to list Chrome profiles with AgentSync installed. Generate a new single-use code for each installation. **Extension connections** shows every paired installation and its latest contact.
4. Select **Run connection test**. Keep the extension panel open until the result appears in **Reports**.
5. Use **Copy report** to share the timestamped steps. **Overview** shows the most recent diagram and whether an MCP process heartbeat was observed.
6. Use **Stop server** to stop the verified local AgentSync HTTP server. Refresh status first if it was started from another window.

The HTTP service and MCP stdio process share the existing AgentSync local store. To attach a Codex MCP client, configure a local stdio server with the ID `agentsync-desktop`, command `py`, and arguments `-3` and the absolute path to `Server/server.py` in the app folder. The MCP client starts its own stdio process. A reachable local HTTP service can support extension checks before the MCP client is attached.

In the browser extension, **Local MCP bridge → Run connection test** checks the server identity, the desktop and MCP heartbeats, and the extension pairing. Leave AgentSync Desktop running to make its heartbeat available.

## ChatGPT Desktop detailed test

Open **ChatGPT test → Detailed test** and start a run. AgentSync creates a temporary chat and requires a detected new conversation with an empty composer before posting. It generates one unique title and reply code per run.

- **Detected:** Windows exposes the active chat, composer, Send and Stop controls, title, and conversation messages. Missing or ambiguous observations stay pending.
- **Validated:** The composer readback and last submitted message must match the test prompt. The latest reply must match the test code once Stop is absent. The visible chat title must match the generated title. Rename it in ChatGPT if the app did not give it that name.
- **Confirmed:** Search opens the exact title. AgentSync checks the title and both messages again to prove it reopened the same test chat. The test ends with cleanup of that chat. AgentSync uses Delete when available or offers Archive as a fallback.

Use **Copy test title** when renaming. **Copy report** includes each check, retry, and the cleanup result. If Send is uncertain, inspect the conversation before starting another run.

Choose **Auto-run** to advance through automated checks. It waits briefly for a new chat or submitted message and gives the reply up to 45 seconds. It pauses if a check still cannot be verified or deletion needs your confirmation. Auto-run asks you to approve cleanup in the wizard before it starts. **Stop auto-run** stops between checks and preserves the report.

## AgentSync 2 server-directed workflows

The server owns workflow state, decisions, prompts, validation, task assignment, and duplicate-send authorization. Desktop and Chrome provide chat-tool actions and detector observations; they do not choose workflow transitions.

Build and start the current Desktop/server pair using the repository-root [START-HERE.md](../../START-HERE.md). Start a new workflow from `http://127.0.0.1:8765/#workflow-test`. Review current requests, commands, prompts, captured responses, detector state, and blockers in the server dashboard. Use **Copy detailed report** to share a workflow diagnostic.

If a prompt is marked uncertain or awaiting reconciliation, inspect the existing chat and let the server reconcile its recorded evidence. Do not resend it manually. Preserve any draft and do not clear workflow data or delete conversations during startup or recovery.
