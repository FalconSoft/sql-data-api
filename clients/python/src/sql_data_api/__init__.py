"""Python client of SQL Data API.

    from sql_data_api import SqlDataApi

    api = SqlDataApi("https://sql-data-api.example.com", "sales", api_key="...")
    rows = api.query("dbo.Customers", "id, name", filter="country = @c", params={"c": "UK"}, top=10)
"""

from .client import ExecuteResult, SaveStatus, SqlDataApi, get_connections
from .errors import SqlDataApiError
from .transport import Request, Response, Transport

__version__ = "1.0.0a1"

__all__ = [
    "ExecuteResult",
    "Request",
    "Response",
    "SaveStatus",
    "SqlDataApi",
    "SqlDataApiError",
    "Transport",
    "get_connections",
]
