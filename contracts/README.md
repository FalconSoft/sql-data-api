# Contracts

What the server promises and every client relies on. Two things live here:

| | |
| --- | --- |
| [`openapi.json`](openapi.json) | The HTTP API, generated from the server and checked in |
| [`conformance/`](conformance) | A scenario every client library must pass against a real server |

## The OpenAPI document

`openapi.json` is what the server serves at `/openapi/v1.json`. It is committed so that a change to
the API shows up as a diff in review. A server test fails when the two differ; to update the file
after an intended change:

```bash
UPDATE_CONTRACTS=1 dotnet test tests/FalconSoft.SqlDataApi.Server.Tests
```

The prose version is [docs/api-reference.md](../docs/api-reference.md).

## The conformance scenario

The OpenAPI document says what the routes look like. The scenario says how a client must *behave*:
which call maps to which operation, how values survive a round trip, which error a refusal becomes.
Each client implements the same ten steps in its own test framework:

| Client | Suite | Ids it uses |
| --- | --- | --- |
| JavaScript | `clients/javascript/test/conformance.integration.ts` | 1000–1999 |
| Python | `clients/python/tests/integration/test_conformance.py` | 2000–2999 |
| .NET | `clients/dotnet/tests/FalconSoft.SqlDataApi.Client.Conformance` | 3000–3999 |

### The table

`sda_conformance` ([`conformance/sqlserver.sql`](conformance/sqlserver.sql),
[`conformance/postgres.sql`](conformance/postgres.sql)):

| Column | Type | |
| --- | --- | --- |
| `id` | integer | primary key |
| `name` | text(100) | not null |
| `country` | text(50) | |
| `amount` | decimal(18, 2) | |
| `created_on` | date and time | |
| `is_active` | boolean | |

Each suite works only on rows in its own id range and removes them before and after, so the suites
can share a table.

### The steps

Three keys are used: Read, Write and Admin on the connection. `base` is the first id of the suite's range.

| | Step | Expected |
| --- | --- | --- |
| C1 | List connections with the Write key | The connection is listed with access `Write` |
| C2 | Merge three rows (`base+1..3`, with a number, a date-time, booleans and nulls); then merge again changing `base+2` and deleting `base+3` by key | `3 inserted`; then `1 updated, 1 deleted` |
| C3 | Query with the Read key: selected fields, `country = @country` with a parameter, `id desc`, top 10 | Rows `base+2`, `base+1`; the decimal, boolean and date-time come back as the language's native types, the date-time exactly as saved |
| C4 | Append two rows; bulk-insert two rows (with booleans) | `2 inserted` each; four rows with `country = 'IT'` |
| C5 | Update `name` where `country = @c`; delete where `id = @id` | `4` updated; `1` deleted |
| C6 | Save with the Read key | Refused: status `403`, code `access_denied` |
| C7 | Run `select count(*) ...` with the Write key, then with the Admin key | Write: `403 access_denied`; Admin: one row, `n = 5` |
| C8 | Query without a key; query an unknown connection with the Read key | `401 unauthorized`; `404 not_found` |
| C9 | Describe the table: fields and primary keys | The six columns in order; primary key `id` |
| C10 | Query with a sub-query in the filter, Read key | Refused with `400` or `403` |

Every refusal must surface as the client's typed error carrying the HTTP status and the server's `code`.

### Running it

```bash
pwsh contracts/conformance/run.ps1 -Database sqlserver -ConnectionString "Server=...;Database=...;..."
pwsh contracts/conformance/run.ps1 -Database postgres  -ConnectionString "Host=...;Database=...;..." -Clients python
```

[`conformance/run.ps1`](conformance/run.ps1) builds and starts a server on `127.0.0.1` with three
keys generated for the run, creates the table, runs the suites and removes the table again. It needs
the clients' dependencies installed (`npm ci`, `pip install -e ".[dev]"`). The database login must be
allowed to create and drop a table.

To run one suite by hand against a server you started yourself, set:

| Variable | |
| --- | --- |
| `SQLDATAAPI_URL` | e.g. `http://127.0.0.1:5080` |
| `SQLDATAAPI_CONNECTION` | the connection name |
| `SQLDATAAPI_TABLE` | `dbo.sda_conformance` / `public.sda_conformance` |
| `SQLDATAAPI_KEY_READ`, `SQLDATAAPI_KEY_WRITE`, `SQLDATAAPI_KEY_ADMIN` | keys with those access levels |

Without these variables the suites are skipped, so `npm test`, `pytest` and `dotnet test` stay
self-contained.

### Adding a step

When behaviour that all clients share changes — a route, an error code, an access rule, how a type
travels — add or change a step here, then in all three suites. A new client library is done when it
passes the scenario.
