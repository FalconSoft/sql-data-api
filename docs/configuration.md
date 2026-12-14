# Configuration

The server uses the standard .NET configuration system. Everything specific to SQL Data API is in the
`SqlDataApi` section and can come from any source, later ones winning:

1. `appsettings.json`, `appsettings.{Environment}.json` next to the server
2. user secrets (in the Development environment)
3. environment variables: `SqlDataApi__Connections__sales__Type` is `SqlDataApi:Connections:sales:Type`
4. command-line arguments

Keep secrets (connection strings, passwords, the encryption key) out of files that are committed or
baked into an image: use environment variables, user secrets or your platform's secret store.

## Overview

```json
{
  "SqlDataApi": {
    "Connections": { "<name>": { } },
    "ApiKeys": [ { } ],
    "ConnectionsFile": null,
    "EncryptionKey": null,
    "Cors": { "AllowedOrigins": [] }
  }
}
```

## Connections

A dictionary from connection name to settings. A name starts with a letter or digit and may contain
letters, digits, `_`, `.` and `-`, up to 64 characters. Names are not case-sensitive.

| Setting | Meaning |
| --- | --- |
| `Type` | `SqlServer` (default), `PostgreSql` or `SybaseAse` |
| `ConnectionString` | A complete ADO.NET connection string. When set, the settings below are ignored. |
| `Server` | Host name, optionally with a port: `db.internal:5432` |
| `Database` | Database name |
| `User`, `Password` | Credentials. On SQL Server, leaving `User` empty means integrated security. |
| `Options` | Extra connection-string settings, e.g. `Encrypt=Strict;Application Name=sql-data-api` |
| `Description` | Shown to callers in the connection list |
| `AnonymousAccess` | `None` (default) or `Read`: lets callers without a key read this connection |

Examples:

```json
"Connections": {
  "sales":     { "Type": "PostgreSql", "Server": "db.internal:5432", "Database": "sales", "User": "sales_app", "Password": "..." },
  "warehouse": { "Type": "SqlServer", "ConnectionString": "Server=tcp:wh.example.net,1433;Database=wh;Authentication=Active Directory Default;Encrypt=True" },
  "opendata":  { "Type": "PostgreSql", "ConnectionString": "...", "AnonymousAccess": "Read", "Description": "Public reference data" }
}
```

Notes:

- The server never weakens the drivers' defaults. `Microsoft.Data.SqlClient` encrypts and validates
  the server certificate by default; if your SQL Server has a self-signed certificate you must opt out
  explicitly in the connection string (`TrustServerCertificate=True`), knowingly.
- Use a dedicated database login per connection with only the permissions that connection should
  offer. A connection that is only ever read through the API should use a read-only login.
- Microsoft Entra authentication for Azure SQL works through `Options` / the connection string
  (`Authentication=Active Directory Default`, managed identity and so on).

## API keys

A list. Each entry describes one caller.

| Setting | Meaning |
| --- | --- |
| `Name` | Who this is. Appears in the audit log, so give every key its own. |
| `KeyHash` | `sha256:<hex>` of the key, from `sql-data-api generate-key` or `hash-key`. Preferred. |
| `Key` | The key itself, instead of `KeyHash`. At least 24 characters. For development and for platforms where the secret store injects the value. |
| `DefaultAccess` | `None` (default), `Read`, `Write` or `Admin`: the access to every connection not listed in `Access` |
| `Access` | Per-connection access: `{ "sales": "Write", "hr": "None" }`. An entry here always wins over `DefaultAccess`, also when it is lower. |
| `ManageConnections` | `true` lets the key create, change, delete and test saved connections (see below) |

```json
"ApiKeys": [
  { "Name": "web-app",  "KeyHash": "sha256:...", "Access": { "sales": "Write" } },
  { "Name": "reports",  "KeyHash": "sha256:...", "DefaultAccess": "Read", "Access": { "hr": "None" } },
  { "Name": "dba",      "KeyHash": "sha256:...", "DefaultAccess": "Admin", "ManageConnections": true }
]
```

The server refuses to start when a key is too short, a hash is malformed, or an entry has both or
neither of `Key` and `KeyHash`. To rotate a key, add the new entry, move the caller over, remove the
old entry.

Commands that help (run the server binary with an argument; nothing is started or stored):

| Command | Prints |
| --- | --- |
| `sql-data-api generate-key` | A new random key and its hash |
| `sql-data-api hash-key <key>` | The hash of a key you already have (also reads standard input) |
| `sql-data-api generate-encryption-key` | A new value for `EncryptionKey` |
| `sql-data-api healthcheck [url]` | Nothing; exits 0 when `/health` answers (used by the container health check) |

From source, `sql-data-api <command>` is `dotnet run --project src/server/FalconSoft.SqlDataApi.Server -- <command>`;
in the container it is `docker run --rm <image> <command>`.

## Saved connections (optional)

Connections in the configuration are read-only. If you also want to add and change connections at
run time through the API, give the server a file to keep them in and a key to encrypt their secrets:

| Setting | Meaning |
| --- | --- |
| `ConnectionsFile` | Path of a JSON file the server may create and rewrite, e.g. `/data/connections.json` |
| `EncryptionKey` | Base64 of 32 random bytes, from `sql-data-api generate-encryption-key` |

- Passwords and connection strings in the file are encrypted with AES-256-GCM. Without an
  `EncryptionKey` the server refuses to save a connection that has a secret; it never writes one in
  plain text.
- Only keys with `ManageConnections: true` can use the connection management routes. Reading a
  connection's settings never returns its password or connection string.
- A saved connection cannot replace one with the same name from the configuration.
- Losing or changing the `EncryptionKey` makes the saved secrets unreadable; the connections are still
  listed and must be saved again with their passwords.
- Protect the file and the key like the database credentials they contain, and keep them apart: the
  file on a volume, the key in the secret store.

## CORS

Browsers are refused by default: the server sends no CORS headers. To let pages from specific
origins call it:

```json
"Cors": { "AllowedOrigins": [ "https://app.example.com" ] }
```

`"*"` allows any origin. Remember that an API key in a web page is visible to everyone who can open
the page; browser access is best combined with `AnonymousAccess: Read` connections or a backend that
holds the key.

## Hosting settings

These are standard ASP.NET Core settings, listed here because they matter for this server:

| Setting | Meaning |
| --- | --- |
| `ASPNETCORE_URLS` / `ASPNETCORE_HTTP_PORTS` | Where to listen. The container listens on 8080. |
| `Logging__LogLevel__Default` | `Information` by default: one audit line per operation. `Warning` silences them. |
| `AllowedHosts` | Host names the server answers to; `*` by default |

Run the server behind a reverse proxy or load balancer that terminates TLS. API keys are bearer
credentials: over plain HTTP anyone on the path can read them.

## What is logged

For every data operation the server logs the key's name, the operation, the connection and the
object (`web-app save on sales customers`). It does not log API keys, connection strings, SQL text,
parameter values or row data. Unexpected errors are logged with their details and answered with a
generic message.
