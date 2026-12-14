# SqlDataApi (Python client)

The Python client of [SQL Data API](https://github.com/FalconSoft/sql-data-api): query, save and run SQL
against the databases a SQL Data API server exposes, without writing HTTP by hand.

- No dependencies outside the standard library; Python 3.9+.
- TLS certificates are always verified.
- The API key travels in the `Authorization` header, never in a URL.

> Version 1 talks to SQL Data API server v1 (`/api/v1`) and is a rewrite: the import name is now
> `sql_data_api` and the methods changed. It does not work with the API that was built into
> FALCON Data Studio; use `SqlDataApi` 0.1.x for that.

## Install

```
pip install SqlDataApi
```

## Connect

A client is bound to a server, one of the server's connections, and an API key.

```python
import os
from sql_data_api import SqlDataApi

api = SqlDataApi("https://sql-data-api.example.com", "sales", api_key=os.environ["SQLDATAAPI_KEY"])

customers = api.query("dbo.Customers", "id, name", filter="country = @c", params={"c": "UK"}, top=10)
```

What a key may do is decided by the server, per connection:

| Access | Allows |
| --- | --- |
| `Read` | `query`, `query_to_table`, `db_objects`, `db_object` |
| `Write` | + `save`, `save_with_auto_id`, `update_data`, `delete`, `delete_from`, stored procedures |
| `Admin` | + SQL text with `sql_execute*` and `sql_execute_script` |

Leave `api_key` out for a connection the server opened for anonymous reading.

`get_connections(base_url, api_key)` lists the connections a key can use and the access it has on each.

## Query

```python
rows = api.query(
    "dbo.Orders o",                                   # table or view, optionally with an alias
    "groupBy|c.name, sum(o.amount) as total",         # fields; a list works too; everything when omitted
    filter="o.created_on >= @since and c.country = @country",
    params={"since": date(2024, 1, 1), "country": "UK"},
    joins=[("inner", "dbo.Customers c", "c.id = o.customer_id")],   # inner, left, right, full
    order_by="total desc",
    top=20,
    skip=0,
)
```

Prefix a field with `groupBy|` to group by it in an aggregated query.

`query` returns a list of dictionaries; `Date` and `DateTime` columns come back as `date` and `datetime`.
`query_to_table` takes the same arguments and returns the table as the server sent it:
`{"fieldNames": [...], "fieldDataTypes": [...], "rows": [[...], ...]}` - handy for `pandas.DataFrame(table["rows"], columns=table["fieldNames"])`.

Filters, fields and ordering are expressions, not SQL: the server parses them and refuses sub-queries
and statements. Always pass values as parameters (`@name`), never by formatting them into the filter.

## Save

```python
status = api.save("dbo.Customers", [
    {"id": 1, "name": "Alice", "country": "UK"},
    {"id": 2, "name": "Bob", "country": "DE"},
])
print(status.inserted, status.updated, status.deleted)
```

| Call | What it does |
| --- | --- |
| `save(table, items)` | Merge: inserts new rows, updates existing ones by primary key |
| `save(table, items, items_to_delete=[{"id": 3}])` | The same, and deletes rows by key |
| `save(table, items, method="Append")` | Inserts |
| `save(table, items, method="BulkInsert")` | Inserts with the database's bulk loader |
| `save(table, items, primary_keys=["code"])` | Merge on a table without a primary key |
| `save_with_auto_id(table, item)` | Inserts one row and returns the generated identity value |
| `update_data(table, {"status": "closed"}, "id = @id", {"id": 7})` | Updates the rows a filter selects; returns the count |
| `delete(table, [{"id": 7}])` | Deletes rows by key; returns the count |
| `delete_from(table, "created_on < @d", {"d": date(2020, 1, 1)})` | Deletes the rows a filter selects; returns the count |

Large lists are sent in batches (`batch_size=10000` rows by default); `on_batch(rows_sent, status)` reports progress.

## Execute

```python
# SQL text needs Admin access
rows = api.sql_execute("select top 10 * from dbo.Orders where country = @c", {"c": "UK"})

# a name without white space is a stored procedure; it needs Write access
rows = api.sql_execute("dbo.MonthlyReport", {"year": 2024})

# every result set, the server's message and output parameters
result = api.sql_execute_multiple("dbo.Totals", {"year": 2024}, param_directions={"total": "Output"})
result.result_sets, result.message, result.output_parameters

# a script, batch by batch (GO separates batches on SQL Server); a failing batch does not raise
outcome = api.sql_execute_script("create table dbo.Notes (id int primary key)\nGO\ninsert into dbo.Notes values (1)")
[batch["status"] for batch in outcome["batches"]]
```

## Metadata

```python
api.db_objects()                                        # tables, views, procedures, functions
api.db_object("dbo.Customers", ["fields", "primaryKeys"])   # also foreignKeys, indexes, parameters, sqlText
```

## Values

| Python | On the wire |
| --- | --- |
| `datetime`, `date` | wall-clock values; no time zone conversion is applied on either side |
| `Decimal` | a JSON number (converted with `float`) |
| `UUID` | text |
| `None` | `NULL` |

## Errors

A refused call raises `SqlDataApiError` with the HTTP `status` (0 when the server was not reached) and
the server's `code`:

```python
from sql_data_api import SqlDataApiError

try:
    api.save("dbo.Customers", rows)
except SqlDataApiError as error:
    print(error.status, error.code, error)      # 403 access_denied This needs Write access ...
```

| `code` | `status` | Meaning |
| --- | --- | --- |
| `invalid_request` | 400 | The request is malformed, or names something that cannot be used |
| `unauthorized` | 401 | No API key, or a key the server does not know |
| `access_denied` | 403 | The key's access level is too low for this operation |
| `not_found` | 404 | The connection or database object does not exist, or the key has no access to it |
| `conflict` | 409 | The server's configuration does not allow the operation |
| `database_error` | 400 | The database rejected the statement |
| `database_unavailable` | 502, 504 | The server could not reach the database |
| `internal_error` | 500 | An unexpected server error |
| `network_error` | 0 | The server itself could not be reached |

## Custom transport

The HTTP layer is one function, `Transport = Callable[[Request], Response]`. Pass your own as
`transport=` to add retries, logging or a proxy, or to test code that uses the client:

```python
from sql_data_api import Request, Response, SqlDataApi

def fake(request: Request) -> Response:
    return Response(200, {"table": {"fieldNames": ["id"], "rows": [[1]]}})

assert SqlDataApi("http://test", "db", transport=fake).query("t") == [{"id": 1}]
```

## Development

```
pip install -e ".[dev]"
python -m pytest                       # unit tests; the integration tests are skipped
python -m pytest tests/integration     # the client conformance scenario, needs the SQLDATAAPI_* variables
```

The conformance scenario is the one every SQL Data API client has to pass; see
[contracts/README.md](../../contracts/README.md). `contracts/conformance/run.ps1` starts a server and runs it for all clients.

## License

MIT (c) FalconSoft Ltd.
