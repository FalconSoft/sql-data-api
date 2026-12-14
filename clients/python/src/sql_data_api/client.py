from __future__ import annotations

import datetime as _dt
import decimal
import json
import uuid
from dataclasses import dataclass, field
from typing import Any, Callable, Dict, Iterable, List, Mapping, Optional, Sequence, Tuple, Union
from urllib.parse import quote, urlsplit

from .errors import SqlDataApiError
from .transport import Request, Response, Transport, urllib_transport

Row = Dict[str, Any]
Params = Mapping[str, Any]
#: ``(join type, "table alias", condition)``; the join type is ``inner``, ``left``, ``right`` or ``full``.
Join = Tuple[str, str, str]

_JOIN_TYPES = {
    "inner": "InnerJoin",
    "left": "LeftJoin",
    "right": "RightJoin",
    "full": "FullJoin",
    "innerjoin": "InnerJoin",
    "leftjoin": "LeftJoin",
    "rightjoin": "RightJoin",
    "fulljoin": "FullJoin",
}
_SAVE_OPERATIONS = {"merge": "save", "append": "append", "bulkinsert": "bulk-insert"}
_MAX_BATCH_CHARS = 1_500_000


@dataclass(frozen=True)
class SaveStatus:
    """How many rows a save inserted, updated and deleted."""

    inserted: int = 0
    updated: int = 0
    deleted: int = 0


@dataclass(frozen=True)
class ExecuteResult:
    """Everything a statement or stored procedure returned."""

    result_sets: List[List[Row]] = field(default_factory=list)
    message: Optional[str] = None
    output_parameters: Dict[str, Any] = field(default_factory=dict)


class SqlDataApi:
    """A client bound to one connection of a SQL Data API server.

    :param base_url: where the server is, e.g. ``https://sql-data-api.example.com``
    :param connection: the name of one of the server's connections
    :param api_key: the API key; sent in the ``Authorization`` header, never in a URL.
        Leave it out for connections the server opened for anonymous reading.
    :param timeout: seconds to wait for a reply
    :param transport: replaces the HTTP layer (see :data:`sql_data_api.Transport`)
    """

    def __init__(
        self,
        base_url: str,
        connection: str,
        api_key: Optional[str] = None,
        *,
        timeout: Optional[float] = 100.0,
        transport: Optional[Transport] = None,
    ) -> None:
        if not connection:
            raise ValueError("connection is required")
        self._http = _Http(base_url, api_key, timeout, transport)
        self.connection = connection

    # ---------------------------------------------------------------- query

    def query(
        self,
        table: str,
        select: Union[str, Sequence[str], None] = None,
        *,
        filter: Optional[str] = None,
        params: Optional[Params] = None,
        order_by: Optional[str] = None,
        top: Optional[int] = None,
        skip: Optional[int] = None,
        joins: Optional[Iterable[Join]] = None,
    ) -> List[Row]:
        """Reads rows of a table or view. Needs Read access.

        :param table: the table or view, optionally with an alias: ``"dbo.Customers c"``
        :param select: fields, as a list or a comma-separated string; expressions and
            aggregates are allowed; prefix a field with ``groupBy|`` to group by it
            (``"groupBy|country, count(*) as n"``). Everything when omitted.
        :param filter: a filter expression with ``@name`` parameters: ``"country = @c and amount > @min"``
        :param params: values of the filter's parameters
        :param order_by: ``"name"``, ``"amount desc, name"``
        :param joins: ``[("left", "dbo.Orders o", "o.customer_id = c.id")]``
        :returns: a list of dictionaries; date columns are ``datetime`` / ``date`` values
        """
        return _from_table(self.query_to_table(
            table, select, filter=filter, params=params, order_by=order_by, top=top, skip=skip, joins=joins))

    def query_to_table(
        self,
        table: str,
        select: Union[str, Sequence[str], None] = None,
        *,
        filter: Optional[str] = None,
        params: Optional[Params] = None,
        order_by: Optional[str] = None,
        top: Optional[int] = None,
        skip: Optional[int] = None,
        joins: Optional[Iterable[Join]] = None,
    ) -> Dict[str, Any]:
        """Like :meth:`query`, but returns the table as the server sent it:
        ``{"fieldNames": [...], "fieldDataTypes": [...], "rows": [[...], ...]}``."""
        name, alias = _name_and_alias(table)
        if select is not None and not isinstance(select, str):
            select = ", ".join(select)

        body = _without_nones({
            "select": select or None,
            "filterString": filter or None,
            "filterParameters": _encode_params(params) if params else None,
            "orderBy": order_by or None,
            "top": top,
            "skip": skip,
            "mainTableAlias": alias,
            "tablesJoin": [_join_dto(join) for join in joins] if joins else None,
        })
        response = self._post("query", name, body)
        return (response or {}).get("table") or {"fieldNames": [], "fieldDataTypes": [], "rows": []}

    # ----------------------------------------------------------------- save

    def save(
        self,
        table: str,
        items: Sequence[Row],
        *,
        items_to_delete: Optional[Sequence[Row]] = None,
        method: str = "Merge",
        primary_keys: Optional[Sequence[str]] = None,
        batch_size: int = 10000,
        on_batch: Optional[Callable[[int, SaveStatus], None]] = None,
    ) -> SaveStatus:
        """Saves rows into a table. Needs Write access.

        :param items: rows as dictionaries
        :param method: ``"Merge"`` inserts new rows and updates existing ones by key,
            ``"Append"`` inserts, ``"BulkInsert"`` inserts with the database's bulk loader
        :param items_to_delete: rows to delete by key (only key fields are needed); Merge only
        :param primary_keys: the key fields, for a table that has no primary key; Merge only
        :param batch_size: rows per request
        :param on_batch: called after every request with the rows sent so far and that request's status
        """
        operation = _SAVE_OPERATIONS.get(method.replace("-", "").replace("_", "").lower())
        if operation is None:
            raise ValueError("method must be 'Merge', 'Append' or 'BulkInsert'")
        if batch_size < 1:
            raise ValueError("batch_size must be positive")

        deletions = [_encode_row(item) for item in items_to_delete] if items_to_delete else None
        extras = _without_nones({"primaryKeys": list(primary_keys) if primary_keys else None})
        total = SaveStatus()

        if not items:
            if not deletions:
                return total
            return _save_status(self._post(operation, table, {"itemsToDelete": deletions}))

        field_names = _field_names(items)
        batch: List[List[Any]] = []
        size = 0
        for index, item in enumerate(items):
            row = [_encode_value(item.get(name)) for name in field_names]
            batch.append(row)
            size += len(json.dumps(row, allow_nan=False))
            if len(batch) >= batch_size or size > _MAX_BATCH_CHARS or index == len(items) - 1:
                body = dict(extras, tableData={"fieldNames": field_names, "rows": batch})
                if deletions:
                    # deletions travel once, with the first batch
                    body["itemsToDelete"] = deletions
                    deletions = None
                status = _save_status(self._post(operation, table, body))
                total = SaveStatus(
                    total.inserted + status.inserted, total.updated + status.updated, total.deleted + status.deleted)
                if on_batch:
                    on_batch(index + 1, status)
                batch, size = [], 0

        return total

    def save_with_auto_id(self, table: str, item: Row) -> Optional[int]:
        """Inserts one row and returns the identity value the database generated. Needs Write access."""
        return (self._post("save-item", table, _encode_params(item)) or {}).get("id")

    def update_data(self, table: str, values: Row, filter: str, params: Optional[Params] = None) -> int:
        """Sets ``values`` on the rows the filter selects; returns how many were updated. Needs Write access."""
        body = {
            "updateProperties": _encode_params(values),
            "filter": {"filterString": filter, "filterParameters": _encode_params(params or {})},
        }
        return _save_status(self._post("update", table, body)).updated

    def delete(self, table: str, items: Sequence[Row]) -> int:
        """Deletes rows by key (only key fields are needed); returns how many were deleted. Needs Write access."""
        return self.save(table, [], items_to_delete=items).deleted

    def delete_from(self, table: str, filter: str, params: Optional[Params] = None) -> int:
        """Deletes the rows the filter selects; returns how many were deleted. Needs Write access."""
        body = {"filterString": filter, "filterParameters": _encode_params(params or {})}
        return _save_status(self._post("delete", table, body)).deleted

    # -------------------------------------------------------------- execute

    def sql_execute(self, sql: str, params: Optional[Params] = None) -> List[Row]:
        """Runs a SQL statement, or a stored procedure when ``sql`` is a name without white space,
        and returns the first result set. A procedure needs Write access, SQL text needs Admin."""
        sets = self.sql_execute_multiple(sql, params).result_sets
        return sets[0] if sets else []

    def sql_execute_multiple(
        self, sql: str, params: Optional[Params] = None, param_directions: Optional[Mapping[str, str]] = None
    ) -> ExecuteResult:
        """Like :meth:`sql_execute`, with every result set, the server's message and output parameters."""
        response = self.sql_execute_raw(sql, params, param_directions) or {}
        sets = [response] + list(response.get("additionalResultSets") or [])
        result_sets = [
            _from_table(one["table"]) if one.get("table") else list(one.get("items") or [])
            for one in sets
            # a statement without rows (UPDATE, DELETE) comes back as a table with no columns
            if one.get("items") or (one.get("table") or {}).get("fieldNames")
        ]
        return ExecuteResult(result_sets, response.get("message"), dict(response.get("outputParameters") or {}))

    def sql_execute_raw(
        self, sql: str, params: Optional[Params] = None, param_directions: Optional[Mapping[str, str]] = None
    ) -> Dict[str, Any]:
        """Like :meth:`sql_execute`, returning the server's response untouched."""
        sql = (sql or "").strip()
        if not sql:
            raise ValueError("sql is required")
        body = _without_nones({
            "commandType": "Text" if any(ch.isspace() for ch in sql) else "StoredProcedure",
            "sql": sql,
            "params": _encode_params(params) if params else None,
            "paramDirections": dict(param_directions) if param_directions else None,
        })
        return self._post("execute", None, body)

    def sql_execute_script(self, sql: str, params: Optional[Params] = None) -> Dict[str, Any]:
        """Runs a script batch by batch (``GO`` separates batches on SQL Server). A failing batch does not
        raise: every batch reports its own status, result sets and messages. Needs Admin access."""
        sql = (sql or "").strip()
        if not sql:
            raise ValueError("sql is required")
        return self._post("execute-script", None, _without_nones(
            {"sql": sql, "params": _encode_params(params) if params else None}))

    # ------------------------------------------------------------- metadata

    def db_objects(self) -> List[Dict[str, Any]]:
        """The tables, views, procedures and functions of the connection. Needs Read access."""
        return self._http.send("GET", self._path("metadata")) or []

    def db_object(self, name: str, include: Union[str, Sequence[str]] = ("fields", "primaryKeys")) -> Dict[str, Any]:
        """One table, view or procedure.

        :param include: the parts to load: fields, primaryKeys, foreignKeys, indexes, parameters, sqlText
        """
        parts = include if isinstance(include, str) else ",".join(include)
        return self._http.send("GET", f"{self._path('metadata', name)}?include={quote(parts, safe='')}")

    # ------------------------------------------------------------ internals

    def _path(self, operation: str, target: Optional[str] = None) -> str:
        path = f"/api/v1/connections/{quote(self.connection, safe='')}/{operation}"
        return f"{path}/{quote(target, safe='')}" if target else path

    def _post(self, operation: str, target: Optional[str], body: Any) -> Any:
        return self._http.send("POST", self._path(operation, target), body)


def get_connections(
    base_url: str,
    api_key: Optional[str] = None,
    *,
    timeout: Optional[float] = 100.0,
    transport: Optional[Transport] = None,
) -> List[Dict[str, Any]]:
    """The connections the key can use: ``[{"name", "type", "description", "access"}]``."""
    return _Http(base_url, api_key, timeout, transport).send("GET", "/api/v1/connections") or []


class _Http:
    def __init__(self, base_url: str, api_key: Optional[str], timeout: Optional[float], transport: Optional[Transport]):
        base_url = (base_url or "").strip().rstrip("/")
        parts = urlsplit(base_url)
        if parts.scheme not in ("http", "https") or not parts.netloc:
            raise ValueError("base_url must be an http:// or https:// URL")
        self.base_url = base_url
        self.api_key = api_key
        self.timeout = timeout
        self.transport: Transport = transport or urllib_transport

    def send(self, method: str, path: str, body: Any = None) -> Any:
        headers = {"Accept": "application/json"}
        if self.api_key:
            headers["Authorization"] = f"Bearer {self.api_key}"
        response = self.transport(Request(method, self.base_url + path, headers, body, self.timeout))
        if 200 <= response.status < 300:
            return response.body
        raise _error(response)


def _error(response: Response) -> SqlDataApiError:
    problem = response.body
    if isinstance(problem, dict):
        message = problem.get("detail") or problem.get("message") or problem.get("title")
        return SqlDataApiError(message or f"HTTP {response.status}", response.status, problem.get("code"))
    text = problem.strip() if isinstance(problem, str) else ""
    return SqlDataApiError(text[:500] or f"HTTP {response.status}", response.status, None)


def _save_status(response: Any) -> SaveStatus:
    response = response or {}
    return SaveStatus(
        int(response.get("inserted") or 0), int(response.get("updated") or 0), int(response.get("deleted") or 0))


def _name_and_alias(table: str) -> Tuple[str, Optional[str]]:
    table = (table or "").strip()
    if not table:
        raise ValueError("table is required")
    if " " in table:
        return table[: table.index(" ")], table[table.rindex(" ") + 1:]
    return table, None


def _join_dto(join: Join) -> Dict[str, Any]:
    kind, table, condition = join
    join_type = _JOIN_TYPES.get(str(kind).replace(" ", "").replace("_", "").lower())
    if join_type is None:
        raise ValueError("join type must be 'inner', 'left', 'right' or 'full'")
    name, alias = _name_and_alias(table)
    return _without_nones({"joinType": join_type, "tableName": name, "tableAlias": alias, "joinCondition": condition})


def _field_names(items: Sequence[Row]) -> List[str]:
    names: Dict[str, None] = {}
    for item in items:
        for name in item:
            names.setdefault(name)
    return list(names)


def _without_nones(values: Dict[str, Any]) -> Dict[str, Any]:
    return {key: value for key, value in values.items() if value is not None}


def _iso(value: Union[_dt.datetime, _dt.date, _dt.time]) -> str:
    if isinstance(value, _dt.datetime):
        return value.isoformat(timespec="milliseconds")
    return value.isoformat()


def _encode_value(value: Any) -> Any:
    """A value of a row: dates travel as ISO strings."""
    if value is None or isinstance(value, (str, bool, int, float)):
        return value
    if isinstance(value, (_dt.datetime, _dt.date, _dt.time)):
        return _iso(value)
    if isinstance(value, decimal.Decimal):
        return float(value)
    if isinstance(value, uuid.UUID):
        return str(value)
    raise TypeError(f"Values of type {type(value).__name__} cannot be sent")


def _encode_param(value: Any) -> Any:
    """A parameter: dates are marked as ``dt(...)`` so the server binds them as dates, not text."""
    if isinstance(value, (_dt.datetime, _dt.date)):
        return f"dt({_iso(value)})"
    if isinstance(value, (list, tuple, set, frozenset)):
        return [_encode_param(one) for one in value]
    return _encode_value(value)


def _encode_params(values: Params) -> Dict[str, Any]:
    return {name: _encode_param(value) for name, value in values.items()}


def _encode_row(values: Row) -> Dict[str, Any]:
    return {name: _encode_param(value) for name, value in values.items()}


def _parse_date(value: Any, date_only: bool) -> Any:
    if not isinstance(value, str) or not value:
        return value
    text = value[:-1] if value.endswith("Z") else value
    try:
        parsed = _dt.datetime.fromisoformat(text)
    except ValueError:
        return value
    return parsed.date() if date_only else parsed


def _from_table(table: Optional[Mapping[str, Any]]) -> List[Row]:
    if not table:
        return []
    names = table.get("fieldNames") or []
    types = table.get("fieldDataTypes") or []
    dates = {index: kind == "Date" for index, kind in enumerate(types) if kind in ("Date", "DateTime")}
    rows: List[Row] = []
    for values in table.get("rows") or []:
        row = dict(zip(names, values))
        for index, date_only in dates.items():
            if index < len(names):
                row[names[index]] = _parse_date(values[index], date_only)
        rows.append(row)
    return rows
