# Security model

SQL Data API exists to put a controlled door in front of databases. This page says what the door
checks, what it deliberately does not, and how to deploy it so the checks mean something.

## Authentication: API keys

- A caller sends its key in `Authorization: Bearer <key>` or `X-API-Key: <key>`. Keys in a URL are
  not read, so they do not end up in access logs, browser history or `Referer` headers.
- Generated keys are 32 random bytes from the operating system's generator, prefixed `sda_` so that
  secret scanners and humans can recognise them.
- The server compares SHA-256 hashes in constant time and can be configured with hashes only
  (`KeyHash`), in which case a copy of its configuration does not let anyone call it.
- A wrong key is always `401`, whatever the route.
- There are no sessions, cookies or logins: every request stands on its own.

API keys are bearer credentials. **Always serve the API over TLS** (a reverse proxy in front of the
server) outside a trusted network.

## Authorisation: access levels per connection

| Level | Allows | SQL mode |
| --- | --- | --- |
| `None` | Nothing; the connection is invisible | - |
| `Read` | Query tables and views; read metadata | Restricted |
| `Write` | + merge, append, bulk insert, update and delete rows; call stored procedures | Restricted |
| `Admin` | + arbitrary SQL and scripts; create, alter and drop objects | Trusted |

A key has a `DefaultAccess` and optional per-connection entries in `Access`; an entry always wins,
also when it is lower than the default. Managing saved connections is a separate flag
(`ManageConnections`) and is independent of the data levels.

A connection the key has no access to is indistinguishable from one that does not exist: both are
`404`, so connection names cannot be enumerated.

### Anonymous access

A connection can declare `AnonymousAccess: Read`. Callers without a key can then query it and read
its metadata, in restricted mode. Anonymous access can never be higher than `Read`, and the server
logs a warning at start for every connection that has it. Use it only with a read-only database login
and data that is meant to be public.

## Restricted mode: requests are compiled, not executed

Below `Admin`, no text from the caller reaches the database as SQL.

- **Table and view names** are looked up in the connection's metadata and written with the names
  found there. A name that is not a table or view of the connection is refused; system catalogs
  are not reachable.
- **Field lists, filter fields, join conditions and ordering** are parsed by a small expression
  grammar and written out again in the target dialect. The grammar has literals, column references,
  operators, `CASE`, casts to a fixed list of types, and a fixed list of functions that only compute
  over their arguments. It has no sub-queries, no statements, no comments, no `;`. Functions that
  read files, run SQL, reach other servers, sleep, or reveal server and user details are not on the
  list, and neither are functions that build arbitrarily long strings.
- **Values** — filter values and parameters, rows to save — are always bound as parameters.
- **Stored procedures** (`Write`) are called by name with bound parameters. What a procedure does is
  up to the procedure: do not expose a connection at `Write` level if its login can execute
  procedures that run dynamic SQL from their arguments.
- **Deletes and updates by filter need a filter**; there is no accidental "all rows".

The engine tests include a catalogue of injection attempts against this grammar, and the HTTP tests
replay a set of them against real SQL Server and PostgreSQL databases.

## Trusted mode: Admin is a SQL prompt

`Admin` access runs whatever SQL the caller sends, with the rights of the connection's database
login. That is its purpose. Consequences:

- Grant `Admin` only to callers you would give the database login itself.
- The **database login is the real boundary**. Use a separate login per connection with the least
  privileges that connection needs. For a connection that is only read, use a read-only login: then
  even a mistake in configuration, or a defect in this server, cannot change data.
- Do not point a connection at a login with server-level rights (`sysadmin`, superuser).

## Credentials of the databases

- Connection strings and passwords are configuration; the server never returns them through the
  API, and connection errors are answered without host names or driver messages
  (`database_unavailable`).
- Connections saved through the API are stored with their secrets encrypted (AES-256-GCM,
  authenticated). Without an encryption key the server refuses to store a secret at all.
- The server does not add options that weaken a driver's TLS defaults.

## Other protections

- CORS is off unless origins are configured.
- Responses carry `Cache-Control: no-store` and `X-Content-Type-Options: nosniff`.
- Errors are problem documents with stable codes; unexpected errors are logged and answered with a
  generic message, without stack traces or SQL.
- Every operation is logged with the key's name, the operation, the connection and the object.
  Keys, SQL text, parameters and data are not logged.
- The container image runs as a non-root user and needs no writable file system apart from the
  optional connections file.

## What the server does not do

Plan for these at the layer where they belong:

- **Rate limiting and request size policy.** Put a reverse proxy or API gateway in front.
- **TLS termination.** Same.
- **Row- or column-level security.** A key with `Read` on a connection can read every table and
  view the database login can. Narrow it with the login's permissions, views, or the database's own
  row-level security.
- **Query cost limits.** A legitimate but expensive query (a large join, no filter) is run. Use
  database-side timeouts and resource governance for untrusted callers.
- **Key expiry and self-service.** Keys live in configuration; rotation is a configuration change.

## Deployment checklist

- [ ] TLS in front of the server; the server's port is not reachable directly from outside
- [ ] Keys configured as `KeyHash`, one key per application, lowest level that works
- [ ] `Admin` keys only for operators; none in application configuration
- [ ] A least-privilege database login per connection; read-only where the API only reads
- [ ] No `AnonymousAccess` unless the data is public and the login read-only
- [ ] Secrets from a secret store or environment, not from files in the image or the repository
- [ ] `EncryptionKey` set and stored apart from the connections file, if saved connections are used
- [ ] Logs collected; `401` and `403` rates watched

## Reporting a vulnerability

See [SECURITY.md](../SECURITY.md).
