# Development and releases

The repository holds several components that build, test, version and ship independently.

| Component | Where | Toolchain | Ships as | Workflow |
| --- | --- | --- | --- | --- |
| Engine, providers, service layer, server | `src/`, `tests/`, `SqlDataApi.slnx` | .NET 10 | Docker image `ghcr.io/falconsoft/sql-data-api` | `server.yml` |
| JavaScript client | `clients/javascript` | Node 18+ | npm `sql-data-api` | `client-javascript.yml` |
| Python client | `clients/python` | Python 3.9+ | PyPI `SqlDataApi` | `client-python.yml` |
| .NET client | `clients/dotnet`, `SqlDataApi.Client.slnx` | .NET 10 SDK, targets `net8.0` | NuGet `FalconSoft.SqlDataApi.Client` | `client-dotnet.yml` |
| Contract | `contracts/` | - | - | `conformance.yml` |

Each workflow runs only when its own paths change. The clients do not reference the server's code,
and the server does not reference the clients: what ties them together is
[contracts/](../contracts/README.md).

## Server

```bash
dotnet build SqlDataApi.slnx
dotnet test SqlDataApi.slnx
dotnet run --project src/server/FalconSoft.SqlDataApi.Server
```

Layers, from the bottom:

- `src/core/FalconSoft.SqlData` — the SQL engine: dialects, the safe expression compiler, query and
  save commands, metadata and DDL. No HTTP, no configuration.
- `src/providers/*` — SQL Server, PostgreSQL and SAP ASE implementations.
- `src/core/FalconSoft.SqlDataApi` — the service layer: connections, API keys, access levels and one
  method per operation (`SqlDataApiService`). It decides who may do what and in which SQL mode. It
  knows nothing about HTTP; this is the layer the MCP server will call too.
- `src/server/FalconSoft.SqlDataApi.Server` — minimal-API endpoints that turn HTTP requests into
  service calls and exceptions into problem documents.

A rule worth keeping: authorisation lives in the service layer, never in an endpoint. A new
transport then cannot forget it.

### Tests

| Project | Covers | Needs |
| --- | --- | --- |
| `tests/FalconSoft.SqlData.Tests` | Parsers, the safe compiler (incl. injection attempts), DDL builders | nothing |
| `tests/FalconSoft.SqlDataApi.Tests` | Keys, access levels, secret protection, the connection store, error mapping | nothing |
| `tests/FalconSoft.SqlDataApi.Server.Tests` | The HTTP API in-process; scenarios against real databases | databases for the scenarios |

The database scenarios run when a connection string is provided and are skipped otherwise:

```bash
# PowerShell: $env:SQLDATAAPI_TEST_SQLSERVER = '...'
export SQLDATAAPI_TEST_SQLSERVER='Server=(localdb)\MSSQLLocalDB;Database=tempdb;Integrated Security=True;TrustServerCertificate=True'
export SQLDATAAPI_TEST_POSTGRES='Host=localhost;Database=postgres;Username=postgres;Password=...'
dotnet test SqlDataApi.slnx
```

They create and drop their own uniquely named tables. Set `SQLDATAAPI_TEST_REQUIRE_DATABASES=1` to
fail instead of skip when a database is missing; CI does, with SQL Server and PostgreSQL containers.

### The OpenAPI contract

`contracts/openapi.json` is generated from the server and checked in. A test fails when the API and
the file disagree. After an intended change:

```bash
UPDATE_CONTRACTS=1 dotnet test tests/FalconSoft.SqlDataApi.Server.Tests
git diff contracts/openapi.json     # review: is every client still right?
```

## Clients

```bash
cd clients/javascript && npm ci && npm test && npm run lint && npm run build
cd clients/python     && pip install -e ".[dev]" && python -m pytest
cd clients/dotnet     && dotnet test tests/FalconSoft.SqlDataApi.Client.Tests
```

Unit tests need no server. Each client also has the conformance suite, which does.

### Conformance: every client against a real server

```bash
pwsh contracts/conformance/run.ps1 -Database sqlserver -ConnectionString '...'
pwsh contracts/conformance/run.ps1 -Database postgres  -ConnectionString '...' -Clients javascript,python
```

The script publishes the server to a temporary folder, starts it with three generated API keys
(Read, Write, Admin), creates the scenario table, runs the suite of each client and cleans up.
It works in Windows PowerShell 5.1 and PowerShell 7. A change to shared behaviour — a route, an error
code, an access rule — belongs in the scenario, so that all three clients are held to it.

## Versions and releases

Components are versioned independently with [semantic versioning](https://semver.org) and released
by pushing a tag. Nothing is published from a branch or a pull request.

| Tag | Publishes | Version source | Needs (repository settings) |
| --- | --- | --- | --- |
| `server-v1.2.3` | Docker image `:1.2.3` (and `:latest` for stable versions), amd64 + arm64 | the tag | environment `ghcr` |
| `javascript-v1.2.3` | npm package, with provenance | `clients/javascript/package.json` must match | environment `npm`, secret `NPM_TOKEN` |
| `python-v1.2.3` | PyPI package | `clients/python/pyproject.toml` must match | environment `pypi`, PyPI trusted publisher |
| `dotnet-v1.2.3` | NuGet package | the tag | environment `nuget`, secret `NUGET_API_KEY` |

Every publishing job runs in a GitHub environment; add required reviewers to those environments to
make each release an explicit approval. A job fails if its secret or trusted publisher is not set up,
so nothing can be published by accident before that is done.

Compatibility: the API is versioned in its path (`/api/v1`). Within `v1`, changes are additive;
clients ignore properties they do not know. A client's major version follows the API version it
speaks.

## Conventions

- Prefer a failing test first; for anything touching restricted mode, add the attack to
  `SafeSqlCompilerTests` / `RestrictedAccessTests` and to the database scenario.
- No secrets, internal host names or real data in the repository, including tests and examples.
  Tests generate their keys at run time.
- Do not weaken a driver's defaults in code; that is a deployment decision.
- Errors that reach a caller go through `SqlDataApiException` with a code from `ErrorCodes`.
