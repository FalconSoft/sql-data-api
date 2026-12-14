# MCP roadmap

The [Model Context Protocol](https://modelcontextprotocol.io) lets AI agents discover and call tools.
An MCP server for SQL Data API is the next planned component of this repository (`src/mcp`). This
page records the intended design so that work on the rest of the codebase keeps it possible. Nothing
described here is implemented yet.

## Goal

Give an agent the same narrow, auditable access to databases that applications get through the HTTP
API — with the same keys, the same access levels and the same safety guarantees — without the agent,
its prompt or its host ever holding a database credential.

## Design

```
agent host ── MCP (stdio / streamable HTTP) ──> MCP server ──> service layer ──> engine ──> databases
                                                               (shared with the HTTP API)
```

The service layer (`src/core/FalconSoft.SqlDataApi`) already contains everything that is not
transport: connections, API keys, access levels, operations, auditing, error mapping. The MCP server
is a second host over it, next to the HTTP server, which is why:

- authorisation must stay in the service layer (`SqlDataApiService`), never in a transport;
- every operation takes a `Caller` and a `CancellationToken`;
- errors are `SqlDataApiException`s with stable codes that each transport renders its own way.

### Tools (proposed)

| Tool | Maps to | Access |
| --- | --- | --- |
| `list_connections` | `ListConnections` | any key |
| `list_objects` | metadata listing | Read |
| `describe_object` | metadata of one table, view or procedure | Read |
| `query` | restricted-mode query: fields, filter, parameters, joins, order, top | Read |
| `save_rows`, `update_rows`, `delete_rows` | merge / append, update and delete by filter | Write |
| `call_procedure` | stored procedure call | Write |
| `execute_sql` | arbitrary SQL | Admin |

Principles:

- **Read-only by default.** An MCP deployment exposes only the Read tools unless write or admin
  tools are explicitly enabled, independently of what the key could do.
- **The restricted query surface is the main tool.** It is safe to hand to a model because requests
  are compiled, not executed as text; prompt injection cannot turn a `query` call into a statement.
- **Bounded results.** Row and size limits on every tool result, with an explicit "truncated" marker.
- **Schema as resources.** Table descriptions exposed as MCP resources, so hosts can attach them
  to context without a tool call.
- **Identity.** Over stdio the server runs with one configured key; over HTTP each MCP client
  presents its own key. Either way the audit log names the caller.

### Open questions

- Whether to ship as a separate executable, a mode of the server (`sql-data-api mcp`), or both.
- How much query-cost protection (timeouts, row caps) should be enforced in the service layer for
  all transports rather than in the MCP host alone.
- Human-in-the-loop confirmation for write tools: left to the agent host, or supported by the server.

## Until then

Agents can use the HTTP API today: `/openapi/v1.json` is suitable for generating tool definitions,
and a `Read` key limits an agent to compiled queries and metadata.
