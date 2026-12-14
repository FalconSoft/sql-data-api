import { SqlDataApi, SqlDataApiError, getConnections } from "../src/sql-data.api";

/**
 * The client conformance scenario of contracts/README.md against a running server.
 * Every SDK implements the same steps; this one owns the ids 1000-1999.
 */
const env = process.env;
const baseUrl = env.SQLDATAAPI_URL || "";
const connection = env.SQLDATAAPI_CONNECTION || "";
const table = env.SQLDATAAPI_TABLE || "";
const keys = { read: env.SQLDATAAPI_KEY_READ || "", write: env.SQLDATAAPI_KEY_WRITE || "", admin: env.SQLDATAAPI_KEY_ADMIN || "" };

const configured = !!(baseUrl && connection && table && keys.read && keys.write && keys.admin);
const scenario = configured ? describe : describe.skip;

const range = "id >= @from and id < @to";
const ids = { from: 1000, to: 2000 };

function client(apiKey?: string, connectionName = connection): SqlDataApi {
  return new SqlDataApi(baseUrl, connectionName, { apiKey });
}

async function refusal(action: () => Promise<unknown>): Promise<SqlDataApiError> {
  try {
    await action();
  } catch (e) {
    expect(e).toBeInstanceOf(SqlDataApiError);
    return e as SqlDataApiError;
  }
  throw new Error("The call was expected to be refused");
}

scenario("client conformance", () => {
  const reader = client(keys.read);
  const writer = client(keys.write);
  const admin = client(keys.admin);

  beforeAll(() => writer.deleteFrom(table, range, ids));
  afterAll(() => writer.deleteFrom(table, range, ids));

  it("C1 lists the connection with the key's access level", async () => {
    const list = await getConnections({ baseUrl, apiKey: keys.write });
    expect(list.find((c) => c.name.toLowerCase() === connection.toLowerCase())?.access).toBe("Write");
  });

  it("C2 saves (merge): inserts, then updates and deletes by key", async () => {
    const first = await writer.save(table, [
      { id: 1001, name: "Alice", country: "UK", amount: 10.5, created_on: new Date(2024, 0, 15, 10, 30, 0), is_active: true },
      { id: 1002, name: "Bob", country: "UK", amount: 20, created_on: null, is_active: false },
      { id: 1003, name: "Carla", country: "DE", amount: null, created_on: null, is_active: null },
    ]);
    const second = await writer.save(table, [{ id: 1002, name: "Robert", country: "UK", amount: 21, created_on: null, is_active: true }], [{ id: 1003 }]);

    expect(first).toEqual({ inserted: 3, updated: 0, deleted: 0 });
    expect(second).toEqual({ inserted: 0, updated: 1, deleted: 1 });
  });

  it("C3 queries with a filter, parameters, ordering and paging, and returns typed values", async () => {
    const rows = await reader
      .table(table)
      .select("id, name, amount, created_on, is_active")
      .filter(`${range} and country = @country`, { ...ids, country: "UK" })
      .orderBy("id desc")
      .top(10)
      .query<{ id: number; name: string; amount: number; created_on: Date | null; is_active: boolean }>();

    expect(rows.map((r) => r.id)).toEqual([1002, 1001]);
    expect(rows[0].name).toBe("Robert");
    expect(rows[1].amount).toBe(10.5);
    expect(rows[1].is_active).toBe(true);
    expect(rows[1].created_on).toBeInstanceOf(Date);
    // dates are wall-clock values: what was saved is what comes back, whatever the time zones
    expect((rows[1].created_on as Date).getTime()).toBe(new Date(2024, 0, 15, 10, 30, 0).getTime());
  });

  it("C4 appends and bulk-inserts", async () => {
    const appended = await writer.save(table, [{ id: 1010, name: "A1", country: "IT" }, { id: 1011, name: "A2", country: "IT" }], { method: "Append" });
    const loaded = await writer.save(table, [{ id: 1020, name: "B1", country: "IT", is_active: true }, { id: 1021, name: "B2", country: "IT", is_active: false }], { method: "BulkInsert" });

    expect(appended.inserted).toBe(2);
    expect(loaded.inserted).toBe(2);
    expect(await reader.query(table, "id", { filter: `${range} and country = 'IT'`, filterParams: ids })).toHaveLength(4);
  });

  it("C5 updates and deletes by filter", async () => {
    const updated = await writer.updateData(table, { name: "Changed" }, `${range} and country = @c`, { ...ids, c: "IT" });
    const deleted = await writer.deleteFrom(table, "id = @id", { id: 1010 });

    expect(updated).toBe(4);
    expect(deleted).toBe(1);
  });

  it("C6 a Read key cannot write", async () => {
    const error = await refusal(() => reader.save(table, [{ id: 1500, name: "x" }]));
    expect([error.status, error.code]).toEqual([403, "access_denied"]);
  });

  it("C7 only an Admin key runs SQL", async () => {
    const sql = `select count(*) as n from ${table} where id >= @from and id < @to`;

    const error = await refusal(() => writer.sqlExecute(sql, ids));
    const rows = await admin.sqlExecute<{ n: number }>(sql, ids);

    expect([error.status, error.code]).toEqual([403, "access_denied"]);
    expect(rows[0].n).toBe(5);
  });

  it("C8 no key is 401 and an unknown connection is 404", async () => {
    const anonymous = await refusal(() => client().query(table));
    const unknown = await refusal(() => client(keys.read, "no-such-connection").query(table));

    expect([anonymous.status, anonymous.code]).toEqual([401, "unauthorized"]);
    expect([unknown.status, unknown.code]).toEqual([404, "not_found"]);
  });

  it("C9 reads the table's metadata", async () => {
    const info = await reader.dbObject(table, ["fields", "primaryKeys"]);

    expect((info.fields || []).map((f) => f.fieldName)).toEqual(["id", "name", "country", "amount", "created_on", "is_active"]);
    expect((info.primaryKeys || []).map((k) => k.fieldName)).toEqual(["id"]);
  });

  it("C10 SQL in a filter is refused for a Read key", async () => {
    const error = await refusal(() => reader.query(table, "id", { filter: "id in (select id from other_table)" }));
    expect([400, 403]).toContain(error.status);
  });
});
