# sql-data-api (JavaScript / TypeScript client)

The JavaScript and TypeScript client of [SQL Data API](../../README.md): query, save and run SQL against
the databases a SQL Data API server exposes, without writing HTTP by hand.

 - [Install](#install)
 - [Connect](#connect)
 - [API keys](#api-keys)
 - [Errors](#errors)
 - [Query Data From Sql Database](#query-tables-or-views)
    * [Query Examples](#query-examples)
    * [Fluent Query API](#fluent-query-api)
    * [Query To Table](#query-to-table)
 - [Save Data Into Sql Database](#saving-data)
    * [Save Array Of Object (Upsert(Merge) / Append / BulkInsert) ](#save-array-of-objects)
    * [Save With AutoId](#save-with-auto-id)
    * [Update](#update)
    * [Delete Array](#delete)
    * [Delete From](#delete-from)
 - [Sql Execute](#sql-execute)
    * [Multiple result sets](#multiple-result-sets)
    * [Scripts](#scripts)
 - [Connections and metadata](#connections-and-metadata)
 - [Dates and parameters](#dates-and-parameters)
 - [Table and date helpers](#table-and-date-helpers)
 - [DB type converter](#db-type-converter)
 - [Cancellation](#cancellation)
 - [HTTP helpers](#http-helpers)
 - [Custom transport](#custom-transport)
 - [All exports](#all-exports)
 - [Development](#development)
 - [License](#license)

## Install

```
npm install sql-data-api
```

The package has no runtime dependencies. Requests are sent with the platform's `fetch`, so it works in browsers
and in Node 18+ (for other environments see [Custom transport](#custom-transport)). TypeScript declarations are included.

> Version 1 of this package talks to SQL Data API server v1 (`/api/v1`). It does not work with the
> API that was built into FALCON Data Studio; use `sql-data-api@0.5` for that.

## Connect

A client is bound to a server (its base URL), one of the server's connections, and an API key.

```js
import { sqlDataApi } from 'sql-data-api';

const api = sqlDataApi('sales', {
  baseUrl: 'https://sql-data-api.example.com',
  apiKey: process.env.SQLDATAAPI_KEY,
});

const customers = await api.query('dbo.Customers', 'id, name', { filter: 'country = @c', filterParams: { c: 'UK' }, top: 10 });
```

Defaults for every `sqlDataApi(...)` call can be set once:

```js
import { setBaseUrl, setApiKey, sqlDataApi } from 'sql-data-api';

setBaseUrl('https://sql-data-api.example.com');
setApiKey(process.env.SQLDATAAPI_KEY);

const orders = await sqlDataApi('sales').query('dbo.Orders');
```

Values passed in the `config` argument win over the defaults. The class can also be constructed directly, which
ignores the defaults:

```js
import { SqlDataApi } from 'sql-data-api';

const api = new SqlDataApi('https://sql-data-api.example.com', 'sales', { apiKey: '...' });
```

The defaults are kept in the static fields `SqlDataApi.BaseUrl` and `SqlDataApi.ApiKey`.

## API keys

The server authenticates callers with API keys. The client sends the key in the `Authorization: Bearer <key>`
header of every request; it is never put in a URL or a request body.

What a key may do is decided by the server, per connection:

| Access | Allows |
| --- | --- |
| `Read` | `query`, `queryToTable`, metadata |
| `Write` | + `save`, `saveWithAutoId`, `updateData`, `delete`, `deleteFrom`, stored procedures |
| `Admin` | + SQL text with `sqlExecute*` and `sqlExecuteScript` |

A connection can also be opened by the server for anonymous reading; leave `apiKey` out for those.

An API key is a secret. Do not ship one in a web page that other people can open: anyone can read it there.
In a browser, call your own backend and keep the key on the server, or use a connection that allows anonymous
reading.

## Errors

A failed call throws a `SqlDataApiError`, which is an `Error` with two extra fields:

```js
import { SqlDataApiError } from 'sql-data-api';

try {
  await api.save('dbo.Customers', rows);
} catch (e) {
  if (e instanceof SqlDataApiError) {
    console.log(e.status);  // HTTP status, 0 when the server was not reached
    console.log(e.code);    // e.g. 'access_denied'
    console.log(e.message); // what the server said
  }
}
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


## Query tables or views

```js

// returns table as array of items
query<T extends object = ScalarObject>(tableOrViewName?: string, fieldsOrQuery?: string | SqlReadQueryInfo, queryInfoSettings?: SqlReadQueryInfo): Promise<T[]>;

// TypeScript: declare the row shape when you know it (it is a compile-time hint, not validated at runtime)
const [{ count }] = await sqlDataApi('connectionName')
    .query<{ count: number }>('someTableOrViewName', 'count(*) count');

// Query specification
export interface SqlReadQueryInfo {
    fields?: string;
    filter?: string;
    filterParams?: Record<string, ScalarType>;
    skip?: number;
    top?: number;
    orderBy?: string;
    mainTableAlias?: string;
    joins?: [JoinType, string, string, string?][];
}

```

SQL Data api allows you to safely and securely query data from SQL tables/views. And you can use SQL functions, rename SQL columns, aggregate (groupBy) and even join tables

There are several ways you can define a query to the SQL Database. But, eventually it comes down to the few properties you have to specify:

 - **tableName** - name of SQL table or view. Also, you can specify alias e.g. `myTable t`, then you have to list your fields as `t.Field1` etc
 - **fields** - a list of fields to select. If `fields` property is not provided, then all table fields will be returned. Kind of `select * from [tableName]`. Also, there are several other scenarios:
   * rename fields e.g. `Country CustomerCountry` or `cast(TransactionTime as Date) TransactionDate`
   * use SQL Functions e.g. `concat(FirstName, ' ', LastName) FullName`
   * aggregate (group by): `groupBy|Country, groupBy|City, sum(revenue) Revenue, count(*) Count`
 - **filter** - defines a filter expression e.g. `country = 'uk' and city = 'London'` or you can use parameters and have filter as `country = @country AND city = @city` and provide parameters as an object `{country: 'UK', city: 'London'}`. And you can use SQL functions as well:  e.g.: `cast(TransactionTime as Date) = '2021-11-21'`
 - **orderBy** - define a columns to sort e.g.: `OrderDate DESC, OrderId ASC`
 - **top** - specify the number of records to return.
 - **skip** - specify the number of records to skip (use together with `orderBy` and `top` for paging).
 - **join** - combine rows from two or more tables, based on a related column between them. You can define array `[JoinType, TableToJoin, JoinCondition, JoinCondition2?]` e.g.:  `['InnerJoin', 'Customers c', 'c.CustomerId = t.CustomerId']`. `JoinType` is one of `InnerJoin`, `LeftJoin`, `RightJoin`, `FullJoin`

### Query Examples

**A simple queries**

```js
import { sqlDataApi } from 'sql-data-api';

// returns all rows from the table
const allRows = await sqlDataApi('connectionName')
    .query('someTableOrViewName');

// returns two fields for all rows
const twoFields = await sqlDataApi('connectionName')
    .query('someTableOrViewName', 'Field1, Field2');

// returns two fields for UK
const twoFieldsForUk = await sqlDataApi('connectionName')
    .query('someTableOrViewName', {
        fields: "F1, f2",
        filter: "Country = @country",
        filterParams: {country: 'UK'},
        top: 1000,
        orderBy: "F2 DESC",
    });

```

#### SQL Functions

SQL Functions can be used in `fields` and `filter` properties

```js

const items = await sqlDataApi('connectionName')
    .query('someTableOrViewName', {
        fields: "cast(DateTimeField as Date) SomeDate, concat(FirstName, ' ', LastName) FullName",
        filter: "concat(FirstName, ' ', LastName) = @fullName",
        filterParams: {fullName: 'Adam Smith'}
    });

```
#### Aggregated query

Add `groupBy|` prefix to the field you want to `group by` and use aggregation functions e.g: sum, avg, count ...

```js
const aggData = await sqlDataApi('connectionName')
    .query('someTableOrViewName', {
        fields: 'groupBy|country, sum(revenue) revenue'
    });

```

or with the same result

```js
const aggData = await sqlDataApi('connectionName')
    .query(
        'someTableOrViewName',
        'groupBy|country, sum(revenue) revenue'
    );
```

#### Joins

```js
const orders = await sqlDataApi('connectionName')
    .query('Orders o', {
        fields: 'o.OrderId, o.OrderDate, c.CustomerName',
        joins: [
            ['InnerJoin', 'Customers c', 'c.CustomerId = o.CustomerId']
        ]
    });
```

### Fluent Query API

The same query can be built step by step. Every builder method returns the same `SqlDataApi` instance,
and `query()` sends the request and resets the builder.

```js
const ukOrders = await sqlDataApi('connectionName')
    .table('Orders o')
    .select('o.OrderId, o.OrderDate, c.CustomerName')
    .innerJoin('Customers c', 'c.CustomerId = o.CustomerId')
    .filter('c.Country = @country', { country: 'UK' })
    .andFilter('o.OrderDate >= @from', { from: new Date(2024, 0, 1) })
    .orderBy('o.OrderDate DESC')
    .top(100)
    .query();
```

Builder methods:

 - `table(name)` - table or view (with optional alias)
 - `select(fields)`
 - `filter(filter, filterParams?)` - replaces the filter
 - `andFilter(filter, filterParams?)` - appends a condition with `AND` and merges parameters
 - `orderBy(orderBy)`
 - `top(top)`
 - `innerJoin(table, condition)`, `leftJoin(table, condition)`, `rightJoin(table, condition)`, `join(joinType, table, condition, condition2?)`

### Query To Table

`queryToTable` takes the same arguments as `query` but returns the raw table (`{ fieldNames, fieldDataTypes, rows }`)
instead of an array of objects. This is cheaper for large result sets.

```js
queryToTable(tableOrViewName: string, fieldsOrQuery?: string | SqlReadQueryInfo, queryInfoSettings?: SqlReadQueryInfo): Promise<Table<PrimitiveType>>;

const table = await sqlDataApi('connectionName')
    .queryToTable('Orders', { fields: 'OrderId, OrderDate', top: 1000 });
// table.fieldNames -> ['OrderId', 'OrderDate'], table.rows -> [[1, '2024-03-05'], ...]
```

Unlike `query`, it does not use the fluent builder state, and date columns stay as strings. Use [`fromTable`](#table-and-date-helpers) to convert the table to objects later.

## Saving Data

### Save array of objects

Upsert(Merge), Append or BulkInsert an array of items into the table based on save options
If third parameter is an array, it will delete records from the table. Only Key Fields must be provided

```js
save(
    tableName: string,
    items: ScalarObject[],
    itemsToDeleteOrSaveOptions?: Record<string, unknown>[] | SqlSaveOptions,
    saveOptions?: SqlSaveOptions
): Promise<SqlSaveStatus>;

/**
 * Sql Save operation config
 */
export interface SqlSaveOptions {
  /**
   * save types
   */
  method: "Merge" | "Append" | "BulkInsert";

  /**
   * a batch size for optimization point
   */
  batchSize?: number;
  /**
   * Define a primary key that should be used. Normally primary keys are taken from the table,
   * Use this property only if you want to upsert (merge) data on some other fields
   */
  primaryKeys?: string[];

  /**
   * Report progress on batch saving
   */
  batchProgressFunc?: (processedCount: number, status: SqlSaveStatus) => void;
}

/**
 * Sql Save result. When data is saved in several batches the numbers are summed up
 */
export interface SqlSaveStatus {
  inserted: number;
  updated: number;
  deleted: number;
}
```

Items are sent in batches of `batchSize` rows (default 10000) or ~1.5 MB of JSON, whichever comes first.
`batchProgressFunc` is called after every batch with the number of rows processed so far.

**a simple save (upsert) example**

```js
const status = await sqlDataApi('someConnection')
    .save('someTable', arrayOfItems)
```

**append with progress reporting**

```js
await sqlDataApi('someConnection')
    .save('someTable', arrayOfItems, {
        method: 'Append',
        batchSize: 5000,
        batchProgressFunc: (processed, status) => console.log(processed, status)
    })
```

**upsert and delete in one call**

```js
await sqlDataApi('someConnection')
    .save('someTable', itemsToUpsert, [{ id: 10 }, { id: 11 }])
```


### Save With Auto Id

Saves a single record into the database and returns autogenerated ID field value.
SQL Table should have Auto Identity on one of the fields

```js
const person = {
    name: 'Adam'
}

// table peopleTable should have Identity column
person.id = await sqlDataApi('someConnection')
    .saveWithAutoId('peopleTable', person);

console.log(person)
```

### Update

Updates data in the table based on filter parameter and returns number of rows affected

```js
  /**
   * Updates data in the table based on filter parameters
   * @returns Number of rows affected
   */
  async updateData(
    tableName: string,
    updateData: Record<string, ScalarType>,
    filter?: string,
    filterParams?: Record<string, ScalarType>
  ): Promise<number>

  const affected = await sqlDataApi('someConnection')
    .updateData('Customers', { Status: 'Active' }, 'Country = @country', { country: 'UK' });
```

### Delete

Deletes rows from the table based on a primary keys. Only key fields have to be provided

```js
  /**
   * Deletes rows from the table. Only key fields have to be provided
   * @returns success
   */
  async delete(
    tableName: string,
    items: Record<string, ScalarType>[]
  ): Promise<boolean>

  await sqlDataApi('someConnection')
    .delete('Customers', [{ CustomerId: 10 }, { CustomerId: 11 }]);
```


### Delete From

Delete records from the table based on filter criteria

```js
  /**
   * Delete records from the table based on filter criteria
   * @returns Number of rows affected
   */
  async deleteFrom(
    tableName: string,
    filter?: string,
    filterParams?: Record<string, ScalarType>
  ): Promise<number>

  const deleted = await sqlDataApi('someConnection')
    .deleteFrom('Customers', 'Country = @country', { country: 'UK' });
```

## SQL Execute

Executes a SQL statement or a stored procedure in the server and returns either raw response or an array of objects.
If `sql` contains no whitespace it is treated as a stored procedure name, otherwise as a SQL text.

Calling a stored procedure needs `Write` access to the connection; SQL text needs `Admin` access.

```js
  /**
   * Executes a SQL Query or stored procedure with parameters
   * @returns Raw result (SqlQueryResponse) with a table in it
   */
  async sqlExecuteRaw(
    sql: string,
    params?: ScalarObject,
    paramDirections?: Record<string, string>
  ): Promise<SqlQueryResponse>

  /**
   * Executes a SQL Query or stored procedure with parameters
   * @returns the first result set as an array of objects
   */
  async sqlExecute<T extends object = ScalarObject>(
    sql: string,
    params?: ScalarObject
  ): Promise<T[]>

  const rows = await sqlDataApi('myConnection')
    .sqlExecute('SELECT * FROM Orders WHERE Country = @country', { country: 'UK' });
```

`sqlExecuteRaw` returns the untouched server response:

```js
export interface SqlQueryResponse {
  resultType: "Table" | "Items";
  table?: TableDto;               // first result set as a table ({ fieldNames, fieldDataTypes, rows })
  items?: PrimitivesObject[];     // first result set as objects, when the server answered with items
  fields?: SqlResultFieldInfo[];  // column metadata
  additionalResultSets?: SqlResultSet[];
  message?: string;               // e.g. "3 records affected."
  outputParameters?: Record<string, any>;
}
```

Stored procedure output parameters can be requested with `paramDirections` (e.g. `{ total: 'Output' }`) and are returned in `outputParameters`.

### Multiple result sets

A script with several `SELECT` statements (or a stored procedure that returns several result sets) can be executed with `sqlExecuteMultiple`. Every result set comes back as an array of objects, in the order the database returned them. Statements that do not return rows (`UPDATE`, `DELETE`) are not included; their row counts are reported in `message`.

```js
  async sqlExecuteMultiple(
    sql: string,
    params?: ScalarObject,
    paramDirections?: Record<string, string>
  ): Promise<SqlExecuteResult>

  export interface SqlExecuteResult {
    resultSets: ScalarObject[][];
    message?: string;
    outputParameters?: Record<string, any>;
  }

  const { resultSets, message } = await sqlDataApi('myConnection')
    .sqlExecuteMultiple('SELECT * FROM Orders; SELECT * FROM Customers');
  // resultSets[0] -> orders, resultSets[1] -> customers
```

`sqlExecuteRaw` exposes the same data untouched: the first result set in `table`, the rest in `additionalResultSets`.

### Scripts

`sqlExecuteScript` runs a script of several batches (separated by `GO` lines on SQL Server) and reports every
batch: its result sets, the messages the database printed and the number of rows it affected. It needs `Admin` access.

```js
  async sqlExecuteScript(sql: string, params?: ScalarObject): Promise<SqlScriptResult>

  const result = await sqlDataApi('myConnection').sqlExecuteScript(`
    create table dbo.Notes (id int primary key, note nvarchar(200))
    GO
    insert into dbo.Notes values (1, 'first')
  `);
```

## Connections and metadata

```js
import { getConnections, sqlDataApi } from 'sql-data-api';

// the connections this key can use, with the access level it has on each
const connections = await getConnections();           // [{ name, type, description, access }]

const api = sqlDataApi('myConnection');
const objects = await api.dbObjects();                // tables, views, procedures and functions
const table = await api.dbObject('dbo.Customers', ['fields', 'primaryKeys']);
```

`dbObject(name, include?)` returns one object's description. `include` picks the parts to load:
`fields`, `primaryKeys`, `foreignKeys`, `indexes`, `parameters`, `sqlText`.

## Dates and parameters

JavaScript `Date` values can be used anywhere parameters or items are sent (`filterParams`, `save` items, `updateData`, `sqlExecute` params).
They are encoded for the server automatically, so there is no need to format dates as strings.

## Table and date helpers

The helpers the library uses internally are exported as well, together with their types, so they can be used
in any project that installs this package.

```js
import { fromTable, toTable, dateToString, parseDatetimeOrNull, parseNumberOrNull } from 'sql-data-api';

// table -> array of objects (Date / DateTime columns become Date objects)
const table = await sqlDataApi('conn').queryToTable('dbo.Orders');
const items = fromTable(table);

// array of objects -> table ({ fieldNames, rows }); Date values become strings
const dto = toTable([{ id: 1, created: new Date() }]);

dateToString(new Date(2024, 2, 5));               // '2024-03-05'
dateToString(new Date(2024, 2, 5), 'dd/MM/yyyy'); // '05/03/2024'
parseDatetimeOrNull('25/12/2023');                // Date, or null when not a date
parseDatetimeOrNull('12/25/2023', 'MM/dd/yyyy');  // US dates need the format hint
parseNumberOrNull('1,234.5');                     // 1234.5
```

| Function | Description |
| --- | --- |
| `fromTable<T = ScalarObject>(rowsOrTable, fieldNames?, fieldDataTypes?): T[]` | Converts a table (or a plain array of rows) to an array of objects. Columns typed `Date` / `DateTime` are parsed into `Date` objects. Without field names they are generated as `Field0`, `Field1`... |
| `toTable(values: ScalarObject[]): TableDto` | Converts an array of objects to `{ fieldNames, rows }`. Field names are the union of all object keys; `Date` values are converted with `dateToString`. |
| `dateToString(date: Date, format?: string): string` | Formats a date using its local time. Without a format returns `yyyy-MM-dd` when there is no time part, otherwise `yyyy-MM-ddTHH:mm:ss.fffZ`. Formats: `dd/MM/yyyy`, `MM/dd/yyyy`, `dd/MM/yy`, `yyyyMMdd`, `MM-dd-yyyy`, `MM-dd-yy`, `dd-MM-yyyy`, `yyyy-MM-dd` (case-insensitive). |
| `parseDatetimeOrNull(value, format?): Date \| null` | Parses a string, a number (epoch ms) or a `Date`. Without a format it tries ISO (`yyyy-MM-dd...`) and then UK (`dd/MM/yyyy`, `dd-MMM-yy`). Format hints: `MM/dd/yy`, `dd/MM/yy`, `yyyy-MM`, `yyyyMM` and their `MMM` / dash variants. Dates are created in the local time zone. |
| `parseNumberOrNull(value): number \| null` | Parses a number from a string made only of digits, `.`, `,` and a leading `-`; anything else gives `null`. |

Types:

```ts
type PrimitiveType = string | number | bigint | boolean | null;
type ScalarType = PrimitiveType | Date;
type ScalarObject = Record<string, ScalarType>;         // may hold Date values
type PrimitivesObject = Record<string, PrimitiveType>;  // safe to send over the wire

enum DataTypeName { String, LargeString, WholeNumber, BigIntNumber, FloatNumber, DateTime, Date, Boolean }

interface Table<T> {
  fieldDataTypes?: DataTypeName[];
  fieldNames: string[];
  rows: T[][];
}
type TableDto = Table<PrimitiveType>;
```

## DB type converter

`dbTypeConverter()` maps between the generic `DataTypeName` and vendor specific SQL types
(enums `SQLDataTypes`, `PostgreSqlDataTypes` and `SybaseAseDataTypes`).

```js
import { dbTypeConverter, DataTypeName, SQLDataTypes } from 'sql-data-api';

const converter = dbTypeConverter();

converter.toDbType(DataTypeName.WholeNumber, 'PostgreSql');    // 'int'
converter.toDbType(DataTypeName.DateTime, 'SqlServer');        // 'datetime2'
converter.fromDbType(SQLDataTypes.NVARCHAR, 'SqlServer');      // 'String'
```

 - `toDbType(dataType, connectionType)` / `fromDbType(dbType, connectionType)` - `connectionType` is one of `SqlServer`, `SqlServerSchema`, `PostgreSql`, `SybaseAse` (type `DbConnectionType`); other connection types throw
 - `toSqlServerType(dataType)`, `toPostgreSqlType(dataType)`, `toSybaseAseSqlType(dataType)`
 - `fromSqlServerType(dbType)`, `fromPostgreSqlType(dbType)`, `fromSybaseAseSqlType(dbType)`

## Cancellation

Any http request can be cancelled with a standard `AbortSignal`.

```js
setAbortSignal(signal?: AbortSignal): SqlDataApi
```

The signal can be passed to the factory function, to the constructor, or set with the chaining method:

```js
const controller = new AbortController();

const api = sqlDataApi('connectionName', undefined, controller.signal);
// or
const api = sqlDataApi('connectionName').setAbortSignal(controller.signal);

const request = api.query('someTable');
controller.abort();

await request; // rejects with Error("Request cancelled")
```

For batched saves, aborting stops before the next batch is sent.

## HTTP helpers

The low-level request functions used by the library are exported too. They are plain helpers:
the URL must be absolute and no authentication is added for you.

```js
import { httpGet, httpGetText, httpPost, httpPut, httpDelete, httpRequest } from 'sql-data-api';

const data = await httpGet('https://example.com/api/items', {
    headers: { Authorization: 'Bearer ...' },
    signal: abortController.signal,
    timeout: 30000,
});
const text = await httpGetText('https://example.com/readme.txt');
const created = await httpPost('https://example.com/api/items', { name: 'A' });

// never throws: inspect the response yourself
const res = await httpRequest('POST', 'https://example.com/api/items', { name: 'A' });
if (!res.isOk) console.log(res.status, res.errorMessage);
```

 - `httpGet(url, config?)`, `httpGetText(url, config?)`, `httpPost(url, body, config?)`, `httpPut(url, body, config?)`, `httpDelete(url, body, config?)` - resolve with the response data (JSON is parsed, anything else is returned as text) and throw a `SqlDataApiError` with the server's message on failure
 - `httpRequest(method, url, body?, config?): Promise<ServerResponse>` - never rejects; returns `{ data, isOk, status, statusText, errorMessage? }` (`status` is `0` for network failures, timeouts and cancellation)
 - `config` - `headers`, `signal` (an `AbortSignal`), `timeout` in milliseconds; any other property is passed to `fetch` as a request option (`credentials`, `mode`, `cache`...)
 - object bodies are sent as JSON and `Content-Type: application/json` is added when a body is present and no content type was given

## Custom transport

By default every request is sent with the platform's `fetch` (browsers, Node 18+). When the library runs in an environment where plain HTTP
is not available or not wanted (for example inside a desktop host that talks to the server in-process),
the whole HTTP layer can be replaced with a single function:

```js
import { setRequestHandler } from 'sql-data-api';

setRequestHandler(async (request) => {
  // request: { method, url, body, headers, signal, config }
  //   method  - 'GET' | 'POST' | 'PUT' | 'DELETE'
  //   url     - absolute URL built from the base URL
  //   body    - the raw request body (object), undefined when there is none
  //   headers - merged headers, including 'Authorization' and 'Content-Type'
  //   signal  - optional AbortSignal
  const reply = await myBridge.send(request);

  // must resolve (never reject) with:
  return {
    data: reply.body,          // parsed response body
    isOk: reply.status < 400,
    status: reply.status,      // 0 for transport-level failures
    statusText: reply.statusText,
    errorMessage: reply.status < 400 ? undefined : reply.message, // makes the wrappers throw
    errorCode: reply.code,     // optional: becomes SqlDataApiError.code
  };
});

setRequestHandler(null); // restore the default fetch transport
```

`setRequestHandler` affects every `sqlDataApi(...)` instance as well as `httpRequest`, `httpGet`, `httpGetText`, `httpPost`, `httpPut`,
`httpDelete` and `getConnections`. Report cancellation with `errorMessage: "Request cancelled"`.

`getRequestHandler()` returns the handler currently in use (the default fetch one unless replaced), which is handy
for wrapping it:

```js
import { getRequestHandler, setRequestHandler } from 'sql-data-api';

const original = getRequestHandler();
setRequestHandler(async (request) => {
  console.log(request.method, request.url);
  return original(request);
});
```

## All exports

Everything is imported from the package root: `import { ... } from 'sql-data-api'`.

| Group | Exports |
| --- | --- |
| Configuration | `setBaseUrl`, `setApiKey` |
| Client | `sqlDataApi`, `SqlDataApi`, `getConnections`, `SqlDataApiError` |
| `SqlDataApi` query methods | `query`, `queryToTable`, `table`, `select`, `filter`, `andFilter`, `orderBy`, `top`, `join`, `innerJoin`, `leftJoin`, `rightJoin` |
| `SqlDataApi` save methods | `save`, `saveWithAutoId`, `updateData`, `delete`, `deleteFrom` |
| `SqlDataApi` execute methods | `sqlExecute`, `sqlExecuteMultiple`, `sqlExecuteRaw`, `sqlExecuteScript` |
| `SqlDataApi` metadata methods | `dbObjects`, `dbObject` |
| `SqlDataApi` other | `setAbortSignal`, static `BaseUrl`, `ApiKey` |
| Table and date helpers | `fromTable`, `toTable`, `dateToString`, `parseDatetimeOrNull`, `parseNumberOrNull` |
| DB types | `dbTypeConverter`, enums `DataTypeName`, `SQLDataTypes`, `PostgreSqlDataTypes`, `SybaseAseDataTypes`, `JoinType` |
| HTTP | `httpRequest`, `httpGet`, `httpGetText`, `httpPost`, `httpPut`, `httpDelete`, `setRequestHandler`, `getRequestHandler` |
| Types (TypeScript) | `SqlReadQueryInfo`, `SqlSaveOptions`, `SqlSaveStatus`, `SqlQueryResponse`, `SqlResultSet`, `SqlResultFieldInfo`, `SqlExecuteResult`, `SqlScriptResult`, `SqlScriptBatch`, `SqlScriptMessage`, `SqlDbObjectInfo`, `SqlDbObjectLink`, `SqlConnectionInfo`, `SqlDataApiConfig`, `ScalarType`, `ScalarObject`, `PrimitiveType`, `PrimitivesObject`, `Table`, `TableDto`, `DbConnectionType`, `TableJoinDto`, `HttpMethod`, `HttpRequestInfo`, `HttpRequestHandler`, `ServerResponse` |


## Development

```
npm install
npm test                 # unit tests, no server needed
npm run lint
npm run build            # dist/: UMD, ESM and type declarations
npm run test:integration # the client conformance scenario against a running server
```

`test:integration` runs the scenario every SQL Data API client has to pass
(see [contracts/README.md](../../contracts/README.md)); it is skipped unless `SQLDATAAPI_URL` and the other
`SQLDATAAPI_*` variables are set. `contracts/conformance/run.ps1` starts a server and runs it for all clients.

## License

A permissive MIT License (c) FalconSoft Ltd.
