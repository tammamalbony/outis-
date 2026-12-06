# AgentSync: current local builds

From the repository root, build the extension with `pnpm build` and the Desktop app with `dotnet build desktop/AgentSync.Desktop/AgentSync.Desktop.csproj -c Release`. These build the currently checked-out source, not necessarily a newer remote branch; check `git status` and fetch before claiming a build is current. Do not overwrite or discard unrelated local work.

- Chrome: in the intended Chrome profile, open `chrome://extensions`, enable Developer mode, select Load unpacked, and choose `.output/chrome-mv3`. If already loaded from that folder, reload it. Avoid running two AgentSync extension installations in the same profile.
- Desktop: run `desktop/AgentSync.Desktop/bin/Release/net10.0-windows/AgentSync.Desktop.exe`.
- Server: the Desktop app starts `Server/dashboard.py` alongside that executable. Its bundled server is copied from `local-mcp-test-plugin/server` at build time. Start it from Desktop's Server page. The MCP stdio script, if separately configured, is `Server/server.py` beside the executable. Install Python dependencies from the adjacent `Server/requirements-v2.txt` if needed.

If an older server is already listening on port 8765, stop it through its existing Desktop app before starting the new server. Close the older Desktop app, then start the newly built app and server. Check connection status and pair the intended Chrome profile again if necessary. Do not reset the database or delete conversations as part of an upgrade without the user's authorization.

The tracked `releases` folders and `AgentSync-2-test-build` may contain older builds. They are not the current local launch paths. Do not remove tracked releases, untracked user files, or a running server merely to tidy up; inspect ownership and dependencies first. Record the source commit and run appropriate tests; a successful build or connection check does not prove a live workflow works.
