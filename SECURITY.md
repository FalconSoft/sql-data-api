# Security policy

SQL Data API is a door to databases; we treat defects in it accordingly.

## Reporting a vulnerability

**Please do not report security problems in public issues, discussions or pull requests.**

Use GitHub's private reporting instead: on this repository open **Security → Report a vulnerability**
(<https://github.com/FalconSoft/sql-data-api/security/advisories/new>). The report is visible only to
the maintainers.

Include what you can of:

- the component (server, a client library, the Docker image) and its version or commit;
- what an attacker can do, and what access they need to start with (no key, a Read key, ...);
- steps or a request that demonstrate it;
- the database type involved, if it matters.

You will get an acknowledgement, and we will keep you informed while we confirm the problem, prepare
a fix and coordinate disclosure. Please give us reasonable time to release a fix before publishing
details. We are glad to credit reporters who want to be credited.

## What counts

Especially interesting:

- running SQL, or reading or changing data, beyond what a key's access level allows — in particular
  anything that gets past restricted mode with a Read or Write key;
- reaching a connection the key has no access to, or learning that it exists;
- authentication bypass; recovery of API keys or database credentials from the server;
- injection through table, field, filter, join or ordering expressions;
- a client library that leaks its key (URL, logs, error messages) or skips TLS verification.

Not vulnerabilities in this project:

- what a caller with **Admin** access can do to the database: Admin is arbitrary SQL by design;
- what a stored procedure does when a Write caller calls it;
- expensive but legitimate queries (resource limits belong to the database and the proxy in front);
- weaknesses of a deployment: no TLS, an over-privileged database login, keys committed to a
  repository, anonymous access switched on for private data.

The security model, including what the server deliberately leaves to other layers, is described in
[docs/security.md](docs/security.md).

## Supported versions

Until the first stable release, fixes are made on the main branch only. After it, the latest minor
version of each component receives security fixes.
