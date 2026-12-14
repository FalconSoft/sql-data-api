# Migrating from the FALCON Data Studio API

SQL Data API started as a part of FALCON Data Studio. This repository is its standalone
continuation: the same SQL engine behind a new, smaller server and a cleaned-up API. There is no
backward compatibility layer; this page maps the old API to the new one.

It is written for two audiences: applications that called Data Studio's `sql-data-api` endpoints
through the old client packages, and the Data Studio codebase itself, which is to become a consumer
of this project.

## What changed

| | FALCON Data Studio API | SQL Data API v1 |
| --- | --- | --- |
| Base route | `/sql-data-api/{connection}/...` | `/api/v1/connections/{connection}/...` |
| Authentication | Login (`/api/security/authenticate`) and JWT, or a user access token in the URL (`?$accessToken=`) | API key in a header (`Authorization: Bearer` or `X-API-Key`); never in a URL |
| Users and roles | Data Studio users, groups and per-object permissions in its metadata database | API keys with an access level per connection (Read / Write / Admin) |
| Connections | Stored in Data Studio's metadata database | Server configuration, optionally a file with encrypted secrets |
| Errors | Mixed shapes | RFC 9457 problem documents with a stable `code` |
| Dependencies | Data Studio web API, its metadata database | None: one process and its configuration |

### Routes

| Old | New |
| --- | --- |
| `POST /sql-data-api/{c}/query/{table}` | `POST /api/v1/connections/{c}/query/{table}` (same body) |
| `POST /sql-data-api/{c}/execute` | `POST /api/v1/connections/{c}/execute` (same body) |
| `POST /sql-data-api/{c}/save/{table}` | `POST /api/v1/connections/{c}/save/{table}` (same body) |
| `POST /sql-data-api/{c}/append-data/{table}` | `POST /api/v1/connections/{c}/append/{table}` |
| `POST /sql-data-api/{c}/bulk-insert/{table}` | `POST /api/v1/connections/{c}/bulk-insert/{table}` |
| `POST /sql-data-api/{c}/save-with-autoid/{table}` | `POST /api/v1/connections/{c}/save-item/{table}`; returns `{ "id": 42 }` instead of a bare number |
| `POST /sql-data-api/{c}/update-data/{table}` | `POST /api/v1/connections/{c}/update/{table}`; returns `{ inserted, updated, deleted }` instead of a bare number |
| `POST /sql-data-api/{c}/delete-from/{table}` | `POST /api/v1/connections/{c}/delete/{table}`; returns `{ inserted, updated, deleted }` |
| `POST /api/security/authenticate` | Removed |

The query, save and execute bodies, the table format of results, the filter syntax and the `dt(...)`
date marker are unchanged.

### Access levels

| Data Studio | SQL Data API |
| --- | --- |
| Read access to a connection's objects | `Read` |
| Write access | `Write` |
| Schema Admin | `Admin` |

Per-table permissions do not exist here: a key with `Read` on a connection can read everything the
connection's database login can. Where Data Studio restricted individual tables, restrict the
database login, or define several connections to the same database with different logins.

## Client packages

| Package | Old generation | New generation |
| --- | --- | --- |
| npm `sql-data-api` | 0.5.x | 1.x |
| PyPI `SqlDataApi` | 0.1.x | 1.x (import name `sql_data_api`) |
| NuGet `FalconSoft.SqlDataApi.Client` | 1.0.x | a new major version |

The old packages keep working against Data Studio. Upgrade a caller when the server it talks to is
this one.

### JavaScript

```diff
- import { setBaseUrl, authenticate, sqlDataApi } from 'sql-data-api';
- setBaseUrl('https://datastudio.example.com');
- await authenticate(user, password);           // or setUserAccessToken(token)
+ import { setBaseUrl, setApiKey, sqlDataApi } from 'sql-data-api';
+ setBaseUrl('https://sql-data-api.example.com');
+ setApiKey(process.env.SQLDATAAPI_KEY);

  const rows = await sqlDataApi('sales').query('dbo.Customers', 'id, name');   // unchanged
```

- Removed: `authenticate`, `setBearerToken`, `setUserAccessToken`, and the `bearerToken` /
  `userAccessToken` options. Added: `setApiKey` and the `apiKey` option.
- Query, save, update, delete and execute methods keep their names, arguments and results.
- Failures are thrown as `SqlDataApiError` (an `Error`) with `status` and `code`.
- New: `getConnections`, `sqlExecuteScript`, `dbObjects`, `dbObject`.

### Python

The client was rewritten: an instance per connection instead of module-level state, TLS verification
always on, the key in a header.

```diff
- from SqlDataApi import SqlDataApi
- SqlDataApi.set_api_url(url); SqlDataApi.set_authentication(access_token)
- rows = SqlDataApi('sales').run_query_to_array('dbo.Customers', select='id, name', filter='country = @c', filter_params={'c': 'UK'})
+ from sql_data_api import SqlDataApi
+ sales = SqlDataApi(url, 'sales', api_key=key)
+ rows = sales.query('dbo.Customers', 'id, name', filter='country = @c', params={'c': 'UK'})
```

| Old | New |
| --- | --- |
| `run_query_to_array(table, select=, filter=, filter_params=, ...)` | `query(table, select, filter=, params=, ...)` |
| `save_array` | `save` |
| `execute_sp_to_array` | `sql_execute` |

### .NET

The client was rewritten on `HttpClient`: async, instance-based, no static state.

```diff
- SqlDataApi.SetBaseUrl(url); SqlDataApi.SetAuthentication(user, password);
- var rows = SqlDataApi.Create("sales").Table("dbo.Customers").Select("id, name").Filter("country = @c", new { c = "UK" }).RunQuery<Customer>();
+ using var client = new SqlDataApiClient(url, apiKey);
+ var rows = await client.Connection("sales").QueryAsync<Customer>("dbo.Customers",
+     new SqlQuery { Select = "id, name", Filter = "country = @c", Parameters = new { c = "UK" } });
```

| Old | New |
| --- | --- |
| `RunQuery<T>()` | `QueryAsync<T>(table, SqlQuery)` |
| `Save` / `AppendData` / `BulkInsert` | `SaveAsync(table, items, new SaveOptions { Method = ... })` |
| `SaveWithAutoId` | `SaveWithAutoIdAsync` |

## Migrating FALCON Data Studio itself

The intended end state: Data Studio is a consumer of this project and contains no copy of it.

1. **Server.** Deploy a SQL Data API server next to Data Studio. Create one API key per consumer
   (Data Studio's backend, the Excel add-in's backend, ...).
2. **Connections.** Move the definitions of the connections that are used through the data API from
   Data Studio's metadata database into the server's configuration or connections file. Secrets have
   to be re-entered: they are encrypted with a different key and cannot be copied.
3. **Authorisation.** Data Studio keeps its own users and permissions. The practical bridge is for
   Data Studio's backend to call SQL Data API on behalf of its users with a key per access level,
   and to keep enforcing its per-user and per-object rules itself. Browsers should not hold keys.
4. **Front end.** Upgrade `sql-data-api` to 1.x and point it at a Data Studio backend route that
   forwards to the server and adds the key (or, for internal deployments, directly at the server).
5. **Engine.** Replace the project references to `Falcon.SqlData.Api-Libs` with the engine built from
   this repository once it is available as packages, then delete the copy.
6. **Retire.** Remove Data Studio's `sql-data-api` controllers and the standalone client
   repositories once nothing depends on them.

None of these steps has been carried out yet; the existing repositories were left untouched.

### Engine differences to be aware of

The engine here was copied from Data Studio and then changed in a few places. When Data Studio moves
to this engine it gets these changes too:

- **SQL Server `bit` columns in bulk insert.** `1` / `0` / `true` / `false` values for a `bit`
  column are converted to booleans before `SqlBulkCopy`; previously bulk insert into a table with a
  `bit` column failed with a conversion error.
- **Dates from clients no longer depend on the server's time zone or culture.** A value such as
  `dt(2024-01-15T10:30:00.000Z)` (what the JavaScript client sends for a local 10:30) used to be
  converted to the server's local time; it is now stored as 10:30 wherever the server runs. Values
  with an explicit offset are normalised to UTC. Date text is parsed with the invariant culture.
- **Wording.** Messages that said "Schema Admin access" say "Admin access".
