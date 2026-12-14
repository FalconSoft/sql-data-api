# MCP server (planned)

This folder is reserved for the Model Context Protocol server of SQL Data API. Nothing is
implemented here yet.

It will be a second host over the service layer in `src/core/FalconSoft.SqlDataApi` — the same
connections, API keys and access levels as the HTTP server in `src/server`, exposed to AI agents as
tools.

The intended design and the open questions are in [docs/mcp-roadmap.md](../../docs/mcp-roadmap.md).
