# Querying: fields, filters, joins

A query names a table or view and optionally says which fields, which rows, in what order. The
parts are small expressions, not SQL statements: the server parses them and writes the SQL for the
connection's database.

```http
POST /api/v1/connections/sales/query/orders
```

```json
{
  "mainTableAlias": "o",
  "select": "groupBy|c.name, sum(o.amount) as total",
  "tablesJoin": [
    { "joinType": "InnerJoin", "tableName": "customers", "tableAlias": "c", "joinCondition": "c.id = o.customer_id" }
  ],
  "filterString": "o.created_on >= @since and c.country in ('UK', 'IE')",
  "filterParameters": { "since": "dt(2024-01-01)" },
  "orderBy": "total desc",
  "top": 20,
  "skip": 0
}
```

The client libraries build this body for you; the syntax of the parts is the same everywhere.

## Fields (`select`)

A comma-separated list. Omitted or empty means all columns of the main table.

| Form | Example |
| --- | --- |
| Columns | `id, name` |
| With a table alias | `c.name, o.amount` |
| With an output name | `name as customer_name` |
| Expressions | `price * quantity as value`, `upper(name)` |
| Aggregates | `count(*) as n, sum(amount) as total` |
| Grouping | `groupBy|country, count(*) as n, sum(amount) as total` |

An aggregated query groups by the fields that carry the `groupBy|` prefix. The `as` before an output
name is optional.

## Filters (`filterString`)

One or more conditions joined with `and` / `or`. `and` binds tighter than `or`, as in SQL; use
parentheses to group: `status = 'open' and (priority > 3 or owner is null)`.

| Operator | Example |
| --- | --- |
| `=`, `!=` or `<>`, `>`, `>=`, `<`, `<=` | `amount >= 100` |
| `like`, `not like` | `name like 'A%'` |
| `in`, `not in` | `country in ('UK', 'IE')`, `id not in (1, 3, 5)` |
| `is null`, `is not null` | `closed_on is null` |
| `between [from, to]` | `quantity between [2, 10]`, `created_on between [2024-01-01, 2024-02-01]` |

The left side of a condition can be an expression: `upper(name) = 'ALICE'`,
`(first + ' ' + last) = 'John Doe'`, `year(created_on) = 2024`.

`between` includes its lower bound. The upper bound is included for numbers and excluded for
everything else, so that a date range `[2024-01-01, 2024-02-01]` is exactly January whatever the
precision of the column.

### Parameters

Write `@name` in the filter and put the value in `filterParameters`:

```json
{ "filterString": "country = @country and amount > @min", "filterParameters": { "country": "UK", "min": 100 } }
```

Always use parameters for values that come from users or other systems. Literal values in the
filter text are bound as parameters by the server too, but composing filter text from input is how
logic errors happen (a value containing ` or ` changes the meaning of *your* filter, even though it
cannot escape into SQL).

A list parameter works with `in`: `"id in @ids"` with `{ "ids": [1, 2, 3] }`.

### Dates

In JSON, a date parameter is written `"dt(2024-01-15)"` or `"dt(2024-01-15T10:30:00)"` so that it is
bound as a date and not as text. The client libraries do this for the native date types of their
language. Dates are wall-clock values: no time zone conversion happens on the way in or out. A value
with an explicit offset (`dt(2024-01-15T12:30:00+02:00)`) is normalised to UTC.

## Ordering and paging

- `orderBy`: `name`, `amount desc, name`, also expressions and output names of the select list.
- `top`: the most rows to return.
- `skip`: rows to skip first; give an `orderBy` so that pages are stable.

## Joins (`tablesJoin`)

Each join names a table or view of the same connection, an alias, a type (`InnerJoin`, `LeftJoin`,
`RightJoin`, `FullJoin`) and a condition. Give the main table an alias with `mainTableAlias` (the
client libraries take it from `"orders o"`).

## What expressions can contain

At `Read` and `Write` access, expressions are compiled from a restricted grammar:

- column references, optionally qualified with an alias; quote unusual names as `[Order Date]` or `"Order Date"`
- numbers, strings in single quotes, `null`, `true`, `false`
- arithmetic, comparison and string concatenation operators; `case when ... then ... else ... end`
- `cast(x as <type>)` for the common scalar types
- these functions:

| Group | Functions |
| --- | --- |
| Aggregates | `count` `sum` `avg` `min` `max` `stdev` `var` `string_agg` and their variants |
| Window | `row_number` `rank` `dense_rank` `ntile` `lag` `lead` `first_value` `last_value` |
| Text | `len` `length` `upper` `lower` `trim` `ltrim` `rtrim` `substring` `left` `right` `replace` `charindex` `concat` `concat_ws` `reverse` `format` ... |
| Null handling | `isnull` `coalesce` `nullif` `iif` `choose` `greatest` `least` |
| Numbers | `abs` `round` `floor` `ceiling` `sign` `power` `sqrt` `exp` `log` `mod` ... |
| Dates | `getdate` `now` `year` `month` `day` `dateadd` `datediff` `datepart` `date_trunc` `date_part` `eomonth` ... |
| JSON | `json_value` `json_query` `isjson` `json_extract_path_text` |

Function names are passed to the database as they are, so use the ones your database has
(`len` on SQL Server, `length` on PostgreSQL).

Not accepted, by design: sub-queries, statements, `;`, comments, system functions, and anything not
on the list. The refusal says which part was not accepted. A caller that needs more has two routes:
a view or stored procedure created by an administrator, or `Admin` access.

With `Admin` access these restrictions do not apply: expressions are passed through as written.

## The result

```json
{
  "resultType": "Table",
  "table": {
    "fieldNames": ["name", "total"],
    "fieldDataTypes": ["String", "FloatNumber"],
    "rows": [["Alice", 155.5], ["Bob", 990.0]]
  }
}
```

`fieldDataTypes` is one of `String`, `LargeString`, `WholeNumber`, `BigIntNumber`, `FloatNumber`,
`DateTime`, `Date`, `Boolean`. Add `?$output=items` to get `"items": [ { "name": "Alice", "total": 155.5 }, ... ]`
instead of a table; the table form is smaller and is what the client libraries use.

## Simple queries with GET

For quick reads without parameters or joins:

```
GET /api/v1/connections/sales/query/customers?$select=id,name&$filter=country = 'UK'&$orderBy=name&$top=10
```

(URL-encode the values.)
