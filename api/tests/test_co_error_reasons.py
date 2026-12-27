"""稳定原因码（detail.reason）与当前值（detail.current）的 API 透传及文档同步校验。"""

from __future__ import annotations

import re
from pathlib import Path

import pytest
from tests.test_co_gate import FakeBridge, _client, _login
from u8co_api.co_bridge import COMPOSE_BRIDGE_PATH, to_api_error
from u8co_api.co_models import ErrorBody
from u8co_api.co_routes_ai import translate
from u8co_api.errors import ApiError

_ROOT = Path(__file__).resolve().parents[2]
_REASONS_CS = _ROOT / "co" / "bridge" / "src" / "Reasons.cs"
_ERRORS_MD = _ROOT / "docs" / "guide" / "errors.md"
_CONST_RE = re.compile(r'public\s+const\s+string\s+[A-Za-z0-9_]+\s*=\s*"([a-z0-9_]+)"\s*;')


def _wire(error: ApiError) -> dict:
    fake = FakeBridge()
    fake.error = error
    response = _client(fake).post("/v1/co/login-check", json=_login())
    assert response.status_code == error.status
    return response.json()["error"]


def _documented_reasons() -> dict[str, tuple[str, str, str]]:
    text = _ERRORS_MD.read_text(encoding="utf-8")
    section = text.split("## 原因码（`detail.reason`） {#reasons}", 1)[1].split("\n## ", 1)[0]
    found: dict[str, tuple[str, str, str]] = {}
    for line in section.splitlines():
        if not line.startswith("| `") or line.startswith("| `detail.reason`"):
            continue
        cells = [cell.strip() for cell in line.split("|")[1:-1]]
        assert len(cells) == 4, line
        match = re.fullmatch(r"`([a-z0-9_]+)`", cells[0])
        assert match, line
        code_match = re.fullmatch(r"`([a-z0-9_]+)`", cells[1])
        assert code_match and cells[2] and cells[3], line
        found[match[1]] = (code_match[1], cells[2], cells[3])
    return found


def test_errors_doc_reason_table_matches_bridge_owner_constants() -> None:
    owner = set(_CONST_RE.findall(_REASONS_CS.read_text(encoding="utf-8")))
    documented = _documented_reasons()
    assert owner, "Reasons.cs 应声明公开的原因码常量"
    assert set(documented) == owner


@pytest.mark.parametrize(
    ("status", "code", "message", "detail"),
    [
        (409, "state_mismatch", "该账套核销方式不支持按行核销", {"reason": "by_line_unsupported"}),
        (409, "state_mismatch", "发票合计为 0，无需制单", {"reason": "zero_total"}),
        (409, "state_mismatch", "该期间总账已结账", {"reason": "period_closed"}),
        (422, "login_failed", "账套年度不存在", {"reason": "year_missing"}),
        (404, "not_found", "档案不存在", {"reason": "archive_missing"}),
        (404, "not_found", "未知路径", {"reason": "route_missing"}),
        (404, "not_found", "单据不存在", {"reason": "document_missing"}),
        (404, "not_found", "单据不存在", {"reason": "document_unreadable"}),
        (503, "unavailable", "该账套尚无可用数据库连接，请先登录该账套或配置 sql.json", {"reason": "no_connection"}),
        (409, "state_mismatch", "当前专管业务员是P900002", {"current": {"person": "P900002"}}),
        (
            409,
            "state_mismatch",
            "收货地址 01 与预期不符：地址名称当前是「原地址」",
            {"current": {"name": "原地址"}},
        ),
        (
            409,
            "state_mismatch",
            "RdRecord32 101 的 person_code 当前是 P900012，不是 expect 的 P900002",
            {"current": {"person_code": "P900012"}},
        ),
    ],
)
def test_reason_and_current_pass_through_api(status: int, code: str, message: str, detail: dict) -> None:
    body = {"ok": False, "code": code, "message": message, "detail": detail}
    error = to_api_error(status, body)
    assert (error.status, error.code, error.message, error.detail) == (status, code, message, detail)
    wire = _wire(error)
    assert wire["code"] == code
    assert wire["message"] == message
    assert wire["detail"] == detail
    ErrorBody.model_validate({"error": wire})


def test_login_failed_without_reason_stays_unchanged() -> None:
    error = to_api_error(422, {"ok": False, "code": "login_failed", "message": "操作员口令不正确"})
    assert (error.status, error.code, error.detail) == (422, "login_failed", None)
    wire = _wire(error)
    assert "detail" not in wire


def test_not_found_404_passes_archive_missing_detail_and_keeps_plain_404_clean() -> None:
    archive_err = to_api_error(
        404,
        {"ok": False, "code": "not_found", "message": "档案不存在", "detail": {"reason": "archive_missing"}},
    )
    assert (archive_err.status, archive_err.code, archive_err.detail) == (404, "not_found", {"reason": "archive_missing"})
    archive_wire = _wire(archive_err)
    assert archive_wire["code"] == "not_found"
    assert archive_wire["message"] == "档案不存在"
    assert archive_wire["detail"] == {"reason": "archive_missing"}
    ErrorBody.model_validate({"error": archive_wire})

    doc_err = to_api_error(404, {"ok": False, "code": "not_found", "message": "单据不存在"})
    assert (doc_err.status, doc_err.code, doc_err.detail) == (404, "not_found", None)
    doc_wire = _wire(doc_err)
    assert "detail" not in doc_wire

    # 503 unavailable 仅保留已知 reason（当前为 no_connection），其余标量/非标量键及未知 reason 一律丢弃。
    no_conn = to_api_error(
        503,
        {
            "ok": False,
            "code": "unavailable",
            "message": "打乱文本",
            "detail": {"reason": "no_connection", "connection_string": "secret", "diagnostic": "raw", "nested": [1]},
        },
    )
    assert (no_conn.status, no_conn.code, no_conn.detail) == (503, "unavailable", {"reason": "no_connection"})
    assert _wire(no_conn)["detail"] == {"reason": "no_connection"}
    for dropped in ({"reason": "other_reason"}, {"connection_string": "secret"}, {"reason": None}):
        err = to_api_error(503, {"ok": False, "code": "unavailable", "message": "x", "detail": dropped})
        assert err.detail is None
        assert "detail" not in _wire(err)


def test_compose_preserves_reason_and_current() -> None:
    body = {
        "ok": False,
        "code": "state_mismatch",
        "message": "该期间总账已结账",
        "detail": {"reason": "period_closed"},
        "step": 1,
        "path": "arap/writeoff",
        "rolled_back": True,
    }
    error = to_api_error(409, body, bridge_path=COMPOSE_BRIDGE_PATH)
    assert error.detail == {"reason": "period_closed"}
    assert (error.step, error.path, error.rolled_back) == (1, "arap/writeoff", True)
    wire = _wire(error)
    assert wire["detail"] == {"reason": "period_closed"}
    assert (wire["step"], wire["path"], wire["rolled_back"]) == (1, "arap/writeoff", True)


def test_idempotency_translate_preserves_reason_and_login_failed() -> None:
    stored = {
        "ok": True,
        "found": True,
        "state": "error",
        "status": 422,
        "response": {
            "ok": False,
            "code": "login_failed",
            "message": "账套年度不存在",
            "detail": {"reason": "year_missing"},
        },
    }
    out = translate(stored)
    assert out["status"] == 422
    assert out["response"]["error"]["code"] == "login_failed"
    assert out["response"]["error"]["detail"] == {"reason": "year_missing"}
