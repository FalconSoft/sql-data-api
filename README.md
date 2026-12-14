# SQL Data API

**Unified database access for applications, developers and AI agents.**

SQL Data API is a small server that sits in front of your SQL databases and exposes them through one
consistent, secured HTTP API: query tables with filters and joins, save and bulk-load rows, call stored
procedures, run SQL and read the schema. Client libraries for JavaScript, Python and .NET speak the
same API in the same way.

Your applications, scripts and agents never hold database credentials. They hold an API key, and the
server decides, per connection, whether that key may read, write, or run arbitrary SQL.

```mermaid
flowchart LR
    subgraph Callers
        JS["JavaScript / TypeScript<br/><code>sql-data-api</code>"]
        PY["Python<br/><code>SqlDataApi</code>"]
        NET[".NET<br/><code>FalconSoft.SqlDataApi.Client</code>"]
        HTTP["curl, any HTTP client"]
        AGENT["AI agents<br/>(MCP server, planned)"]
    end

    subgraph Server["SQL Data API server"]
        direction TB
        API["HTTP API<br/>/api/v1"]
        MCP["MCP server<br/>(planned)"]
        CORE["Service layer<br/>API keys · access levels · connections · audit"]
        ENGINE["SQL engine<br/>safe expression compiler · query builder · bulk loaders"]
        API --> CORE
        MCP -.-> CORE
        CORE --> ENGINE
    end

    JS --> API
    PY --> API
    NET --> API
    HTTP --> API
    AGENT -.-> MCP

    ENGINE --> MSSQL[("SQL Server<br/>Azure SQL")]
    ENGINE --> PG[("PostgreSQL")]
    ENGINE --> ASE[("SAP ASE<br/>(Sybase)")]
```

> **Status: pre-release.** This repository is being consolidated into the single home of SQL Data API.
> The server and the three clients in it build and pass their tests, but version 1 of the packages and
> the Docker image has not been published yet. Until then, build from source as shown below. The
> packages currently on npm, PyPI and NuGet (`0.x` / `1.0.x`) are the previous generation and talk to
> the API that was built into FALCON Data Studio, not to this server.

## Contents

- [Why](#why)
- [Quick start](#quick-start)
- [Supported databases](#supported-databases)
- [Client libraries](#client-libraries)
- [Authentication and access levels](#authentication-and-access-levels)
- [Configuration](#configuration)
- [Docker](#docker)
- [API at a glance](#api-at-a-glance)
- [AI agents and MCP](#ai-agents-and-mcp)
- [Repository layout](#repository-layout)
- [Documentation](#documentation)
- [Contributing](#contributing)

## Why

- **One API for every database.** The same request reads from SQL Server or PostgreSQL; the server
  writes the dialect.
- **Credentials stay on the server.** Callers authenticate with API keys that can be scoped per
  connection and revoked individually.
- **Safe by construction for non-admin callers.** Filters, field lists and ordering are parsed against
  a restricted expression grammar and written out again by the server. Values are always bound as
  parameters. A caller with Read or Write access cannot smuggle a sub-query, a second statement or an
  unlisted function into a request.
- **More than CRUD.** Joins, aggregates, paging, merge (upsert) by key, bulk insert, stored
  procedures with output parameters, multi-batch scripts, and schema metadata.
- **Built to be embedded.** The HTTP server is a thin host over a transport-independent service
  layer; the same layer will back the MCP server.

## Quick start

You need the [.NET 10 SDK](https://dotnet.microsoft.com/download) and a database to point at.
(With Docker instead, see [Docker](#docker): one command starts the server with a demo PostgreSQL.)

**1. Generate an API key.**

```bash
git clone https://github.com/FalconSoft/sql-data-api.git
cd sql-data-api
dotnet run --project src/server/FalconSoft.SqlDataApi.Server -- generate-key
```

```
Key (give it to the client, shown once): sda_...
KeyHash (for the server configuration):   sha256:...
```

**2. Start the server** with one connection and that key. Configuration comes from environment
variables (or `appsettings.json`, see [Configuration](#configuration)):

```bash
export SqlDataApi__Connections__sales__Type=PostgreSql
export SqlDataApi__Connections__sales__ConnectionString="Host=localhost;Database=sales;Username=app;Password=..."
export SqlDataApi__ApiKeys__0__Name=my-app
export SqlDataApi__ApiKeys__0__KeyHash="sha256:..."
export SqlDataApi__ApiKeys__0__DefaultAccess=Write

dotnet run --project src/server/FalconSoft.SqlDataApi.Server
# listening on http://localhost:5080
```

**3. Call it.**

```bash
KEY=sda_...

# which connections can this key use?
curl -H "Authorization: Bearer $KEY" http://localhost:5080/api/v1/connections

# query a table
curl -H "Authorization: Bearer $KEY" \
  "http://localhost:5080/api/v1/connections/sales/query/customers?\$select=id,name&\$filter=country%20%3D%20'UK'&\$top=10"

# the same with parameters, in a POST
curl -H "Authorization: Bearer $KEY" -H "Content-Type: application/json" \
  http://localhost:5080/api/v1/connections/sales/query/customers \
  -d '{"select": "id, name", "filterString": "country = @c", "filterParameters": {"c": "UK"}, "top": 10}'
```

```json
{
  "resultType": "Table",
  "table": {
    "fieldNames": ["id", "name"],
    "fieldDataTypes": ["WholeNumber", "String"],
    "rows": [[1, "Alice"], [2, "Bob"]]
  }
}
```

The server describes itself at `/openapi/v1.json`. More in [docs/getting-started.md](docs/getting-started.md).

## Supported databases

| Database | Connection type | Query | Save / merge | Bulk insert | Stored procedures | Metadata and DDL |
| --- | --- | --- | --- | --- | --- | --- |
| SQL Server, Azure SQL | `SqlServer` | yes | yes | yes (`SqlBulkCopy`) | yes | yes |
| PostgreSQL | `PostgreSql` | yes | yes | yes (`COPY`) | yes | yes |
| SAP ASE (Sybase) | `SybaseAse` | yes | yes | yes | yes | partial |

SQL Server and PostgreSQL are covered by integration tests that run against real databases in CI.
The SAP ASE provider is carried over from the original implementation and has no automated
integration tests yet.

## Client libraries

All three clients offer the same operations and report errors the same way; each is held to the
same [conformance scenario](contracts/README.md) against a real server.

### JavaScript / TypeScript

```js
import { sqlDataApi } from 'sql-data-api';

const sales = sqlDataApi('sales', { baseUrl: 'https://data.example.com', apiKey: process.env.SQLDATAAPI_KEY });

const customers = await sales
  .table('customers c')
  .select('groupBy|c.name, sum(o.amount) as total')
  .innerJoin('orders o', 'o.customer_id = c.id')
  .filter('c.country = @country', { country: 'UK' })
  .orderBy('total desc')
  .top(10)
  .query();

await sales.save('customers', [{ id: 1, name: 'Alice', country: 'UK' }]);   // merge by primary key
```

No runtime dependencies; browsers and Node 18+. [clients/javascript](clients/javascript/README.md)

### Python

```python
from sql_data_api import SqlDataApi

sales = SqlDataApi("https://data.example.com", "sales", api_key=os.environ["SQLDATAAPI_KEY"])

customers = sales.query(
    "customers c", "groupBy|c.name, sum(o.amount) as total",
    joins=[("inner", "orders o", "o.customer_id = c.id")],
    filter="c.country = @country", params={"country": "UK"},
    order_by="total desc", top=10)

sales.save("customers", [{"id": 1, "name": "Alice", "country": "UK"}])
```

Standard library only; Python 3.9+. [clients/python](clients/python/README.md)

### C# / .NET

```csharp
using FalconSoft.SqlDataApi.Client;

using var client = new SqlDataApiClient("https://data.example.com", Environment.GetEnvironmentVariable("SQLDATAAPI_KEY"));
var sales = client.Connection("sales");

var customers = await sales.QueryAsync<CustomerTotal>("customers c", new SqlQuery
{
    Select = "groupBy|c.name, sum(o.amount) as total",
    Joins = { new SqlJoin(JoinType.Inner, "orders o", "o.customer_id = c.id") },
    Filter = "c.country = @country",
    Parameters = new { country = "UK" },
    OrderBy = "total desc",
    Top = 10,
});

await sales.SaveAsync("customers", new[] { new { id = 1, name = "Alice", country = "UK" } });
```

`net8.0`, no dependencies, async, `IHttpClientFactory`-friendly. [clients/dotnet](clients/dotnet/README.md)

## Authentication and access levels

Callers authenticate with an API key in a header: `Authorization: Bearer <key>` (or `X-API-Key: <key>`).
Keys are never accepted in a URL. The server can store only a SHA-256 hash of each key.

Each key has an access level per connection:

| Level | The caller can |
| --- | --- |
| `Read` | Query tables and views; read metadata |
| `Write` | Everything in Read; insert, update, merge and delete rows; call stored procedures |
| `Admin` | Everything in Write; run arbitrary SQL and scripts; create, alter and drop objects |

Below `Admin`, nothing the caller sends is ever executed as SQL text: table names are resolved against
the connection's metadata, expressions are compiled from a safe grammar, and values are parameters.
`Admin` is, by design, the same as handing someone a SQL prompt on that connection — grant it accordingly.

A connection can also be opened for anonymous **reading** (`AnonymousAccess: Read`); anonymous callers
can never write. Details, and what the server does and does not protect against:
[docs/security.md](docs/security.md).

## Configuration

Everything lives in the `SqlDataApi` section of the standard .NET configuration, so it can come from
`appsettings.json`, environment variables (`SqlDataApi__...`), or your secret store.

```json
{
  "SqlDataApi": {
    "Connections": {
      "sales": {
        "Type": "PostgreSql",
        "Server": "db.internal:5432",
        "Database": "sales",
        "User": "sales_app",
        "Password": "<from your secret store>"
      },
      "reporting": {
        "Type": "SqlServer",
        "ConnectionString": "<from your secret store>",
        "AnonymousAccess": "Read"
      }
    },
    "ApiKeys": [
      { "Name": "web-app", "KeyHash": "sha256:...", "Access": { "sales": "Write" } },
      { "Name": "analyst", "KeyHash": "sha256:...", "DefaultAccess": "Read" },
      { "Name": "dba", "KeyHash": "sha256:...", "DefaultAccess": "Admin", "ManageConnections": true }
    ]
  }
}
```

Give the database login behind each connection only the rights that connection is meant to offer;
the access levels above are a second line of defence, not a replacement for database permissions.
Every option is described in [docs/configuration.md](docs/configuration.md).

## Docker

```bash
cd docker
cp .env.example .env        # set a database password and an API key
docker compose up --build   # the server on http://localhost:8080 with a demo PostgreSQL behind it
```

The image runs as a non-root user, holds no configuration of its own and has a built-in health check.
To run it against your own databases:

```bash
docker build -f docker/Dockerfile -t sql-data-api .
docker run -p 8080:8080 \
  -e SqlDataApi__Connections__sales__Type=PostgreSql \
  -e SqlDataApi__Connections__sales__ConnectionString="Host=...;Database=...;Username=...;Password=..." \
  -e SqlDataApi__ApiKeys__0__Name=my-app \
  -e SqlDataApi__ApiKeys__0__KeyHash="sha256:..." \
  -e SqlDataApi__ApiKeys__0__DefaultAccess=Read \
  sql-data-api
```

Put a TLS-terminating reverse proxy in front of it for anything beyond local use.
[docs/docker.md](docs/docker.md)

## API at a glance

All routes are under `/api/v1`. `{c}` is a connection name.

| Method and route | Does | Access |
| --- | --- | --- |
| `GET /connections` | Lists the connections the key can use | any key |
| `GET` `POST /connections/{c}/query/{table}` | Queries a table or view: fields, filter, joins, ordering, paging | Read |
| `GET /connections/{c}/metadata` | Lists tables, views, procedures and functions | Read |
| `GET /connections/{c}/metadata/{object}` | Describes one object: fields, keys, indexes, parameters, SQL text | Read |
| `POST /connections/{c}/save/{table}` | Merges rows by key; optionally deletes rows by key | Write |
| `POST /connections/{c}/append/{table}` | Inserts rows | Write |
| `POST /connections/{c}/bulk-insert/{table}` | Inserts rows with the database's bulk loader | Write |
| `POST /connections/{c}/save-item/{table}` | Saves one row and returns the generated id | Write |
| `POST /connections/{c}/update/{table}` | Updates the rows a filter selects | Write |
| `POST /connections/{c}/delete/{table}` | Deletes the rows a filter selects | Write |
| `POST /connections/{c}/execute` | Calls a stored procedure (Write) or runs a SQL statement (Admin) | Write / Admin |
| `POST /connections/{c}/execute-script` | Runs a multi-batch script | Admin |
| `POST` `DELETE /connections/{c}/metadata/{object}` | Creates, alters or drops tables, views and procedures | Admin |
| `GET` `PUT` `DELETE /connections/{c}`, `POST /connections/{c}/test` | Manages saved connections | key with `ManageConnections` |
| `GET /health` | Liveness probe | none |
| `GET /openapi/v1.json` | The OpenAPI description of all of the above | none |

Errors are [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem documents with a stable `code`
(`unauthorized`, `access_denied`, `not_found`, `invalid_request`, `database_error`, ...).
The full reference is [docs/api-reference.md](docs/api-reference.md); the machine-readable contract is
[contracts/openapi.json](contracts/openapi.json).

## AI agents and MCP

Agents need the same thing applications do — a narrow, auditable door to data instead of a
connection string — plus a way to discover what is behind it. The pieces are already here:

- metadata endpoints an agent can use to learn the schema;
- a query surface that is safe to expose at `Read` level, because requests are compiled, not executed as text;
- per-key, per-connection access levels and an audit log line for every operation.

A [Model Context Protocol](https://modelcontextprotocol.io) server that exposes these as tools is the
next component planned for this repository (`src/mcp`). It will sit on the same service layer as the
HTTP API, so keys, access levels and connections behave identically on both. Until then, agents can
call the HTTP API directly; the OpenAPI document is suitable for tool generation.
[docs/mcp-roadmap.md](docs/mcp-roadmap.md)

## Repository layout

```
src/
  core/FalconSoft.SqlData          the SQL engine: dialects, safe expression compiler, commands
  core/FalconSoft.SqlDataApi       the service layer: API keys, access levels, connections, operations
  providers/                       SQL Server, PostgreSQL and SAP ASE providers
  server/                          the HTTP host (assembly sql-data-api)
  mcp/                             the MCP server (planned)
clients/
  javascript/  python/  dotnet/    the client libraries, each built and released on its own
contracts/                         openapi.json and the client conformance scenario
tests/                             engine, service and HTTP tests, incl. real-database scenarios
docker/                            Dockerfile and a demo docker-compose
docs/  examples/
```

Every component builds, tests and is versioned independently; see [docs/development.md](docs/development.md).

## Documentation

- [Getting started](docs/getting-started.md)
- [Configuration](docs/configuration.md)
- [Security model](docs/security.md)
- [Querying: fields, filters, joins](docs/querying.md)
- [API reference](docs/api-reference.md)
- [Docker](docs/docker.md)
- [Development and releases](docs/development.md)
- [MCP roadmap](docs/mcp-roadmap.md)
- [Migrating from the FALCON Data Studio API](docs/migrating-from-data-studio.md)

## Contributing

Issues and pull requests are welcome; start with [CONTRIBUTING.md](CONTRIBUTING.md).
Please report security problems privately, as described in [SECURITY.md](SECURITY.md).

## License

See [LICENSE](LICENSE).
