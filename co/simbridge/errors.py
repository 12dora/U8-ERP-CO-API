"""模拟桥的错误。code 与真实桥相同；只有 not_simulated 是模拟桥自己的。"""

from __future__ import annotations


class SimError(Exception):
    def __init__(self, status: int, code: str, message: str, field: str | None = None) -> None:
        super().__init__(message)
        self.status = status
        self.code = code
        self.message = message
        self.field = field

    def body(self) -> dict:
        body = {"ok": False, "code": self.code, "message": self.message}
        if self.field:
            body["field"] = self.field
        return body


def bad(message: str, field: str | None = None) -> SimError:
    return SimError(400, "bad_request", message, field)


def missing(message: str = "单据不存在") -> SimError:
    return SimError(404, "not_found", message)


def state(message: str) -> SimError:
    return SimError(409, "state_mismatch", message)


def unsupported(what: str, field: str | None = None) -> SimError:
    return SimError(501, "not_simulated", f"模拟桥不支持{what}", field)
