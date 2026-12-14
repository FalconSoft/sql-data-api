# Docker

The image contains the server and nothing else: no configuration, no credentials. It listens on port
8080, runs as a non-root user, and reports its health through the built-in `healthcheck` command.

> The image is not published to a registry yet. Build it from the repository as shown here; once
> released it will be `ghcr.io/falconsoft/sql-data-api`.

## Try it: server + demo PostgreSQL

```bash
cd docker
cp .env.example .env
```

Fill in `.env`:

- `POSTGRES_PASSWORD`: any password for the demo database
- `SQLDATAAPI_ADMIN_KEY`: an API key of at least 24 characters, for example from `openssl rand -hex 32`

```bash
docker compose up --build
```

```bash
source .env
curl -H "Authorization: Bearer $SQLDATAAPI_ADMIN_KEY" http://localhost:8080/api/v1/connections
curl -H "Authorization: Bearer $SQLDATAAPI_ADMIN_KEY" "http://localhost:8080/api/v1/connections/demo/query/customers?\$top=5"
```

The compose file binds the API to `127.0.0.1` only and gives the demo key Admin access so you can
try everything. It is a playground, not a deployment template: `.env` holds the key in plain text.

## Build the image

From the repository root:

```bash
docker build -f docker/Dockerfile -t sql-data-api --build-arg VERSION=1.0.0 .
```

## Run it against your databases

Configuration comes from environment variables (see [configuration.md](configuration.md)):

```bash
# a key and its hash; nothing is stored by this command
docker run --rm sql-data-api generate-key

docker run -d --name sql-data-api -p 8080:8080 \
  -e SqlDataApi__Connections__sales__Type=PostgreSql \
  -e SqlDataApi__Connections__sales__ConnectionString="Host=db.internal;Database=sales;Username=sales_app;Password=..." \
  -e SqlDataApi__ApiKeys__0__Name=web-app \
  -e SqlDataApi__ApiKeys__0__KeyHash="sha256:..." \
  -e SqlDataApi__ApiKeys__0__Access__sales=Write \
  sql-data-api
```

Or mount a configuration file instead of using variables:

```bash
docker run -d -p 8080:8080 -v /etc/sql-data-api/appsettings.Production.json:/app/appsettings.Production.json:ro sql-data-api
```

In an orchestrator, take connection strings and key hashes from its secret store (Kubernetes
secrets, Docker secrets, your cloud's secret manager) rather than from plain environment entries in a
manifest.

## Saved connections

To manage connections through the API, mount a volume on `/data` and set:

```bash
-v sql-data-api-data:/data \
-e SqlDataApi__ConnectionsFile=/data/connections.json \
-e SqlDataApi__EncryptionKey="$(docker run --rm sql-data-api generate-encryption-key)"   # store this in your secret manager
```

The encryption key must stay the same across restarts; generate it once and keep it.

## Hardening

The demo compose file shows the settings the image supports:

```yaml
read_only: true          # the server writes nothing outside /data (and /tmp)
tmpfs: [/tmp]
cap_drop: [ALL]
security_opt: ["no-new-privileges:true"]
```

Also:

- Terminate TLS in front of the container (reverse proxy, ingress, load balancer) and do not publish
  port 8080 to the internet directly.
- Use `KeyHash`, not `Key`.
- Health endpoint for probes: `GET /health` (no key needed, does not touch a database).

## Databases on the host or in other containers

- A database in the same compose project: use its service name as the host (`Server=postgres`).
- A database on the Docker host: `host.docker.internal` (on Linux add
  `--add-host=host.docker.internal:host-gateway`).
- SQL Server with a self-signed certificate needs `TrustServerCertificate=True` in its connection
  string; the server will not add it for you.
