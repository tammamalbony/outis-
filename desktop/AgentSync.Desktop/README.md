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

## AgentSync 2 workflow and repository smoke test

Pair Chrome through **Local MCP bridge**. Then use **AgentSync 2 workflows** in the Chrome extension to enter the Chrome profile name and submit TODO files. Each file gets its own workflow. Files wait in the server queue when Desktop is unavailable or the same repository is already in use.

Open **Dashboard** or **ChatGPT test > AgentSync 2 workflow** in Desktop to view workflow progress. The local server dashboard also shows workflows and tasks. Desktop starts coordinator planning automatically when a TODO is assigned, even when the workflow dashboard is closed. It opens ChatGPT Desktop if needed and waits for a single detectable ChatGPT window. **Run queued action** is available for manual recovery and other queued actions. The bundled coordinator skill is added to the coordinator's instructions. The Python runtime used by Desktop needs the dependencies in the packaged `Server/requirements-v2.txt` for structured planning responses.

The separate **ChatGPT test > Repository test** tab generates a TODO from AgentSyncTest main, runs A0 setup, and checks GitHub for the expected test branch.

Use **Pause all workflows** or **Resume all workflows** to control new server dispatch. ChatGPT can finish responses it is already generating. A workflow paused individually stays paused when global dispatch resumes. The Chrome Workspace has separate controls for local batches.

Use **Copy coordinator recovery** or **Open coordinator recovery draft** to recover saved initialization, instructions, the last confirmed command and available replies. Chrome has corresponding controls for its saved chats. A recovery draft opens in a fresh ChatGPT composer for review. It does not register that new chat as the workflow's replacement.

For workflows submitted by a paired Chrome profile, Desktop runs a separate coordinator repository-and-PR prompt after planning. The server checks the open PR against the exact GitHub repository, base and workflow branch before the paired Chrome profile automatically starts its A0 chat. For private repositories, provide a GitHub credential with pull request read access in the local server process environment as GH_TOKEN or GITHUB_TOKEN.

Chrome uses the installed supervisor instructions and sends the verified task after identity and instruction acknowledgments. Grant ChatGPT site access to the extension so it can operate the registered A0 chat. The background extension synchronizes on its Chrome alarm, and the open workflow panel refreshes approximately every 10 seconds.

Desktop's **All workflow and agent status** shows the coordinator, A0 and A1–A5 for each server workflow, with contact state, prompt state and current execution results when available. It refreshes independently of the running coordinator command.

Chrome forwards recognized A0 report JSON to the linked Desktop coordinator and delivers the captured reply back to the exact registered A0 chat. **Send A0 report** is also available for manual recovery.

New workflows default to **Delete task chats and archive coordinator**. For this policy, a coordinator-approved Finish advances only after Chrome confirms deletion of the registered task chats. The next task reuses the same coordinator and starts a fresh A0 with the previous summary. After the final task, Desktop archives the coordinator. Ambiguous cleanup leaves the workflow waiting for reconciliation. Earlier workflows keep their saved cleanup policy.

Use **Dashboard > One-click workflow test > Run workflow test** to exercise the packaged server logic in a disposable two-task scenario. It checks the repository gate, A0 handoff, coordinator reply delivery, Finish, task chat cleanup, next-task selection, and final coordinator archive. GitHub and ChatGPT responses are simulated. Open **Test results** to see the result or any failed assertion.
