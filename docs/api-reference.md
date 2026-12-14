# API reference

Base path: `/api/v1`. Requests and responses are JSON (`camelCase`). The machine-readable version of
this page is [contracts/openapi.json](../contracts/openapi.json), also served at `/openapi/v1.json`.

- [Conventions](#conventions)
- [Server](#server)
- [Connections](#connections)
- [Query](#query)
- [Save](#save)
- [Execute](#execute)
- [Metadata](#metadata)
- [Errors](#errors)

## Conventions

**Authentication.** `Authorization: Bearer <key>` or `X-API-Key: <key>`. See [security.md](security.md).

**Access.** Each route needs an access level on the connection in its path: Read, Write or Admin.

**Names in paths.** `{connection}` is a connection name. `{table}` and `{object}` are database object
names, with or without a schema (`customers`, `dbo.Customers`); URL-encode them.

**Tables on the wire.** Rows travel as a table, not as a list of objects:

```json
{ "fieldNames": ["id", "name"], "fieldDataTypes": ["WholeNumber", "String"], "rows": [[1, "Alice"], [2, "Bob"]] }
```

`fieldDataTypes` appears in responses: `String`, `LargeString`, `WholeNumber`, `BigIntNumber`,
`FloatNumber`, `DateTime`, `Date`, `Boolean`.

**Dates.** In result rows: `"2024-01-15T10:30:00"`. In rows you send: the same form, or a date only.
In parameters: `"dt(2024-01-15T10:30:00)"`, so the value is bound as a date. Dates are wall-clock
values; no time zone conversion is applied.

**`$output`.** Routes that return rows accept `?$output=items` to return `"items": [ {...}, ... ]`
instead of `"table"`.

## Server

### `GET /health`

No key needed. Does not touch any database.

```json
{ "status": "ok", "version": "1.0.0" }
```

### `GET /openapi/v1.json`

The OpenAPI 3.1 description of the API.

## Connections

### `GET /connections`

The connections the key can use, with its access on each. Any valid key (or none, when some
connection allows anonymous reading).

```json
[ { "name": "sales", "type": "PostgreSql", "description": "Sales database", "access": "Write" } ]
```

### Managing saved connections

These need a key with `ManageConnections`, and a server configured with a `ConnectionsFile`
(see [configuration.md](configuration.md#saved-connections-optional)). Connections that come from
the server's configuration can be read and tested but not changed.

| Route | Does |
| --- | --- |
| `GET /connections/{connection}` | The settings, without secrets: `hasPassword` / `hasConnectionString` say whether one is stored |
| `PUT /connections/{connection}` | Creates or replaces a saved connection |
| `DELETE /connections/{connection}` | Deletes a saved connection (`204`) |
| `POST /connections/{connection}/test` | Opens the connection. With a body, tests those settings instead of the saved ones. |

Body of `PUT` and `test`:

```json
{
  "type": "PostgreSql",
  "description": "Sales database",
  "server": "db.internal:5432",
  "database": "sales",
  "user": "sales_app",
  "password": "...",
  "options": "SSL Mode=Require",
  "anonymousAccess": "None"
}
```

`connectionString` can be given instead of `server` / `database` / `user` / `password`. On `PUT`,
a `null` password keeps the stored one.

Result of `test`: `{ "ok": true, "serverTime": "2024-01-15T10:30:00", "error": null }`.

## Query

### `POST /connections/{connection}/query/{table}` — Read

```json
{
  "select": "c.id, c.name",
  "filterString": "c.country = @country",
  "filterParameters": { "country": "UK" },
  "orderBy": "c.name",
  "top": 50,
  "skip": 0,
  "mainTableAlias": "c",
  "tablesJoin": [
    { "joinType": "LeftJoin", "tableName": "orders", "tableAlias": "o", "joinCondition": "o.customer_id = c.id" }
  ]
}
```

Every property is optional; `{}` returns the whole table. The syntax of the parts is described in
[querying.md](querying.md).

Response:

```json
{
  "resultType": "Table",
  "table": { "fieldNames": ["id", "name"], "fieldDataTypes": ["WholeNumber", "String"], "rows": [[1, "Alice"]] },
  "fields": [ { "fieldName": "id", "dataType": "WholeNumber" }, { "fieldName": "name", "dataType": "String" } ]
}
```

### `GET /connections/{connection}/query/{table}` — Read

The same without parameters and joins, in the query string: `$select`, `$filter`, `$orderBy`,
`$top`, `$skip`, `$output`.

## Save

All of these need Write access and answer with counts:

```json
{ "inserted": 2, "updated": 1, "deleted": 0 }
```

### `POST /connections/{connection}/save/{table}`

Merge by key: rows whose key exists are updated, the others are inserted.

```json
{
  "tableData": { "fieldNames": ["id", "name", "country"], "rows": [[1, "Alice", "UK"], [2, "Bob", "DE"]] },
  "itemsToDelete": [ { "id": 7 } ],
  "primaryKeys": ["id"]
}
```

- `tableData`: the rows. Columns not listed are left as they are on update.
- `itemsToDelete` (optional): rows to delete by key; only the key fields are needed. Can be sent
  without `tableData`.
- `primaryKeys` (optional): the key fields, for a table without a primary key. A table with neither
  cannot be merged.

### `POST /connections/{connection}/append/{table}`

Inserts the rows of `tableData`.

### `POST /connections/{connection}/bulk-insert/{table}`

Inserts the rows of `tableData` with the database's bulk loader (`SqlBulkCopy`, `COPY`). The fastest
way to load many rows; constraints still apply.

### `POST /connections/{connection}/save-item/{table}`

Saves one row, given as an object, and returns the identity value the database generated:

```json
{ "name": "Alice", "country": "UK" }
```

```json
{ "id": 42 }
```

### `POST /connections/{connection}/update/{table}`

Sets columns on the rows a filter selects. The filter is required.

```json
{
  "updateProperties": { "status": "closed" },
  "filter": { "filterString": "id = @id", "filterParameters": { "id": 7 } }
}
```

### `POST /connections/{connection}/delete/{table}`

Deletes the rows a filter selects. The filter is required.

```json
{ "filterString": "created_on < @d", "filterParameters": { "d": "dt(2020-01-01)" } }
```

## Execute

### `POST /connections/{connection}/execute` — Write (procedure) or Admin (SQL)

```json
{
  "commandType": "StoredProcedure",
  "sql": "dbo.MonthlyReport",
  "params": { "year": 2024, "total": null },
  "paramDirections": { "total": "Output" }
}
```

- `commandType`: `StoredProcedure` calls the procedure named in `sql` and needs Write access;
  `Text` runs `sql` as a statement and needs Admin access.
- `params`: parameter values; reference them in SQL text as `@name`.
- `paramDirections` (optional): `Input` (default), `Output`, `InputOutput` or `ReturnValue` per parameter.

Response: the first result set as in a query, plus

```json
{
  "additionalResultSets": [ { "table": { } } ],
  "message": "3 records affected.",
  "outputParameters": { "total": 1250.5 }
}
```

### `POST /connections/{connection}/execute-script` — Admin

Runs a script batch by batch. On SQL Server, `GO` on its own line separates batches.

```json
{ "sql": "create table notes (id int primary key)\nGO\ninsert into notes values (1)", "params": null }
```

A failing batch is not an HTTP error: the response reports every batch.

```json
{
  "batches": [
    { "index": 0, "iteration": 1, "startLine": 1, "endLine": 1, "status": "succeeded", "elapsedMs": 12,
      "resultSets": [], "messages": [] },
    { "index": 1, "iteration": 1, "startLine": 3, "endLine": 3, "status": "failed", "elapsedMs": 3,
      "resultSets": [], "messages": [ { "kind": "error", "text": "...", "line": 3, "number": 2627 } ] }
  ],
  "batchCount": 2, "succeeded": 1, "failed": 1, "cancelled": false, "elapsedMs": 15
}
```

`status` is `succeeded`, `failed`, `cancelled` or `skipped`; a message `kind` is `info`, `warning`,
`rowsAffected` or `error`.

## Metadata

### `GET /connections/{connection}/metadata` — Read

```json
[ { "schemaName": "dbo", "objectName": "Customers", "objectType": "Table" } ]
```

`objectType` is `Table`, `View`, `Procedure` or `Function`.

### `GET /connections/{connection}/metadata/{object}?include=...` — Read

`include` is a comma-separated list of the parts to load: `fields`, `primaryKeys`, `foreignKeys`,
`indexes`, `parameters`, `sqlText`.

```json
{
  "schemaName": "dbo", "objectName": "Customers", "objectType": "Table",
  "fields": [
    { "fieldName": "id", "dataType": "int", "size": null, "scale": null, "isNullable": false, "isIdentity": true, "ordinalPosition": 1 }
  ],
  "primaryKeys": [ { "name": "PK_Customers", "fieldName": "id" } ]
}
```

### Relationships and indexes — Read

| Route | Returns |
| --- | --- |
| `GET /connections/{connection}/metadata/{table}/relationships` | Foreign keys from and to the table |
| `GET /connections/{connection}/metadata/{table}/indexes` | The primary key, unique keys and indexes |

### Changing the schema — Admin

| Route | Does |
| --- | --- |
| `POST /connections/{connection}/metadata/{object}` | Creates or alters a table, view or stored procedure from a description like the one `GET` returns |
| `DELETE /connections/{connection}/metadata/{object}` | Drops the object |
| `POST /connections/{connection}/metadata/{table}/relationships` | Drops then creates foreign keys, in one transaction: `{ "drop": [...], "create": [...] }` |
| `POST /connections/{connection}/metadata/{table}/indexes` | Drops then creates indexes and unique keys, in one transaction |

The exact shapes are in the OpenAPI document. Relationship and index management is not available on
SAP ASE connections.

## Errors

Errors are [RFC 9457](https://www.rfc-editor.org/rfc/rfc9457) problem documents
(`Content-Type: application/problem+json`):

```json
{ "title": "Forbidden", "status": 403, "detail": "This needs Write access to connection 'sales'; you have Read.", "code": "access_denied" }
```

`code` is stable and meant for programs; `detail` is meant for people.

| `code` | Status | Meaning |
| --- | --- | --- |
| `invalid_request` | 400 | The request is malformed, or names something that cannot be used |
| `database_error` | 400 | The database rejected the statement (`detail` has its message) |
| `unauthorized` | 401 | No API key, or a key the server does not know. Carries `WWW-Authenticate: Bearer`. |
| `access_denied` | 403 | The key's access is too low for the operation, or an expression is not accepted at this level |
| `not_found` | 404 | The connection or object does not exist, or the key has no access to the connection |
| `conflict` | 409 | The server's configuration does not allow the operation |
| `cancelled` | 499 | The caller went away |
| `internal_error` | 500 | An unexpected error; the details are in the server's log |
| `database_unavailable` | 502, 504 | The database could not be reached, or did not answer in time |

A caller without a key gets `401` on a connection that does not allow anonymous reading, whether or
not the connection exists.
