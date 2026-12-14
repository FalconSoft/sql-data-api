# Examples

The same small tour — list connections, query with a join, save, update, delete, run SQL — with curl
and with each client library. They run against the demo database of
[docker/docker-compose.yml](../docker/docker-compose.yml) (tables `customers` and `orders`).

## Setup

Start the demo server (see [docs/docker.md](../docs/docker.md)):

```bash
cd docker && cp .env.example .env    # fill in the two values
docker compose up --build
```

Then, in the shell you run an example from:

```bash
export SQLDATAAPI_URL=http://localhost:8080
export SQLDATAAPI_KEY=<the SQLDATAAPI_ADMIN_KEY you put in docker/.env>
export SQLDATAAPI_CONNECTION=demo
```

The examples read these three variables and contain no credentials. They add a few rows to the demo
tables and remove them again.

## Run

| | |
| --- | --- |
| curl | `bash examples/curl/demo.sh` |
| JavaScript | `cd clients/javascript && npm ci && npm run build && cd ../../examples/javascript && npm install && node demo.mjs` |
| Python | `pip install -e clients/python && python examples/python/demo.py` |
| .NET | `dotnet run --project examples/dotnet` |

Until version 1 of the client packages is published, the examples use the clients from this
repository (a local path / project reference). With published packages, replace those references
with `npm install sql-data-api`, `pip install SqlDataApi` and
`dotnet add package FalconSoft.SqlDataApi.Client`.
