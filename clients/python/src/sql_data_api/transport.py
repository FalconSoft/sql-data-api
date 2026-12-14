from __future__ import annotations

import json
import urllib.error
import urllib.request
from dataclasses import dataclass, field
from typing import Any, Callable, Dict, Optional

from .errors import SqlDataApiError


@dataclass
class Request:
    """One HTTP request of the client. ``body`` is a JSON-serialisable value or ``None``."""

    method: str
    url: str
    headers: Dict[str, str] = field(default_factory=dict)
    body: Any = None
    timeout: Optional[float] = None


@dataclass
class Response:
    """What came back: the status and the parsed JSON body (text when it was not JSON)."""

    status: int
    body: Any = None


#: Sends a request. Replace it to route calls through something other than HTTP, or in tests.
Transport = Callable[[Request], Response]


def urllib_transport(request: Request) -> Response:
    """The default transport: the standard library, TLS certificates verified."""
    data = None
    headers = dict(request.headers)
    if request.body is not None:
        data = json.dumps(request.body, allow_nan=False).encode("utf-8")
        headers.setdefault("Content-Type", "application/json")

    http_request = urllib.request.Request(request.url, data=data, method=request.method, headers=headers)
    try:
        with urllib.request.urlopen(http_request, timeout=request.timeout) as reply:  # noqa: S310 - scheme checked by the client
            return Response(reply.status, _parse(reply.read()))
    except urllib.error.HTTPError as error:
        with error:
            return Response(error.code, _parse(error.read()))
    except (urllib.error.URLError, OSError) as error:
        reason = getattr(error, "reason", None) or error
        raise SqlDataApiError(f"The server could not be reached: {reason}", status=0, code="network_error") from error


def _parse(raw: bytes) -> Any:
    if not raw:
        return None
    text = raw.decode("utf-8", errors="replace")
    try:
        return json.loads(text)
    except ValueError:
        return text
