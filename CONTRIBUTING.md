# Contributing to SQL Data API

Thank you for helping. This page is the short version; [docs/development.md](docs/development.md) has
the details of building and testing each component.

## Before you start

- **Bugs and small fixes:** open an issue or go straight to a pull request.
- **Features and API changes:** open an issue first. The API is a contract shared by three client
  libraries, so changes to it are discussed before they are built.
- **Security problems:** do not open a public issue. See [SECURITY.md](SECURITY.md).

## Setting up

| To work on | You need |
| --- | --- |
| Server, engine, providers | .NET 10 SDK |
| JavaScript client | Node 18+ |
| Python client | Python 3.9+ |
| .NET client | .NET 10 SDK |
| Database scenarios and conformance | SQL Server (LocalDB works) and/or PostgreSQL |

```bash
dotnet test SqlDataApi.slnx                                   # server side
cd clients/javascript && npm ci && npm test && npm run lint   # JavaScript client
cd clients/python && pip install -e ".[dev]" && python -m pytest
cd clients/dotnet && dotnet test tests/FalconSoft.SqlDataApi.Client.Tests
```

## What a good pull request looks like

- It does one thing and says why.
- It has tests. A bug fix starts with a test that fails without the fix.
- It keeps the components independent: the clients do not reference server code and the server
  does not reference the clients.
- It leaves no secrets behind: no keys, passwords, connection strings, internal host names or real
  data — in code, tests, examples, documentation or commit history.

### Changing the API

1. Change the service layer and the endpoint. Authorisation belongs in the service layer
   (`SqlDataApiService`), not in the endpoint.
2. Regenerate the contract and review the diff:
   `UPDATE_CONTRACTS=1 dotnet test tests/FalconSoft.SqlDataApi.Server.Tests`
3. Update the three clients, their READMEs, and [docs/api-reference.md](docs/api-reference.md).
4. If the behaviour is shared by the clients, add it to the conformance scenario
   ([contracts/README.md](contracts/README.md)) and to each client's conformance suite.

Within `/api/v1`, changes must be additive.

### Changing what restricted mode accepts

The expression grammar and its function list (`SafeSqlCompiler`) are the security boundary for Read
and Write callers. A change there needs:

- a reason the addition cannot read or change anything beyond its arguments, wait, or reveal
  information about the server;
- tests in `SafeSqlCompilerTests` / `RestrictedAccessTests`, including the attacks the change might
  enable;
- a case in the real-database scenario (`DatabaseScenario`).

When in doubt, leave it out: callers who need more can be given a view, a procedure or Admin access.

## Style

- C#: the conventions of the code around you; nullable enabled; no new warnings.
- TypeScript: `npm run lint` passes.
- Python: standard library only in the client; type hints on public functions.
- Comments explain why, not what. Public API has documentation comments.

## Releases

Maintainers release by tag; see
[docs/development.md](docs/development.md#versions-and-releases).

## Licence

By contributing you agree that your contribution is provided under the licence of this repository
([LICENSE](LICENSE)).
