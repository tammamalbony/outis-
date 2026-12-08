# AgentSync on Windows

This checkout contains the Windows app source in `desktop/AgentSync.Desktop`, the local MCP plugin and canonical server source in `local-mcp-test-plugin`, and the Chrome extension source in `entrypoints`, `public`, and `wxt.config.ts`.

- Windows app and Chrome extension: follow the current build and launch paths in the repository's [START-HERE.md](../START-HERE.md). Build artifacts are generated locally and are not checked in.
- Local MCP server: start it under **Server → Overview** in AgentSync Desktop. For the MCP client, use `local-mcp-test-plugin/server/server.py`.
- Development: run `dotnet build desktop/AgentSync.Desktop -c Release` for Windows, and `pnpm install --frozen-lockfile` then `pnpm build` for the extension. The Windows build packages the shared server files from the plugin directory.

The app's setup and connection test instructions are in `AgentSync.Desktop/README.md`.
The paired extension sends an authenticated heartbeat on pairing, on browser startup, and about every minute while Chrome is open. AgentSync Desktop marks a heartbeat as recent for 90 seconds.
