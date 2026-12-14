# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## What this is

`sql-data-api` is the TypeScript client library (published to npm) of the SQL Data API server that lives in this repository (`src/server`). It lets JavaScript callers query, save, update, delete and execute SQL against a named server-side connection without writing raw HTTP. Every method sends a JSON DTO to `{baseUrl}/api/v1/connections/{connectionName}/<operation>[/<object>]` via the platform `fetch` (no HTTP dependency). The wire contract is `contracts/openapi.json`; the behaviour every client must have is the conformance scenario in `contracts/README.md`.

## Commands

```bash
npm test                       # jest, runs src/**/*.spec.ts (ts-jest, diagnostics off)
npm run test:dev               # jest --watch
npx jest src/sql-data.api.spec.ts -t "maps the first"   # single file / single test by name
npm run build                  # rollup -c -> dist/ (UMD min + ESM + flattened .d.ts)
npm run dev                    # rollup dev config: unminified UMD to dist/, serves index.html with livereload
npm run lint                   # eslint . --ext .ts
npm run lint-fix
npm run test:integration       # test/conformance.integration.ts against a running server (needs SQLDATAAPI_* env vars; skipped without them)
```

Tooling is pinned old on purpose: TypeScript 4.5, ESLint 7 with `@typescript-eslint` v4, Rollup 2. `tsconfig.json` sets `"types": []` because newer `@types/node` needs a newer TS. Don't upgrade these casually; `ts-jest` runs with `diagnostics: false` partly for the same reason.

## Layout

- `src/sql-data.api.ts` – the whole client: module-level config setters, `httpRequest`/`httpGet`/`httpPost`... helpers, the `SqlDataApi` class, and the `sqlDataApi()` factory. Re-exports `./db-types` and `./data-utils`.
- `src/data-utils.ts` – data types (`ScalarObject`, `TableDto`, `DataTypeName`...) and helpers (`fromTable`, `toTable`, `dateToString`, `parseDatetimeOrNull`, `parseNumberOrNull`), ported from datapipe-js so the package has no runtime dependencies. All are part of the public API.
- `src/db-types.ts` – `DbConnectionType`, per-vendor SQL type enums (SqlServer, PostgreSql, SybaseAse), `JoinType`, `TableJoinDto`.
- `src/db-type-converter.ts` + `db-type-converter-maps.ts` – `DbTypeConverter` maps between `DataTypeName` and vendor SQL types via lookup tables; exposed through `dbTypeConverter()`.
- `src/*.spec.ts` – jest unit tests; excluded from the TS build by `tsconfig.json`. `sql-data.api.client.spec.ts` pins the wire format (routes, auth header, error type).
- `test/conformance.integration.ts` – the cross-client conformance scenario; run by `jest.integration.config.js`.
- `index.html` – a manual browser console (ace editor) that loads `dist/sql-data-api.min.js`; used with `npm run dev`.
- `dist/` – build output, git-ignored but the only thing published to npm (`files: ["dist"]`); `package.json` `main`/`module`/`typings` point here. Publishing is done by the `client-javascript` GitHub workflow from a tag, not by hand.

## Architecture notes

**Config is static + per-instance.** `setBaseUrl` and `setApiKey` write to static fields on `SqlDataApi`. The `sqlDataApi(connectionName, config?, abortSignal?)` factory copies those statics into instance fields, with explicit `config` values winning. The class constructor itself takes `(baseUrl, connectionName, { apiKey }, abortSignal)`; tests construct it directly.

**Auth is one header.** The API key goes in `Authorization: Bearer <key>`, built in `httpConfig()`. It must never be put in a URL or a body; a unit test checks that. All requests go through the private helpers `url(operation, target?)` (builds and encodes the route) and `send(method, url, body?)`; use them when adding endpoints.

**Fluent builder state lives on the instance and resets after `query()`.** `filter/andFilter/select/orderBy/top/join/table` mutate `this.queryInfo` / `this.tableName`; `query()` consumes and clears `queryInfo`. `query()` also accepts the same information as positional args (`tableName, fieldsOrQueryInfo, queryInfo`), and `_queryTable` reconciles the two forms. Joins are stored as tuples `[JoinType, "table alias", condition, condition2?]` and converted to `TableJoinDto[]` there; table aliases are parsed from `"Name alias"` strings.

**Wire format is tables, not objects.** The server returns `SqlQueryResponse` with a `table: TableDto` (`fieldNames`, `fieldDataTypes`, `rows`). Conversion to/from arrays of objects is done with `fromTable`/`toTable` from `data-utils.ts`. `sqlExecuteRaw` returns the response untouched (first result set in `table`, others in `additionalResultSets`, or `items` when the server was asked for `$output=items`); `sqlExecute` and `sqlExecuteMultiple` are thin mappers over it. `sqlExecuteRaw` decides `commandType` by whether the SQL contains white space (none = stored procedure name).

**Dates are encoded, not serialized.** `toPrimitive()` turns `Date` values into `dt(<string>)` markers (via `dateToString`) before sending filter params, items and execute params.

**Saves are batched client-side.** `saveData` converts items to a table and POSTs chunks bounded by `batchSize` rows (default 10000) or ~1.5 MB of JSON, summing `inserted/updated/deleted` across chunks and invoking `batchProgressFunc` after each. `method` picks the endpoint: `save` (upsert), `append`, or `bulk-insert`. Passing an array as the third arg to `save()` means "items to delete" rather than options.

**Errors.** `httpRequest` never rejects; it returns `{isOk, errorMessage, errorCode}` and the wrappers throw `SqlDataApiError` (an `Error` with `status` and the server's `code`). The server answers errors as RFC 9457 problem details; the message is taken from `detail`. An aborted fetch becomes the message `"Request cancelled"`; `query()` additionally throws if the `AbortSignal` is already aborted after the call.

**Build.** `rollup.config.js` emits two bundles from one entry: UMD (`dist/sql-data-api.min.js`, terser) and ESM (`dist/sql-data-api.esm.mjs`; the `.mjs` extension and the `exports` map in `package.json` are what make `import` work in Node, which ignores the `module` field). There are no runtime dependencies and no externals. A custom `flattenDeclarations` plugin moves `.d.ts` files from `dist/src/` up to `dist/` because rollup-plugin-typescript2 ignores `rootDir` on Windows.

## Conventions

- The README doubles as the API reference; when adding or changing a public method, add/update its section there.
- Unit tests mock at the `sqlExecuteRaw` / HTTP boundary (`jest.spyOn`, `setRequestHandler`) rather than hitting a server.
- A change in behaviour that other clients share (routes, errors, access rules) belongs in the conformance scenario too, so the Python and .NET clients are held to it.
