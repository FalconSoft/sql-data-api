import {
  HttpRequestInfo,
  ServerResponse,
  SqlDataApi,
  SqlDataApiError,
  getConnections,
  setApiKey,
  setBaseUrl,
  setRequestHandler,
  sqlDataApi,
} from "./sql-data.api";

/**
 * What the client puts on the wire: the routes of API v1, the API key in a header and nowhere else,
 * and the server's error code on what it throws.
 */
describe("API v1 requests", () => {
  let requests: HttpRequestInfo[] = [];

  // The client reuses its batch buffers, so keep what the request looked like when it was sent.
  function snapshot(request: HttpRequestInfo): HttpRequestInfo {
    return JSON.parse(JSON.stringify(request));
  }

  function reply<T>(data: T): void {
    setRequestHandler((request) => {
      requests.push(snapshot(request));
      return Promise.resolve({ data, isOk: true, status: 200, statusText: "OK" } as ServerResponse<T>);
    });
  }

  function fail(status: number, errorMessage: string, errorCode?: string): void {
    setRequestHandler((request) => {
      requests.push(snapshot(request));
      return Promise.resolve({ data: null, isOk: false, status, statusText: "", errorMessage, errorCode });
    });
  }

  const emptyTable = { resultType: "Table", table: { fieldNames: ["id"], fieldDataTypes: ["WholeNumber"], rows: [[1]] } };
  const api = () => new SqlDataApi("http://h/", "sales", { apiKey: "secret-key" });

  beforeEach(() => {
    requests = [];
  });

  afterEach(() => {
    setRequestHandler(null);
    setBaseUrl(undefined as any);
    setApiKey(undefined as any);
  });

  it("queries with a POST to /api/v1/connections/{connection}/query/{table}", async () => {
    reply(emptyTable);

    const rows = await api().table("dbo.Customers c").filter("c.country = @c", { c: "UK" }).top(5).query();

    expect(rows).toEqual([{ id: 1 }]);
    expect(requests[0].method).toBe("POST");
    expect(requests[0].url).toBe("http://h/api/v1/connections/sales/query/dbo.Customers");
    expect(requests[0].body).toMatchObject({ filterString: "c.country = @c", filterParameters: { c: "UK" }, top: 5, mainTableAlias: "c" });
  });

  it("sends the API key as a bearer header and never in the URL or the body", async () => {
    reply(emptyTable);
    const client = api();

    await client.query("dbo.T");
    await client.sqlExecute("select 1");
    await client.save("dbo.T", [{ id: 1 }]);
    await client.dbObjects();

    expect(requests).toHaveLength(4);
    for (const request of requests) {
      expect(request.headers.Authorization).toBe("Bearer secret-key");
      expect(request.url).not.toContain("secret-key");
      expect(request.url).not.toContain("?");
      expect(JSON.stringify(request.body || {})).not.toContain("secret-key");
    }
  });

  it("sends no Authorization header without a key", async () => {
    reply(emptyTable);

    await new SqlDataApi("http://h", "public").query("dbo.T");

    expect(requests[0].headers.Authorization).toBeUndefined();
  });

  it("uses the module-level base URL and key in the factory, and config wins over them", async () => {
    reply(emptyTable);
    setBaseUrl("http://default");
    setApiKey("default-key");

    await sqlDataApi("a").query("t");
    await sqlDataApi("a", { baseUrl: "http://other", apiKey: "other-key" }).query("t");

    expect(requests[0].url).toBe("http://default/api/v1/connections/a/query/t");
    expect(requests[0].headers.Authorization).toBe("Bearer default-key");
    expect(requests[1].url).toBe("http://other/api/v1/connections/a/query/t");
    expect(requests[1].headers.Authorization).toBe("Bearer other-key");
  });

  it("encodes connection and object names", async () => {
    reply(emptyTable);

    await new SqlDataApi("http://h", "my conn", { apiKey: "k" }).query("dbo.Orders#1");

    expect(requests[0].url).toBe("http://h/api/v1/connections/my%20conn/query/dbo.Orders%231");
  });

  it("maps save methods to save, append and bulk-insert", async () => {
    reply({ inserted: 1, updated: 0, deleted: 0 });
    const client = api();

    await client.save("dbo.T", [{ id: 1 }]);
    await client.save("dbo.T", [{ id: 1 }], { method: "Append" });
    await client.save("dbo.T", [{ id: 1 }], { method: "BulkInsert" });
    await client.delete("dbo.T", [{ id: 1 }]);

    expect(requests.map((r) => r.url.split("/connections/sales/")[1])).toEqual([
      "save/dbo.T",
      "append/dbo.T",
      "bulk-insert/dbo.T",
      "save/dbo.T",
    ]);
    expect(requests[0].body).toMatchObject({ tableData: { fieldNames: ["id"], rows: [[1]] } });
    expect(requests[3].body).toEqual({ itemsToDelete: [{ id: 1 }] });
  });

  it("sends batches of batchSize rows and the deletions only once", async () => {
    reply({ inserted: 2, updated: 0, deleted: 1 });
    const sent: number[] = [];

    const status = await api().save("dbo.T", [1, 2, 3, 4, 5].map((id) => ({ id })), [{ id: 9 }], {
      batchSize: 2,
      batchProgressFunc: (count) => sent.push(count),
    });

    expect(requests.map((r) => (r.body as any).tableData.rows.length)).toEqual([2, 2, 1]);
    expect(requests.map((r) => !!(r.body as any).itemsToDelete)).toEqual([true, false, false]);
    expect(sent).toEqual([2, 4, 5]);
    expect(status).toEqual({ inserted: 6, updated: 0, deleted: 3 });
  });

  it("returns the counts of update and delete and the id of saveWithAutoId", async () => {
    reply({ inserted: 0, updated: 3, deleted: 2, id: 42 });
    const client = api();

    expect(await client.updateData("dbo.T", { name: "x" }, "id > @id", { id: 1 })).toBe(3);
    expect(await client.deleteFrom("dbo.T", "id = @id", { id: 1 })).toBe(2);
    expect(await client.saveWithAutoId("dbo.T", { name: "x" })).toBe(42);

    expect(requests.map((r) => `${r.method} ${r.url.split("/connections/sales/")[1]}`)).toEqual([
      "POST update/dbo.T",
      "POST delete/dbo.T",
      "POST save-item/dbo.T",
    ]);
    expect(requests[0].body).toEqual({
      updateProperties: { name: "x" },
      filter: { filterString: "id > @id", filterParameters: { id: 1 } },
    });
  });

  it("calls a stored procedure when the text has no white space, otherwise runs SQL", async () => {
    reply(emptyTable);
    const client = api();

    await client.sqlExecute("dbo.MyProcedure", { a: 1 });
    await client.sqlExecute("select\n1");
    await client.sqlExecuteScript("select 1\nGO\nselect 2");

    expect(requests[0].body).toMatchObject({ commandType: "StoredProcedure", sql: "dbo.MyProcedure", params: { a: 1 } });
    expect(requests[1].body).toMatchObject({ commandType: "Text" });
    expect(requests[2].url).toBe("http://h/api/v1/connections/sales/execute-script");
  });

  it("reads metadata and connections with GET", async () => {
    reply([]);

    await api().dbObjects();
    await api().dbObject("dbo.T", ["fields", "sqlText"]);
    await getConnections({ baseUrl: "http://h", apiKey: "secret-key" });

    expect(requests.map((r) => `${r.method} ${r.url}`)).toEqual([
      "GET http://h/api/v1/connections/sales/metadata",
      "GET http://h/api/v1/connections/sales/metadata/dbo.T?include=fields%2CsqlText",
      "GET http://h/api/v1/connections",
    ]);
    expect(requests[2].headers.Authorization).toBe("Bearer secret-key");
  });

  it("throws SqlDataApiError with the status and the server's code", async () => {
    fail(403, "This needs Write access to connection 'sales'; you have Read.", "access_denied");

    const error = await api().save("dbo.T", [{ id: 1 }]).catch((e) => e);

    expect(error).toBeInstanceOf(SqlDataApiError);
    expect(error).toBeInstanceOf(Error);
    expect(error.status).toBe(403);
    expect(error.code).toBe("access_denied");
    expect(error.message).toContain("Write access");
  });

  it("refuses to build a request without a base URL or a connection", async () => {
    reply(emptyTable);

    await expect(new SqlDataApi("", "c").query("t")).rejects.toThrow("Base URL");
    await expect(new SqlDataApi("http://h", "").query("t")).rejects.toThrow("Connection Name");
    expect(requests).toHaveLength(0);
  });
});

describe("default fetch transport and problem+json", () => {
  const originalFetch = (global as any).fetch;
  afterEach(() => {
    (global as any).fetch = originalFetch;
  });

  it("takes the message from 'detail' and the code from 'code'", async () => {
    const problem = { title: "Forbidden", status: 403, detail: "You have Read.", code: "access_denied" };
    (global as any).fetch = jest.fn(() =>
      Promise.resolve({ ok: false, status: 403, statusText: "Forbidden", text: () => Promise.resolve(JSON.stringify(problem)) })
    );

    const error = await new SqlDataApi("http://h", "c", { apiKey: "k" }).sqlExecute("select 1").catch((e) => e);

    expect(error.message).toBe("You have Read.");
    expect(error.code).toBe("access_denied");
    expect(error.status).toBe(403);
  });
});
