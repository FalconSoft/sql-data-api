"""The client conformance scenario of contracts/README.md against a running server.

Every SDK implements the same steps; this one owns the ids 2000-2999.
"""

from __future__ import annotations

import datetime as dt
import os

import pytest

from sql_data_api import SaveStatus, SqlDataApi, SqlDataApiError, get_connections

URL = os.environ.get("SQLDATAAPI_URL", "")
CONNECTION = os.environ.get("SQLDATAAPI_CONNECTION", "")
TABLE = os.environ.get("SQLDATAAPI_TABLE", "")
KEYS = {level: os.environ.get(f"SQLDATAAPI_KEY_{level.upper()}", "") for level in ("read", "write", "admin")}

pytestmark = pytest.mark.skipif(
    not (URL and CONNECTION and TABLE and all(KEYS.values())),
    reason="SQLDATAAPI_URL, _CONNECTION, _TABLE and _KEY_READ/_WRITE/_ADMIN are not set")

RANGE = "id >= @from and id < @to"
IDS = {"from": 2000, "to": 3000}


def client(key=None, connection=None):
    return SqlDataApi(URL, connection or CONNECTION, key)


@pytest.fixture(scope="module")
def reader():
    return client(KEYS["read"])


@pytest.fixture(scope="module")
def writer():
    return client(KEYS["write"])


@pytest.fixture(scope="module")
def admin():
    return client(KEYS["admin"])


@pytest.fixture(scope="module", autouse=True)
def clean_rows(writer):
    writer.delete_from(TABLE, RANGE, IDS)
    yield
    writer.delete_from(TABLE, RANGE, IDS)


def refusal(action) -> SqlDataApiError:
    with pytest.raises(SqlDataApiError) as raised:
        action()
    return raised.value


def test_c01_lists_the_connection_with_the_keys_access_level():
    connections = get_connections(URL, KEYS["write"])

    assert [c["access"] for c in connections if c["name"].lower() == CONNECTION.lower()] == ["Write"]


def test_c02_saves_merge_inserts_then_updates_and_deletes_by_key(writer):
    first = writer.save(TABLE, [
        {"id": 2001, "name": "Alice", "country": "UK", "amount": 10.5,
         "created_on": dt.datetime(2024, 1, 15, 10, 30, 0), "is_active": True},
        {"id": 2002, "name": "Bob", "country": "UK", "amount": 20, "created_on": None, "is_active": False},
        {"id": 2003, "name": "Carla", "country": "DE", "amount": None, "created_on": None, "is_active": None},
    ])
    second = writer.save(
        TABLE, [{"id": 2002, "name": "Robert", "country": "UK", "amount": 21, "created_on": None, "is_active": True}],
        items_to_delete=[{"id": 2003}])

    assert first == SaveStatus(inserted=3, updated=0, deleted=0)
    assert second == SaveStatus(inserted=0, updated=1, deleted=1)


def test_c03_queries_with_filter_parameters_ordering_and_paging_and_returns_typed_values(reader):
    rows = reader.query(
        TABLE, "id, name, amount, created_on, is_active",
        filter=f"{RANGE} and country = @country", params=dict(IDS, country="UK"), order_by="id desc", top=10)

    assert [row["id"] for row in rows] == [2002, 2001]
    assert rows[0]["name"] == "Robert"
    assert rows[1]["amount"] == 10.5
    assert rows[1]["is_active"] is True
    assert rows[1]["created_on"] == dt.datetime(2024, 1, 15, 10, 30, 0)


def test_c04_appends_and_bulk_inserts(reader, writer):
    appended = writer.save(TABLE, [
        {"id": 2010, "name": "A1", "country": "IT"}, {"id": 2011, "name": "A2", "country": "IT"}], method="Append")
    loaded = writer.save(TABLE, [
        {"id": 2020, "name": "B1", "country": "IT", "is_active": True},
        {"id": 2021, "name": "B2", "country": "IT", "is_active": False}], method="BulkInsert")

    assert appended.inserted == 2
    assert loaded.inserted == 2
    assert len(reader.query(TABLE, "id", filter=f"{RANGE} and country = 'IT'", params=IDS)) == 4


def test_c05_updates_and_deletes_by_filter(writer):
    updated = writer.update_data(TABLE, {"name": "Changed"}, f"{RANGE} and country = @c", dict(IDS, c="IT"))
    deleted = writer.delete_from(TABLE, "id = @id", {"id": 2010})

    assert (updated, deleted) == (4, 1)


def test_c06_a_read_key_cannot_write(reader):
    error = refusal(lambda: reader.save(TABLE, [{"id": 2500, "name": "x"}]))

    assert (error.status, error.code) == (403, "access_denied")


def test_c07_only_an_admin_key_runs_sql(writer, admin):
    sql = f"select count(*) as n from {TABLE} where id >= @from and id < @to"

    error = refusal(lambda: writer.sql_execute(sql, IDS))
    rows = admin.sql_execute(sql, IDS)

    assert (error.status, error.code) == (403, "access_denied")
    assert rows[0]["n"] == 5


def test_c08_no_key_is_401_and_an_unknown_connection_is_404():
    anonymous = refusal(lambda: client().query(TABLE))
    unknown = refusal(lambda: client(KEYS["read"], "no-such-connection").query(TABLE))

    assert (anonymous.status, anonymous.code) == (401, "unauthorized")
    assert (unknown.status, unknown.code) == (404, "not_found")


def test_c09_reads_the_tables_metadata(reader):
    info = reader.db_object(TABLE, ["fields", "primaryKeys"])

    assert [f["fieldName"] for f in info["fields"]] == ["id", "name", "country", "amount", "created_on", "is_active"]
    assert [k["fieldName"] for k in info["primaryKeys"]] == ["id"]


def test_c10_sql_in_a_filter_is_refused_for_a_read_key(reader):
    error = refusal(lambda: reader.query(TABLE, "id", filter="id in (select id from other_table)"))

    assert error.status in (400, 403)
