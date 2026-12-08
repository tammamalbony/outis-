# AgentSync repository instructions

## Canonical Windows checkout

Use the checkout at `%USERPROFILE%\Desktop\outis-` (for this account: `C:\Users\SW-13\Desktop\outis-`). Before cloning, check whether that directory already contains `.git`.

- If it is a Git checkout, work in it. Inspect `git status`, then `git fetch origin`. Pull with `git pull --ff-only origin main` only when the working tree is clean and the current branch is `main`.
- If the directory does not exist, clone with `git clone https://github.com/tammamalbony/outis-.git "$env:USERPROFILE\Desktop\outis-"`.
- If the path exists but is not a Git checkout, stop and inspect it. Never clone over it, delete it, reset it, or discard its files.
- Preserve pre-existing changes. Do not mix unrelated work into a commit.

## Build and launch

Use [START-HERE.md](START-HERE.md) for the exact build, launch, server, and Chrome extension instructions. Build from the current source; do not treat old release bundles as current. The current paths are:

- Chrome unpacked extension: `.output/chrome-mv3` after `pnpm build`.
- Desktop app: `desktop/AgentSync.Desktop/bin/Release/net10.0-windows/AgentSync.Desktop.exe` after the Release build.
- Workflow server: started by that Desktop app from its **Server** page; its bundled Python files are copied from `local-mcp-test-plugin/server` when built.

The server owns workflow decisions and progress. Desktop and Chrome are chat tools: they report detectors and perform server-authorized chat actions. Keep manual chat tests distinct from workflow decisions.

## Sync changes

After completing an authorized repository update, commit the related files and push to the configured upstream. Fetch and verify the pushed commit with `git ls-remote origin <branch>`. Keep unrelated local changes out of that commit, and report any push failure. Do not claim a live workflow passed based only on a build or connection check.

## Data and generated files

Do not clear the local database, delete ChatGPT conversations, or remove user-authored files without explicit authorization. Build caches such as `.output`, `node_modules`, and `desktop/AgentSync.Desktop/bin` and `obj` are local and ignored by Git. Keep any active build path in place while its app or server is running. Release bundles are generated artifacts; do not add them back to the repository.
