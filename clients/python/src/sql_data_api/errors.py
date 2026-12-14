from __future__ import annotations

from typing import Optional


class SqlDataApiError(Exception):
    """A call the server, or the network, refused.

    ``status`` is the HTTP status (0 when the server was not reached) and ``code`` the server's
    stable error code: ``invalid_request``, ``unauthorized``, ``access_denied``, ``not_found``,
    ``conflict``, ``database_error``, ``database_unavailable`` or ``internal_error``.
    """

    def __init__(self, message: str, status: int = 0, code: Optional[str] = None) -> None:
        super().__init__(message)
        self.message = message
        self.status = status
        self.code = code

    def __repr__(self) -> str:
        return f"SqlDataApiError({self.message!r}, status={self.status}, code={self.code!r})"
