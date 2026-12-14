"""What the client puts on the wire: API v1 routes, the key in a header only, typed errors."""

from __future__ import annotations

import copy
import datetime as dt
import decimal
import uuid

import pytest

from sql_data_api import Request, Response, SaveStatus, SqlDataApi, SqlDataApiError, get_connections

KEY = "secret-key"
TABLE = {"fieldNames": ["id", "born", "seen"], "fieldDataTypes": ["WholeNumber", "Date", "DateTime"],
         "rows": [[1, "2001-02-03T00:00:00", "2024-01-15T10:30:00"], [2, None, None]]}


class FakeServer:
    def __init__(self, body=None, status=200):
        self.requests = []
        self.body = body
        self.status = status

    def __call__(self, request: Request) -> Response:
        self.requests.append(copy.deepcopy(request))
        return Response(self.status, self.body)

    @property
    def last(self) -> Request:
        return self.requests[-1]


def client(server, connection="sales", api_key=KEY):
    return SqlDataApi("http://h/", connection, api_key, transport=server)


def test_query_posts_to_the_query_route_with_the_filter_and_alias():
    server = FakeServer({"resultType": "Table", "table": TABLE})

    rows = client(server).query(
        "dbo.Customers c", ["c.id", "c.born"], filter="c.country = @c", params={"c": "UK"},
        order_by="c.id desc", top=5, skip=10, joins=[("left", "dbo.Orders o", "o.customer_id = c.id")])

    assert server.last.method == "POST"
    assert server.last.url == "http://h/api/v1/connections/sales/query/dbo.Customers"
    assert server.last.body == {
        "select": "c.id, c.born",
        "filterString": "c.country = @c",
        "filterParameters": {"c": "UK"},
        "orderBy": "c.id desc",
        "top": 5,
        "skip": 10,
        "mainTableAlias": "c",
        "tablesJoin": [{"joinType": "LeftJoin", "tableName": "dbo.Orders", "tableAlias": "o",
                        "joinCondition": "o.customer_id = c.id"}],
    }
    assert rows == [
        {"id": 1, "born": dt.date(2001, 2, 3), "seen": dt.datetime(2024, 1, 15, 10, 30)},
        {"id": 2, "born": None, "seen": None},
    ]


def test_the_key_is_sent_as_a_bearer_header_and_nowhere_else():
    server = FakeServer({"resultType": "Table", "table": TABLE})
    api = client(server)

    api.query("dbo.T")
    api.sql_execute("select 1")
    api.save("dbo.T", [{"id": 1}])
    api.db_objects()
    get_connections("http://h", KEY, transport=server)

    assert len(server.requests) == 5
    for request in server.requests:
        assert request.headers["Authorization"] == f"Bearer {KEY}"
        assert KEY not in request.url
        assert "?" not in request.url
        assert KEY not in repr(request.body)


def test_no_key_means_no_authorization_header():
    server = FakeServer({"table": TABLE})

    client(server, api_key=None).query("dbo.T")

    assert "Authorization" not in server.last.headers


def test_names_are_encoded_in_the_route():
    server = FakeServer({"table": TABLE})

    client(server, connection="my conn").query("dbo.Orders#1")

    assert server.last.url == "http://h/api/v1/connections/my%20conn/query/dbo.Orders%231"


def test_save_methods_map_to_routes_and_rows_travel_as_a_table():
    server = FakeServer({"inserted": 2, "updated": 1, "deleted": 0})
    api = client(server)
    day = dt.datetime(2024, 1, 15, 10, 30)
    items = [{"id": 1, "name": "A", "on": day}, {"id": 2, "amount": decimal.Decimal("1.5"), "ref": uuid.UUID(int=1)}]

    status = api.save("dbo.T", items)
    api.save("dbo.T", items, method="Append")
    api.save("dbo.T", items, method="BulkInsert")

    assert status == SaveStatus(2, 1, 0)
    assert [r.url.rsplit("/connections/sales/")[1] for r in server.requests] == [
        "save/dbo.T", "append/dbo.T", "bulk-insert/dbo.T"]
    assert server.requests[0].body == {"tableData": {
        "fieldNames": ["id", "name", "on", "amount", "ref"],
        "rows": [[1, "A", "2024-01-15T10:30:00.000", None, None],
                 [2, None, None, 1.5, "00000000-0000-0000-0000-000000000001"]],
    }}


def test_save_sends_batches_and_deletions_once():
    server = FakeServer({"inserted": 2, "updated": 0, "deleted": 1})
    seen = []

    status = client(server).save(
        "dbo.T", [{"id": n} for n in range(5)], items_to_delete=[{"id": 9}], primary_keys=["id"],
        batch_size=2, on_batch=lambda sent, one: seen.append(sent))

    assert [len(r.body["tableData"]["rows"]) for r in server.requests] == [2, 2, 1]
    assert ["itemsToDelete" in r.body for r in server.requests] == [True, False, False]
    assert all(r.body["primaryKeys"] == ["id"] for r in server.requests)
    assert seen == [2, 4, 5]
    assert status == SaveStatus(6, 0, 3)


def test_save_of_nothing_sends_nothing():
    server = FakeServer()

    assert client(server).save("dbo.T", []) == SaveStatus()
    assert server.requests == []


def test_update_delete_and_save_with_auto_id():
    server = FakeServer({"inserted": 0, "updated": 3, "deleted": 2, "id": 42})
    api = client(server)

    assert api.update_data("dbo.T", {"name": "x"}, "id > @id", {"id": 1}) == 3
    assert api.delete_from("dbo.T", "on < @d", {"d": dt.date(2024, 1, 1)}) == 2
    assert api.delete("dbo.T", [{"id": 7}]) == 2
    assert api.save_with_auto_id("dbo.T", {"name": "x"}) == 42

    assert [r.url.rsplit("/connections/sales/")[1] for r in server.requests] == [
        "update/dbo.T", "delete/dbo.T", "save/dbo.T", "save-item/dbo.T"]
    assert server.requests[0].body == {
        "updateProperties": {"name": "x"}, "filter": {"filterString": "id > @id", "filterParameters": {"id": 1}}}
    assert server.requests[1].body == {"filterString": "on < @d", "filterParameters": {"d": "dt(2024-01-01)"}}
    assert server.requests[2].body == {"itemsToDelete": [{"id": 7}]}
    assert server.requests[3].body == {"name": "x"}


def test_execute_picks_procedure_or_text_and_reads_every_result_set():
    server = FakeServer({
        "table": {"fieldNames": ["n"], "rows": [[1]]},
        "additionalResultSets": [{"table": {"fieldNames": [], "rows": []}}, {"items": [{"m": 2}]}],
        "message": "done", "outputParameters": {"total": 5},
    })
    api = client(server)

    assert api.sql_execute("dbo.MyProcedure", {"a": 1, "ids": [1, 2]}) == [{"n": 1}]
    result = api.sql_execute_multiple("select\n1", param_directions={"total": "Output"})
    api.sql_execute_script("select 1\nGO\nselect 2")

    assert server.requests[0].body == {
        "commandType": "StoredProcedure", "sql": "dbo.MyProcedure", "params": {"a": 1, "ids": [1, 2]}}
    assert server.requests[1].body == {"commandType": "Text", "sql": "select\n1", "paramDirections": {"total": "Output"}}
    assert server.requests[2].url == "http://h/api/v1/connections/sales/execute-script"
    assert result.result_sets == [[{"n": 1}], [{"m": 2}]]
    assert (result.message, result.output_parameters) == ("done", {"total": 5})


def test_metadata_and_connections_use_get():
    server = FakeServer([])
    api = client(server)

    api.db_objects()
    api.db_object("dbo.T", ["fields", "sqlText"])
    get_connections("http://h/", KEY, transport=server)

    assert [(r.method, r.url, r.body) for r in server.requests] == [
        ("GET", "http://h/api/v1/connections/sales/metadata", None),
        ("GET", "http://h/api/v1/connections/sales/metadata/dbo.T?include=fields%2CsqlText", None),
        ("GET", "http://h/api/v1/connections", None),
    ]


def test_a_refusal_raises_with_the_status_and_the_servers_code():
    server = FakeServer({"title": "Forbidden", "status": 403, "detail": "You have Read.", "code": "access_denied"}, 403)

    with pytest.raises(SqlDataApiError) as raised:
        client(server).save("dbo.T", [{"id": 1}])

    assert (raised.value.status, raised.value.code, str(raised.value)) == (403, "access_denied", "You have Read.")


def test_a_reply_that_is_not_a_problem_document_still_raises():
    with pytest.raises(SqlDataApiError) as raised:
        client(FakeServer("<html>Bad Gateway</html>", 502)).query("dbo.T")

    assert (raised.value.status, raised.value.code) == (502, None)


@pytest.mark.parametrize("url", ["", "ftp://h", "file:///etc/passwd", "h:5000", "//h"])
def test_only_http_urls_are_accepted(url):
    with pytest.raises(ValueError):
        SqlDataApi(url, "c")


def test_values_that_cannot_be_sent_are_refused_before_any_request():
    server = FakeServer()

    with pytest.raises(TypeError):
        client(server).save("dbo.T", [{"id": object()}])
    with pytest.raises(ValueError):
        client(server).save("dbo.T", [{"id": 1}], method="Upsert")
    with pytest.raises(ValueError):
        client(server).query("dbo.T", joins=[("cross", "dbo.B b", "1 = 1")])

    assert server.requests == []


def test_an_unreachable_server_is_a_status_zero_error():
    api = SqlDataApi("http://127.0.0.1:9", "c", timeout=2)

    with pytest.raises(SqlDataApiError) as raised:
        api.query("dbo.T")

    assert (raised.value.status, raised.value.code) == (0, "network_error")
