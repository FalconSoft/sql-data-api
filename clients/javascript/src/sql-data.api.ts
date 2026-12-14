import {
  PrimitivesObject,
  PrimitiveType,
  ScalarObject,
  ScalarType,
  Table,
  TableDto,
  dateToString,
  fromTable,
  toTable,
} from "./data-utils";
import { DbTypeConverter } from "./db-type-converter";
import { JoinType, TableJoinDto } from "./db-types";

export * from "./data-utils";
export * from "./db-types";

const appHttpHeaders = {
  "Content-Type": "application/json",
};

/**
 * Interface that represents a SQL save result
 */
export interface SqlSaveStatus {
  /**
   * Number of inserted row
   */
  inserted: number;

  /**
   * Number of updated row
   */
  updated: number;

  /**
   * Number of deleted row
   */
  deleted: number;
}

/**
 * Sql Query configuration
 */
export interface SqlReadQueryInfo {
  /**
   * A list of comma separated fields to select.
   * Examples:
   *  - 'Field1, Field2'
   *  - 't.Field1, t.Field2' - where t is an alias
   *  - 'concat(FirstName, ' ', LastName) FullName, AnotherField' - you can use SQL functions
   *  - 'groupBy|Country, sum(profit) Profit' - aggregated query.
   */
  fields?: string;

  /**
   * A filter expression. Where you can use SQL functions, aliases and parameters
   * Examples:
   *  - "Country = 'UK'"
   *  - "Country = @country AND City = @city"
   *  - "concat(t.FirstName, ' ', t.LastName) = @fullName"
   */
  filter?: string;

  /**
   * A filter parameters used in an expresiion
   * e.g: {country: 'UK', fullName: 'Adam Smith'}
   */
  filterParams?: Record<string, ScalarType>;

  /**
   * Number of rows to skip
   */
  skip?: number;

  /**
   * top rows to take
   */
  top?: number;

  /**
   * Define a sortings fields
   */
  orderBy?: string;

  /**
   * Alias for main table. But default it is undefined
   */
  mainTableAlias?: string;

  /**
   * joins tables together
   * Examples:
   *  - ['InnerJoin', 'Customers c', 't.CustomerId = c.CustomerID'] - inner joins mainTable to Cutomers table
   */
  joins?: [JoinType, string, string, string?][];
}

/**
 * Sql Save operation config
 */
export interface SqlSaveOptions {
  /**
   * save types
   */
  method: "Merge" | "Append" | "BulkInsert";

  /**
   * a batch size for optimization point
   */
  batchSize?: number;
  /**
   * Define a primary key that should be used. Normally primary keys are taken from the table,
   * Use this property only if you want to upsert (merge) data on some other fields
   */
  primaryKeys?: string[];

  /**
   * Report progress on batch saving
   */
  batchProgressFunc?: (processedCount: number, status: SqlSaveStatus) => void;
}

/**
 * Column metadata returned alongside every result set
 */
export interface SqlResultFieldInfo {
  fieldName: string;
  dataType: string;
}

/**
 * A single result set returned by a SQL script or stored procedure.
 * Either `table` or `items` is populated, depending on the requested output type
 */
export interface SqlResultSet {
  table?: TableDto;
  items?: PrimitivesObject[];
  fields?: SqlResultFieldInfo[];
}

export interface SqlQueryResponse extends SqlResultSet {
  message?: string;
  outputParameters?: Record<string, any>;
  resultType: "Table" | "Items";
  /**
   * Result sets after the first one, when a script (several SELECT statements)
   * or a stored procedure returns more than one. The first result set stays in `table` / `items`.
   */
  additionalResultSets?: SqlResultSet[];
}

/**
 * Result of `sqlExecuteMultiple`: every result set of the script as an array of objects
 */
export interface SqlExecuteResult {
  /**
   * All result sets in the order the database returned them.
   * Empty when no statement produced rows (e.g. a plain UPDATE)
   */
  resultSets: ScalarObject[][];
  /**
   * Server message, e.g. "3 records affected."
   */
  message?: string;
  outputParameters?: Record<string, any>;
}

/**
 * Set Base URL for SQL data api
 * @param baseUrl
 */
export function setBaseUrl(baseUrl: string): void {
  SqlDataApi.BaseUrl = baseUrl;
}

/**
 * Set the API key every further call is sent with (`Authorization: Bearer <key>`).
 * The key never travels in the URL.
 * @param apiKey an API key of the SQL Data API server
 */
export function setApiKey(apiKey: string): void {
  SqlDataApi.ApiKey = apiKey;
}

/**
 * Connection settings of one client instance; anything left out falls back to setBaseUrl / setApiKey.
 */
export interface SqlDataApiConfig {
  baseUrl?: string;
  apiKey?: string;
}

/**
 * A connection the API key can use, with the key's access level on it.
 */
export interface SqlConnectionInfo {
  name: string;
  type: "SqlServer" | "PostgreSql" | "SybaseAse";
  description?: string | null;
  access: "None" | "Read" | "Write" | "Admin";
}

/**
 * Thrown by every call that the server (or the transport) refuses.
 * `status` is the HTTP status (0 for a transport failure) and `code` the server's stable error code
 * (`unauthorized`, `access_denied`, `not_found`, `invalid_request`, `database_error`, ...).
 */
export class SqlDataApiError extends Error {
  readonly status: number;
  readonly code?: string;

  constructor(message: string, status = 0, code?: string) {
    super(message);
    this.name = "SqlDataApiError";
    this.status = status;
    this.code = code;
    Object.setPrototypeOf(this, SqlDataApiError.prototype);
  }
}

function toError(res: ServerResponse<unknown>): SqlDataApiError {
  return new SqlDataApiError(
    res.errorMessage || "Http Error",
    res.status,
    res.errorCode
  );
}

function trimBaseUrl(baseUrl?: string): string {
  return (baseUrl || "").replace(/\/+$/, "");
}

/**
 * The connections the API key can use.
 */
export async function getConnections(
  config?: SqlDataApiConfig
): Promise<SqlConnectionInfo[]> {
  const apiKey = config?.apiKey || SqlDataApi.ApiKey;
  const headers: Record<string, string> = {};
  if (apiKey) {
    headers.Authorization = `Bearer ${apiKey}`;
  }
  const res = await httpRequest(
    "GET",
    `${trimBaseUrl(config?.baseUrl || SqlDataApi.BaseUrl)}/api/v1/connections`,
    null,
    { headers }
  );
  if (res.errorMessage) {
    throw toError(res);
  }
  return res.data as SqlConnectionInfo[];
}

/**
 * A factory function that creates SqlDataApi instance
 * @param connectionName connectionName
 * @param config define baseUrl and apiKey (default: the values of setBaseUrl / setApiKey)
 * @returns
 */
export function sqlDataApi(
  connectionName: string,
  config?: SqlDataApiConfig,
  abortSignal?: AbortSignal
): SqlDataApi {
  return new SqlDataApi(
    config?.baseUrl || SqlDataApi.BaseUrl,
    connectionName,
    { apiKey: config?.apiKey || SqlDataApi.ApiKey },
    abortSignal
  );
}

export function dbTypeConverter(): DbTypeConverter {
  return new DbTypeConverter();
}

export type HttpMethod = "GET" | "POST" | "PUT" | "DELETE";

/**
 * One request as handed to a request handler (see `setRequestHandler`).
 */
export interface HttpRequestInfo {
  method: HttpMethod;
  /**
   * Absolute URL, e.g. `${baseUrl}/api/v1/connections/conn/query/dbo.Table`
   */
  url: string;
  /**
   * Raw (NOT serialized) request body; undefined when there is none
   */
  body?: unknown;
  /**
   * Merged headers. "Content-Type: application/json" is added when a body is present and none was given
   */
  headers: Record<string, string>;
  signal?: AbortSignal;
  /**
   * Remaining options passed as `config` to httpRequest (the default transport understands `timeout` in ms
   * and forwards the rest to fetch as RequestInit options: credentials, mode, cache...)
   */
  config?: Record<string, any>;
}

/**
 * A function that performs the HTTP request on behalf of this library.
 * It must never reject: report failures through `errorMessage` (status 0 for transport-level failures).
 */
export type HttpRequestHandler = (
  request: HttpRequestInfo
) => Promise<ServerResponse<any>>;

let requestHandler: HttpRequestHandler = fetchRequestHandler;

/**
 * Replaces the HTTP layer used by every call of this library (query, save, execute, httpGet/httpPost...).
 * Useful when requests have to travel through something other than plain HTTP (e.g. a host bridge).
 * Pass undefined/null to restore the default fetch implementation.
 */
export function setRequestHandler(handler?: HttpRequestHandler | null): void {
  requestHandler = handler || fetchRequestHandler;
}

export function getRequestHandler(): HttpRequestHandler {
  return requestHandler;
}

export function httpRequest<TRequest, TResponse>(
  method: HttpMethod,
  url: string,
  body?: TRequest,
  config?: Record<string, any>
): Promise<ServerResponse<TResponse>> {
  const cfg = config || {};
  const headers: Record<string, string> = { ...(cfg.headers || {}) };
  if (body && !headers["Content-Type"]) {
    headers["Content-Type"] = "application/json";
  }

  // eslint-disable-next-line @typescript-eslint/no-unused-vars
  const { headers: _ignored, signal, ...rest } = cfg;
  const request: HttpRequestInfo = {
    method,
    url,
    body: body || undefined,
    headers,
    signal,
    config: rest,
  };

  return Promise.resolve()
    .then(() => requestHandler(request))
    .then(
      (r) => r as ServerResponse<TResponse>,
      (e): ServerResponse<TResponse> => ({
        isOk: false,
        status: 0,
        statusText: "",
        data: null as any,
        errorMessage: (e && e.message) || "Http Connection Error",
      })
    );
}

async function fetchRequestHandler(
  request: HttpRequestInfo
): Promise<ServerResponse<any>> {
  const { timeout, ...init } = request.config || {};
  const userSignal = request.signal;

  // one controller covers both the caller's signal and the optional timeout
  const controller = new AbortController();
  const onAbort = () => controller.abort();
  let timedOut = false;
  let timer: ReturnType<typeof setTimeout> | undefined;

  if (userSignal) {
    if (userSignal.aborted) {
      controller.abort();
    } else {
      userSignal.addEventListener("abort", onAbort);
    }
  }

  if (timeout > 0) {
    timer = setTimeout(() => {
      timedOut = true;
      controller.abort();
    }, timeout);
  }

  try {
    const response = await fetch(request.url, {
      ...init,
      method: request.method,
      headers: request.headers,
      signal: controller.signal,
      body:
        request.body === undefined
          ? undefined
          : typeof request.body === "object"
          ? JSON.stringify(request.body)
          : String(request.body),
    });

    // parse JSON when possible, otherwise keep the text as is
    const text = await response.text();
    let data: any = text;
    try {
      data = JSON.parse(text);
    } catch {
      // not JSON
    }

    if (response.ok) {
      return {
        data,
        isOk: true,
        status: response.status,
        statusText: response.statusText,
      };
    }

    // making an error more informative: prefer the details from the response body over a statusText
    // the server answers failures as problem+json: { title, status, detail, code }
    const problem = data && typeof data === "object" ? data : undefined;
    let errorMessage =
      (problem ? problem.detail || problem.message || problem.title : data) ||
      response.statusText ||
      `Http Error ${response.status}`;

    if (typeof errorMessage === "object") {
      errorMessage = JSON.stringify(errorMessage);
    }

    return {
      isOk: false,
      status: response.status,
      statusText: response.statusText,
      data: null as any,
      errorMessage,
      errorCode: typeof problem?.code === "string" ? problem.code : undefined,
    };
  } catch (e) {
    let errorMessage = "Http Connection Error";
    if (timedOut) {
      errorMessage = `timeout of ${timeout}ms exceeded`;
    } else if (userSignal?.aborted) {
      errorMessage = "Request cancelled";
    }

    return {
      isOk: false,
      status: 0,
      statusText: "",
      data: null as any,
      errorMessage,
    };
  } finally {
    if (timer) clearTimeout(timer);
    userSignal?.removeEventListener("abort", onAbort);
  }
}

export function httpGet<TResponse>(
  url: string,
  config?: Record<string, any>
): Promise<TResponse> {
  return httpRequest("GET", url, null, config).then((r) => {
    if (!r.errorMessage) {
      return r.data as TResponse;
    }
    throw toError(r);
  });
}

export function httpGetText(
  url: string,
  config?: Record<string, any>
): Promise<string> {
  const headers = config?.headers || {};
  headers["Content-Type"] = "text/plain";

  if (!config) {
    config = {};
  }

  config.headers = headers;

  return httpRequest("GET", url, null, config).then((r) => {
    if (!r.errorMessage) {
      return r.data as string;
    }
    throw toError(r);
  });
}

export function httpPost<TRequest, TResponse>(
  url: string,
  body: TRequest,
  config?: Record<string, any>
): Promise<TResponse> {
  return httpRequest("POST", url, body, config).then((r) => {
    if (!r.errorMessage) {
      return r.data as TResponse;
    }
    throw toError(r);
  });
}

export function httpPut<TRequest, TResponse>(
  url: string,
  body: TRequest,
  config?: Record<string, any>
): Promise<TResponse> {
  return httpRequest("PUT", url, body, config).then((r) => {
    if (!r.errorMessage) {
      return r.data as TResponse;
    }
    throw toError(r);
  });
}

export function httpDelete<TRequest, TResponse>(
  url: string,
  body: TRequest,
  config?: Record<string, any>
): Promise<TResponse> {
  return httpRequest("DELETE", url, body, config).then((r) => {
    if (!r.errorMessage) {
      return r.data as TResponse;
    }
    throw toError(r);
  });
}

/**
 *
 */
export class SqlDataApi {
  private readonly apiKey?: string;

  private queryInfo: SqlReadQueryInfo = {};
  private tableName = "";

  static BaseUrl: string;
  static ApiKey: string;

  constructor(
    private baseUrl: string,
    private connectionName: string,
    config?: { apiKey?: string },
    private abortSignal?: AbortSignal
  ) {
    this.apiKey = config?.apiKey;
  }

  /**
   * `${baseUrl}/api/v1/connections/{connection}/{operation}[/{target}]`
   */
  private url(operation: string, target?: string): string {
    if (!this.connectionName?.length) {
      throw new Error("Connection Name is not specified");
    }
    if (!this.baseUrl?.length) {
      throw new Error("Base URL is not specified");
    }
    const path = `${trimBaseUrl(this.baseUrl)}/api/v1/connections/${encodeURIComponent(
      this.connectionName
    )}/${operation}`;
    return target ? `${path}/${encodeURIComponent(target)}` : path;
  }

  /**
   * Headers (with the API key) and the abort signal of a request
   */
  private httpConfig(): Record<string, any> {
    const headers: Record<string, string> = { ...appHttpHeaders };
    if (this.apiKey) {
      headers.Authorization = `Bearer ${this.apiKey}`;
    }

    const httpConfig: Record<string, any> = { headers };
    if (this.abortSignal) {
      httpConfig.signal = this.abortSignal;
    }
    return httpConfig;
  }

  private async send<TResponse>(
    method: HttpMethod,
    url: string,
    body?: unknown
  ): Promise<TResponse> {
    const res = await httpRequest(method, url, body, this.httpConfig());
    if (res.errorMessage) {
      throw toError(res);
    }
    return res.data as TResponse;
  }

  // fluent API methods
  /**
   * sets filter and returns same
   * - use this method for a fluent API
   * @param filter filter string e.g. "country='UK' or city=@city"
   * @param filterParams filter parameters e.g. {city: 'London'}
   * @returns same SqlDataApi instance
   */
  filter(
    filter: string,
    filterParams?: Record<string, ScalarType>
  ): SqlDataApi {
    this.queryInfo.filter = filter;
    this.queryInfo.filterParams = filterParams;
    return this;
  }

  // fluent API methods
  /**
   * Append filter (with AND) and returns same
   * - use this method for a fluent API
   * @param filter filter string e.g. "country='UK' or city=@city"
   * @param filterParams filter parameters e.g. {city: 'London'}
   * @returns same SqlDataApi instance
   */
  andFilter(
    filter: string,
    filterParams?: Record<string, ScalarType>
  ): SqlDataApi {
    const cf = this.queryInfo.filter || "";
    this.queryInfo.filter = `${cf} ${cf ? " AND " : ""} ${filter}`.trim();
    this.queryInfo.filterParams = {
      ...(this.queryInfo.filterParams || {}),
      ...filterParams,
    };
    return this;
  }

  /**
   * sets fields that you want to setup
   * - use this method for a fluent API
   * @param fields - a a list of fields separated by comma
   * @returns same SqlDataApi instance
   */
  select(fields: string): SqlDataApi {
    this.queryInfo.fields = fields;
    return this;
  }

  orderBy(orderBy: string): SqlDataApi {
    this.queryInfo.orderBy = orderBy;
    return this;
  }

  top(top: number | string): SqlDataApi {
    this.queryInfo.top = +top;
    return this;
  }

  innerJoin(tableName: string, joinCondition: string): SqlDataApi {
    return this.join(JoinType.InnerJoin, tableName, joinCondition);
  }

  leftJoin(tableName: string, joinCondition: string): SqlDataApi {
    return this.join(JoinType.LeftJoin, tableName, joinCondition);
  }

  rightJoin(tableName: string, joinCondition: string): SqlDataApi {
    return this.join(JoinType.RightJoin, tableName, joinCondition);
  }

  join(
    joinType: JoinType,
    tableName: string,
    joinCondition: string,
    joinCondition2?: string
  ): SqlDataApi {
    if (!this.queryInfo.joins) {
      this.queryInfo.joins = [];
    }
    this.queryInfo.joins.push([
      joinType,
      tableName,
      joinCondition,
      joinCondition2,
    ]);
    return this;
  }

  table(name: string): SqlDataApi {
    this.tableName = name;
    return this;
  }
  // end fluent query methods

  /**
   * queries data from SQL Server
   * @returns An array of items
   * @typeParam T Shape of a row, when the caller knows it, e.g. `query<{ count: number }>(...)`.
   * It is not validated at runtime.
   */
  async query<T extends object = ScalarObject>(
    tableOrViewName?: string,
    fieldsOrQuery?: string | SqlReadQueryInfo,
    queryInfoSettings?: SqlReadQueryInfo
  ): Promise<T[]> {
    const qInfo = Object.keys(this.queryInfo).length
      ? this.queryInfo
      : undefined;
    const result = await this._query<T>(
      tableOrViewName || this.tableName,
      fieldsOrQuery || this.queryInfo?.fields,
      queryInfoSettings || qInfo
    );
    // reset query that it is not used in another call
    this.queryInfo = {};

    if (this.abortSignal?.aborted) {
      throw new Error("Request cancelled...");
    }

    return result;
  }

  /**
   * queries data from SQL table/view and returns results as a TableDto
   */
  async queryToTable(
    tableOrViewName: string,
    fieldsOrQuery?: string | SqlReadQueryInfo,
    queryInfoSettings?: SqlReadQueryInfo
  ): Promise<Table<PrimitiveType>> {
    return await this._queryTable(
      tableOrViewName,
      fieldsOrQuery,
      queryInfoSettings
    );
  }

  setAbortSignal(signal?: AbortSignal): SqlDataApi {
    this.abortSignal = signal;
    return this;
  }

  /**
   * Updates data in the table based on filter parameters. A filter is required.
   * @returns Number of rows affected
   */
  async updateData(
    tableName: string,
    updateData: Record<string, ScalarType>,
    filter?: string,
    filterParams?: Record<string, ScalarType>
  ): Promise<number> {
    const dto = {
      updateProperties: this.toPrimitive(updateData || {}),
      filter: {
        filterString: filter,
        filterParameters: this.toPrimitive(filterParams || {}),
      },
    };

    const result = await this.send<SqlSaveStatus>(
      "POST",
      this.url("update", tableName),
      dto
    );
    return result.updated;
  }

  /**
   * Delete records from the table based on filter criteria. A filter is required.
   * @returns Number of rows deleted
   */
  async deleteFrom(
    tableName: string,
    filter?: string,
    filterParams?: Record<string, ScalarType>
  ): Promise<number> {
    const dto = {
      filterString: filter,
      filterParameters: this.toPrimitive(filterParams || {}),
    };

    const result = await this.send<SqlSaveStatus>(
      "POST",
      this.url("delete", tableName),
      dto
    );
    return result.deleted;
  }

  /**
   * Deletes rows from the table based on a primary keys. Only key fields have to be provided
   * @returns success
   */
  async delete(
    tableName: string,
    items: Record<string, ScalarType>[]
  ): Promise<boolean> {
    const itemsToDelete = Array.isArray(items) ? items : [items];
    await this.saveData(tableName, undefined, itemsToDelete);
    return true;
  }

  /**
   * Upsert(Merge), Append or BulkInsert an array of items into the table based on save options
   * If third parameter is an array, it will delete records from the table. Only Key Fields must be provided
   *  Example with a simple default options, that will merge array of items into the table:
   *   - sqlDataApi('someConnection').save('someTable', arrayOfItems)
   * @param tableName table Name
   * @param items an array of items to store. Only primary key fields are mandatory
   * @param itemsToDeleteOrSaveOptions items to delete or SaveOptions object
   * @param saveOptions  SaveOptions Object
   * @returns
   */
  async save(
    tableName: string,
    items: ScalarObject[],
    itemsToDeleteOrSaveOptions?: Record<string, unknown>[] | SqlSaveOptions,
    saveOptions?: SqlSaveOptions
  ): Promise<SqlSaveStatus> {
    let itemsToDelete: Record<string, ScalarType>[] | undefined = undefined;
    if (
      !saveOptions &&
      itemsToDeleteOrSaveOptions &&
      !Array.isArray(itemsToDeleteOrSaveOptions)
    ) {
      saveOptions = itemsToDeleteOrSaveOptions as SqlSaveOptions;
    } else if (
      itemsToDeleteOrSaveOptions &&
      Array.isArray(itemsToDeleteOrSaveOptions)
    ) {
      itemsToDelete = itemsToDeleteOrSaveOptions as Record<
        string,
        ScalarType
      >[];
    }

    return await this.saveData(tableName, items, itemsToDelete, saveOptions);
  }

  /**
   * Saves a single record into the database and returns autogenerated ID field.
   * SQL Table should have Auto Indentity on one of the fields
   * @returns
   */
  async saveWithAutoId(tableName: string, item: ScalarObject): Promise<number> {
    const result = await this.send<{ id: number }>(
      "POST",
      this.url("save-item", tableName),
      this.toPrimitive(item)
    );
    return result.id;
  }

  /**
   * Executes a SQL Query or stored procedure with parameters
   * @returns Raw result (SqlQueryResponse) with a table in it
   */
  async sqlExecuteRaw(
    sql: string,
    params?: ScalarObject,
    paramDirections?: Record<string, string>
  ): Promise<SqlQueryResponse> {
    sql = sql?.trim() || "";
    if (!sql.length) {
      throw new Error("sql text is not provided");
    }
    if (!this.connectionName?.length) {
      throw new Error("connection is not provided");
    }

    if (params) {
      params = this.toPrimitive(params);
    }

    const dto = {
      commandType: /\s/.test(sql) ? "Text" : "StoredProcedure",
      sql,
      params,
      paramDirections,
    } as ExecuteSqlDto;

    return await this.send<SqlQueryResponse>("POST", this.url("execute"), dto);
  }

  /**
   * Runs a script with GO separators batch by batch. A failing batch does not stop the script:
   * every batch reports its own status, result sets and messages.
   * Needs Admin access to the connection.
   */
  async sqlExecuteScript(
    sql: string,
    params?: ScalarObject
  ): Promise<SqlScriptResult> {
    sql = sql?.trim() || "";
    if (!sql.length) {
      throw new Error("sql text is not provided");
    }

    return await this.send<SqlScriptResult>("POST", this.url("execute-script"), {
      sql,
      params: params ? this.toPrimitive(params) : undefined,
    });
  }

  /**
   * The tables, views, procedures and functions of the connection
   */
  async dbObjects(): Promise<SqlDbObjectLink[]> {
    return await this.send<SqlDbObjectLink[]>("GET", this.url("metadata"));
  }

  /**
   * One table, view or procedure
   * @param include what to load: fields, primaryKeys, foreignKeys, indexes, parameters, sqlText
   */
  async dbObject(
    name: string,
    include: string | string[] = ["fields", "primaryKeys"]
  ): Promise<SqlDbObjectInfo> {
    const list = Array.isArray(include) ? include.join(",") : include;
    return await this.send<SqlDbObjectInfo>(
      "GET",
      `${this.url("metadata", name)}?include=${encodeURIComponent(list)}`
    );
  }

  /**
   * Executes a SQL Query or stored procedure with parameters
   * @returns result as an array of objects
   * @typeParam T Shape of a row, when the caller knows it. It is not validated at runtime.
   */
  async sqlExecute<T extends object = ScalarObject>(
    sql: string,
    params?: ScalarObject
  ): Promise<T[]> {
    const response = await this.sqlExecuteRaw(sql, params);
    return response ? fromTable<T>(response.table as TableDto) : [];
  }

  /**
   * Executes a SQL script (several statements) or a stored procedure that returns more than one result set
   * @returns every result set as an array of objects, plus the server message and output parameters
   */
  async sqlExecuteMultiple(
    sql: string,
    params?: ScalarObject,
    paramDirections?: Record<string, string>
  ): Promise<SqlExecuteResult> {
    const response = await this.sqlExecuteRaw(sql, params, paramDirections);
    if (!response) {
      return { resultSets: [] };
    }

    const resultSets = [response, ...(response.additionalResultSets || [])]
      // a statement without rows (UPDATE/DELETE) comes back as a table with no columns
      .filter((set) => set.items || set.table?.fieldNames?.length)
      .map((set) =>
        set.table ? (fromTable(set.table) as ScalarObject[]) : (set.items as ScalarObject[])
      );

    return {
      resultSets,
      message: response.message,
      outputParameters: response.outputParameters,
    };
  }

  private async saveData(
    tableName: string,
    items?: Record<string, ScalarType>[],
    itemsToDelete?: Record<string, ScalarType>[],
    saveOptions?: SqlSaveOptions
  ): Promise<SqlSaveStatus> {
    const maxTableSize = 1500000;
    const maxRowsCount = saveOptions?.batchSize || 10000;
    const primaryKeys = saveOptions?.primaryKeys || undefined;
    const batchSavedFunc = saveOptions?.batchProgressFunc;
    const saveMethod =
      saveOptions?.method?.toLowerCase() === "append"
        ? "append"
        : saveOptions?.method?.toLowerCase() === "bulkinsert"
        ? "bulk-insert"
        : "save";

    const url = this.url(saveMethod, tableName);
    const status: SqlSaveStatus = {
      inserted: 0,
      updated: 0,
      deleted: 0,
    };

    itemsToDelete = itemsToDelete?.map((r) => this.toPrimitive(r));

    if (!items || !items.length) {
      if (itemsToDelete?.length) {
        return await this.send<SqlSaveStatus>("POST", url, { itemsToDelete });
      } else {
        return status;
      }
    } else {
      const table = toTable(items) as TableDto;

      ///////////////

      const allRows = table.rows;

      const body = {
        tableData: {
          fieldNames: table.fieldNames,
          rows: [],
        } as TableDto,
        itemsToDelete,
        primaryKeys,
      };

      let currentIndex = -1;
      let currentSize = 0;

      while (++currentIndex < allRows.length) {
        const row = allRows[currentIndex];
        body.tableData.rows.push(row);
        currentSize += JSON.stringify(allRows[currentIndex]).length;

        if (
          currentIndex + 1 >= allRows.length ||
          body.tableData.rows.length >= maxRowsCount ||
          currentSize > maxTableSize
        ) {
          if (this.abortSignal?.aborted) break;

          const singleStatus = await this.send<SqlSaveStatus>("POST", url, body);

          if (typeof batchSavedFunc === "function") {
            batchSavedFunc(currentIndex + 1, singleStatus);
          }

          status.inserted += singleStatus.inserted;
          status.updated += singleStatus.updated;
          status.deleted += singleStatus.deleted;
          currentSize = 0;
          body.tableData.rows = [];
          // deletions travel once, with the first batch
          body.itemsToDelete = undefined;
        }
      }

      return status;
    }
  }

  private toPrimitive(obj: ScalarObject): PrimitivesObject {
    const scalarToPrimitive = (
      val: ScalarType | ScalarType[]
    ): PrimitiveType | PrimitiveType[] => {
      if (Array.isArray(val)) {
        return val.map((v) => scalarToPrimitive(v)) as PrimitiveType[];
      }
      return val instanceof Date ? `dt(${dateToString(val)})` : val;
    };

    const result: PrimitivesObject = {};
    Object.keys(obj).forEach(
      (k) => (result[k] = scalarToPrimitive(obj[k]) as PrimitiveType)
    );

    return result;
  }

  private async _query<T extends object = ScalarObject>(
    tableOrViewName: string,
    fieldsOrQuery?: string | SqlReadQueryInfo,
    queryInfoSettings?: SqlReadQueryInfo
  ): Promise<T[]> {
    const table = await this._queryTable(
      tableOrViewName,
      fieldsOrQuery,
      queryInfoSettings
    );
    return fromTable<T>(table);
  }

  private async _queryTable(
    tableOrViewName: string,
    fieldsOrQuery?: string | SqlReadQueryInfo,
    queryInfoSettings?: SqlReadQueryInfo
  ): Promise<Table<PrimitiveType>> {
    if (!tableOrViewName?.length) {
      return Promise.reject(new Error("Table Name is not specified"));
    }

    let queryInfo = queryInfoSettings;

    if (!queryInfo && typeof fieldsOrQuery === "object") {
      queryInfo = fieldsOrQuery;
    }

    queryInfo = queryInfo || ({} as SqlReadQueryInfo);

    const fields =
      typeof fieldsOrQuery === "string" &&
      fieldsOrQuery &&
      fieldsOrQuery !== "*"
        ? (fieldsOrQuery as string)
        : queryInfo?.fields;

    function extractNameAndAlias(tableOrViewWithAlias: string): {
      name: string;
      alias?: string;
    } {
      tableOrViewWithAlias = tableOrViewWithAlias.trim();
      return {
        alias:
          tableOrViewWithAlias.indexOf(" ") > 0
            ? tableOrViewWithAlias
                .substring(tableOrViewWithAlias.lastIndexOf(" "))
                .trim()
            : undefined,

        name:
          tableOrViewWithAlias.indexOf(" ") > 0
            ? tableOrViewWithAlias
                .substring(0, tableOrViewWithAlias.indexOf(" "))
                .trim()
            : tableOrViewWithAlias.trim(),
      };
    }

    function join(
      joins: TableJoinDto[],
      joinType: JoinType,
      tableOrViewWithAlias: string,
      joinCondition: string,
      joinCondition2?: string
    ): TableJoinDto[] {
      const nameAlias = extractNameAndAlias(tableOrViewWithAlias);
      joins.push({
        joinType,
        tableAlias: nameAlias.alias,
        tableName: nameAlias.name,
        joinCondition,
        joinCondition2,
      });
      return joins;
    }

    const mainTable = extractNameAndAlias(tableOrViewName);
    const tablesJoin: TableJoinDto[] = [];

    if (queryInfo.joins && queryInfo.joins.length) {
      for (const j of queryInfo.joins) {
        join(tablesJoin, j[0] as JoinType, j[1], j[2], j[3]);
      }
    }

    const filterParams = queryInfo.filterParams
      ? this.toPrimitive(queryInfo.filterParams)
      : undefined;

    const request = {
      select: fields?.length ? fields : undefined,
      filterString: queryInfo.filter || undefined,
      filterParameters: filterParams || undefined,
      skip: queryInfo.skip || undefined,
      top: queryInfo.top || undefined,
      orderBy: queryInfo.orderBy || undefined,
      mainTableAlias: mainTable.alias || queryInfo.mainTableAlias || undefined,
      tablesJoin: tablesJoin?.length ? tablesJoin : undefined,
    } as RequestSqlQueryInfo;

    const response = await this.send<SqlQueryResponse>(
      "POST",
      this.url("query", mainTable.name),
      request
    );
    return response.table as TableDto;
  }
}

interface ExecuteSqlDto {
  commandType?: "Text" | "StoredProcedure";
  sql?: string;
  params?: ScalarObject;
  paramDirections?: Record<string, string>;
}

/**
 * The result of a single HTTP request as seen by this library. Never thrown; `errorMessage` signals failure.
 */
export interface ServerResponse<T> {
  data: T;
  isOk?: boolean;
  status: number;
  statusText: string;
  errorMessage?: string;
  /**
   * The server's stable error code (`access_denied`, `not_found`, ...) when it sent one
   */
  errorCode?: string;
}

/**
 * A table, view, procedure or function of a connection
 */
export interface SqlDbObjectLink {
  schemaName: string;
  objectName: string;
  objectType: "Table" | "View" | "Procedure" | "Function";
}

/**
 * A database object with the parts that were asked for
 */
export interface SqlDbObjectInfo extends SqlDbObjectLink {
  fields?: Record<string, any>[] | null;
  primaryKeys?: Record<string, any>[] | null;
  foreignKeys?: Record<string, any>[] | null;
  indexes?: Record<string, any>[] | null;
  parameters?: Record<string, any>[] | null;
  sqlText?: string | null;
}

/**
 * A message the database returned while running a batch: PRINT / NOTICE output, a row count or an error
 */
export interface SqlScriptMessage {
  kind: "info" | "warning" | "rowsAffected" | "error";
  text: string;
  line?: number | null;
  number?: number | null;
  sqlState?: string | null;
  severity?: number | null;
  rowCount?: number | null;
}

/**
 * Outcome of one batch of a script
 */
export interface SqlScriptBatch {
  index: number;
  iteration: number;
  startLine: number;
  endLine: number;
  status: "succeeded" | "failed" | "cancelled" | "skipped";
  elapsedMs: number;
  resultSets: SqlResultSet[];
  messages: SqlScriptMessage[];
}

/**
 * Outcome of a whole script
 */
export interface SqlScriptResult {
  batches: SqlScriptBatch[];
  messages: SqlScriptMessage[];
  batchCount: number;
  succeeded: number;
  failed: number;
  cancelled: boolean;
  elapsedMs: number;
}

interface RequestSqlQueryInfo {
  select?: string;
  filterString?: string;
  filterParameters?: PrimitivesObject;
  skip?: number;
  top?: number;
  orderBy?: string;
  mainTableAlias?: string;
  tablesJoin?: TableJoinDto[];
}
