"""A tour of the Python client. Needs SQLDATAAPI_URL, SQLDATAAPI_KEY and SQLDATAAPI_CONNECTION."""

import os
from datetime import datetime

from sql_data_api import SqlDataApi, SqlDataApiError, get_connections

try:
    url, key, connection = (os.environ[name] for name in ("SQLDATAAPI_URL", "SQLDATAAPI_KEY", "SQLDATAAPI_CONNECTION"))
except KeyError as missing:
    raise SystemExit(f"Set {missing.args[0]}")

db = SqlDataApi(url, connection, api_key=key)

print("connections:", get_connections(url, key))

# total per customer of one country: fields, join, filter with a parameter, ordering
totals = db.query(
    "orders o", "groupBy|c.name, sum(o.amount) as total",
    joins=[("inner", "customers c", "c.id = o.customer_id")],
    filter="c.country = @country", params={"country": "UK"},
    order_by="total desc")
print("totals:", totals)

# merge two rows by primary key, change them, delete them
in_range, ids = "id >= @from and id <= @to", {"from": 9201, "to": 9202}
print("saved:", db.save("customers", [
    {"id": 9201, "name": "Example One", "country": "NL", "created_on": datetime.now()},
    {"id": 9202, "name": "Example Two", "country": "NL", "created_on": datetime.now()},
]))
print("updated:", db.update_data("customers", {"country": "BE"}, in_range, ids))
print("now:", db.query("customers", "id, name, country, created_on", filter=in_range, params=ids))
print("deleted:", db.delete_from("customers", in_range, ids))

# arbitrary SQL needs Admin access
print("by country:", db.sql_execute(
    "select country, count(*) as customers from customers group by country order by country"))

# what a refusal looks like
try:
    SqlDataApi(url, connection).query("customers")
except SqlDataApiError as error:
    print("without a key:", error.status, error.code, "-", error)
