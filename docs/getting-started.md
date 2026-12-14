# Getting started

This walks through running the server against one of your databases, creating an API key, and
making the first calls. For a container with a demo database instead, see [docker.md](docker.md).

## Prerequisites

- [.NET 10 SDK](https://dotnet.microsoft.com/download)
- A SQL Server or PostgreSQL database you can connect to

## 1. Get the code and build

```bash
git clone https://github.com/FalconSoft/sql-data-api.git
cd sql-data-api
dotnet build src/server/FalconSoft.SqlDataApi.Server
```

## 2. Create an API key

```bash
dotnet run --project src/server/FalconSoft.SqlDataApi.Server -- generate-key
```

```
Key (give it to the client, shown once): sda_...
KeyHash (for the server configuration):   sha256:...
```

The key is what the caller sends. The hash is what the server stores: with only the hash in its
configuration, the server cannot reveal the key. Nothing is saved by this command; keep the key
somewhere safe now.

## 3. Configure a connection and the key

For local work, .NET user secrets keep credentials out of the repository:

```bash
cd src/server/FalconSoft.SqlDataApi.Server
dotnet user-secrets set "SqlDataApi:Connections:sales:Type" "PostgreSql"
dotnet user-secrets set "SqlDataApi:Connections:sales:ConnectionString" "Host=localhost;Database=sales;Username=app;Password=..."
dotnet user-secrets set "SqlDataApi:ApiKeys:0:Name" "me"
dotnet user-secrets set "SqlDataApi:ApiKeys:0:KeyHash" "sha256:..."
dotnet user-secrets set "SqlDataApi:ApiKeys:0:DefaultAccess" "Admin"
```

Environment variables work everywhere (`SqlDataApi__Connections__sales__Type=PostgreSql`, note the
double underscores), and so does an `appsettings.Production.json` next to the server. All options are
in [configuration.md](configuration.md).

## 4. Run

```bash
dotnet run --project src/server/FalconSoft.SqlDataApi.Server
```

The server listens on `http://localhost:5080` and logs what it found:

```
SQL Data API 0.0.0-local: 1 connection(s), 1 API key(s), connections file not configured
```

It also warns about configurations that are probably mistakes: no keys at all, a connection that
can be read anonymously, a key that grants access to a connection that does not exist.

## 5. First calls

```bash
export KEY=sda_...
export API=http://localhost:5080/api/v1

# is the server up? (no key needed)
curl http://localhost:5080/health

# what can this key use?
curl -H "Authorization: Bearer $KEY" $API/connections

# what is in the database?
curl -H "Authorization: Bearer $KEY" $API/connections/sales/metadata

# describe a table
curl -H "Authorization: Bearer $KEY" "$API/connections/sales/metadata/customers?include=fields,primaryKeys"

# query it
curl -H "Authorization: Bearer $KEY" -H "Content-Type: application/json" \
  $API/connections/sales/query/customers \
  -d '{"select": "id, name, country", "filterString": "country = @c", "filterParameters": {"c": "UK"}, "orderBy": "name", "top": 10}'

# save rows: inserts new ones, updates existing ones by primary key
curl -H "Authorization: Bearer $KEY" -H "Content-Type: application/json" \
  $API/connections/sales/save/customers \
  -d '{"tableData": {"fieldNames": ["id", "name", "country"], "rows": [[1, "Alice", "UK"], [2, "Bob", "DE"]]}}'

# run SQL (Admin access)
curl -H "Authorization: Bearer $KEY" -H "Content-Type: application/json" \
  $API/connections/sales/execute \
  -d '{"commandType": "Text", "sql": "select country, count(*) as n from customers group by country"}'
```

A refused call answers with a problem document that says why:

```json
{ "title": "Forbidden", "status": 403, "detail": "This needs Admin access to connection 'sales'; you have Read.", "code": "access_denied" }
```

## 6. Use a client library

The same calls from code: [JavaScript](../clients/javascript/README.md),
[Python](../clients/python/README.md), [.NET](../clients/dotnet/README.md).
Runnable samples are in [examples/](../examples).

## Next

- Give each application its own key with the lowest access level that works: [security.md](security.md)
- What filters and field expressions can contain: [querying.md](querying.md)
- Every route: [api-reference.md](api-reference.md)
