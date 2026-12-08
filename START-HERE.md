# AgentSync: current local builds

## Get or update the canonical checkout

New agents should use `%USERPROFILE%\Desktop\outis-` (for this account, `C:\Users\SW-13\Desktop\outis-`). Never clone over an existing directory.

```powershell
$outisPath = Join-Path $env:USERPROFILE 'Desktop\outis-'
if (Test-Path -LiteralPath (Join-Path $outisPath '.git')) {
    Set-Location $outisPath
    git status --short --branch
    git fetch origin
    if ((git status --porcelain) -eq '' -and (git branch --show-current) -eq 'main') {
        git pull --ff-only origin main
    } else {
        Write-Output 'Preserve the current branch and local changes; do not pull over them.'
    }
} elseif (Test-Path -LiteralPath $outisPath) {
    throw "The target exists but is not a Git checkout. Inspect it; do not overwrite it."
} else {
    git clone https://github.com/tammamalbony/outis-.git $outisPath
    Set-Location $outisPath
}
```

## Build from source

Install Node.js 22.13 or newer, pnpm 10, the .NET 10 SDK, and Python 3 with the Windows `py` launcher. From the repository root, run `pnpm install --frozen-lockfile`, then build the extension with `pnpm build` and the Desktop app with `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj -c Release`. Close an older Desktop/server instance before rebuilding its files. Builds use the current checkout; check `git status` and fetch before calling it current.

- Chrome: in the intended Chrome profile, open `chrome://extensions`, enable Developer mode, select Load unpacked, and choose `.output/chrome-mv3`. If already loaded from that folder, reload it. Avoid running two AgentSync extension installations in the same profile.
- Desktop: run `desktop/AgentSync.Desktop/bin/Release/net10.0-windows/AgentSync.Desktop.exe`.
- Server: the Desktop app starts `Server/dashboard.py` alongside that executable. Its bundled server is copied from `local-mcp-test-plugin/server` at build time. Start it from Desktop's Server page. The MCP stdio script, if separately configured, is `Server/server.py` beside the executable. Install Python dependencies from the adjacent `Server/requirements-v2.txt` if needed.

The server dashboard is at `http://127.0.0.1:8765/#workflow-test`. Use **Start workflow test** there to create a workflow. The server owns workflow state and decisions; Desktop and Chrome report chat detections and perform authorized chat actions. A server connection or successful workflow start does not prove that the full workflow completed.

To start a workflow from the server UI, open `http://127.0.0.1:8765/#workflow-test` in a browser. Select the intended Desktop and paired Chrome installation, enter its profile label, repository and base branch, and choose a TODO file. Select **Start workflow test**. The server assigns the workflow to those connections and the progress view shows its recorded status. The test retains conversations and never merges. Repository actions still depend on the TODO and workflow. If the start request cannot be confirmed, use **Retry pending start** in the same browser: it reuses the saved request and cannot create a duplicate. The workflow may queue behind another workflow for the same repository or stop at an unresolved stage; a successful start is not a full end-to-end pass.

The Workflows page shows the current server phase, expected next action, latest server event, blocker explanation, task progress and assigned Desktop/Chrome detections. Detector cards update through the live server event stream; workflow state refreshes every five seconds. Expand **Requests, commands, prompts & responses** on a workflow to inspect recorded client API request types and replies, queued commands and acknowledgement state, server-issued prompts, captured responses, server events, and chat action observations. **Copy detailed report** copies this workflow's diagnostic state and activity for sharing. It redacts credentials and replay keys; prompt and response text is included up to 12,000 characters per item. Request records are shown in database sequence because the server does not store request timestamps. The Workflow test page also shows detailed detector checks. Desktop observes its current ChatGPT window; Chrome observes its active ChatGPT tab when the extension synchronizes. Stale reports are marked, and detections do not prove that a workflow-owned chat or prompt submission was confirmed.

When a workflow needs a blocker decision, open `http://127.0.0.1:8765/#workflows`, read the question and its options, and choose one there. The server records the selection and queues the appropriate continuation. If the result is not confirmed, refresh and check the workflow before choosing again; selecting the same recorded option is safe to retry. The Desktop app no longer displays the blocker-choice dialog.

If an older server is already listening on port 8765, stop it from its existing Desktop app before starting a new instance. Start the intended Release build and use its **Server** page. Check Desktop and extension connection state; pair the intended Chrome profile if needed. Do not reset workflow data or delete conversations as part of an upgrade.

Only source, documentation, tests, and configuration belong in Git. `.output`, `node_modules`, and Desktop `bin`/`obj` folders are local build outputs and are ignored. Build release bundles when needed instead of committing generated release or debug artifacts.
