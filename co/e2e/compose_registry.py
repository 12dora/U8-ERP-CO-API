"""组合写入登记表解析、路由分类与请求/响应拆装。纯函数，不连服务器。"""

from __future__ import annotations

from collections.abc import Mapping
from typing import Any

from co.client.u8co_compose import COMPOSE_ROUTE, STEP_FORBIDDEN_KEYS
from co.client.u8co_errors import U8CoError, error_from
from co.client.u8co_idem import WRITE_ROUTES

try:
    from api.u8co_api.write_class import classify as _api_classify
except ImportError:
    from u8co_api.write_class import classify as _api_classify  # type: ignore[import-not-found]

PROBE_PATH = "compose/probe"
FAIL_PATH = "compose/fail"
FAIL_CODE = "compose_test_fail"
COMPOSE_ONLY_ERROR_KEYS = frozenset({"step", "path", "rolled_back"})
COMPOSE_ERROR_CODES = frozenset(
    {
        "not_composable",
        "compose_ref",
        "compose_lock",
        "compose_time_cap",
        FAIL_CODE,
        "outcome_unknown",
        "internal",
        "rollback_leak",
        "rollback_unproven",
        "rollback_proof_failed",
        "compose_wrapper_error",
    }
)
# 与单路由完全等价的外层信封/队列闸门码：无 step 字段时可按原错误还原给用例。
ENVELOPE_PASSTHROUGH_CODES = frozenset(
    {
        "unauthorized",
        "account_not_allowed",
        "login_failed",
        "busy",
        "busy_timeout",
        "stopping",
        "u8_license_full",
        "com_unavailable",
    }
)

_ENVELOPE_KEYS = ("acc", "year", "operator", "password", "password_enc", "date", "caller", "caller_trust")


def short_route(route: str) -> str:
    """去掉 /u8co/v1/ 或 /v1/ 前缀，返回短路由名（如 vouchers/create）。"""
    text = (route or "").strip()
    for prefix in ("/u8co/v1/", "u8co/v1/", "/v1/", "v1/"):
        if text.startswith(prefix):
            return text[len(prefix) :]
    return text.lstrip("/")


def is_write_route(route: str) -> bool:
    """是否属于桥 WriteGate 的写路由（不含 transactions 本身）。"""
    short = short_route(route)
    if not short or short == "transactions":
        return False
    return ("/v1/" + short) in WRITE_ROUTES


def _str_field(fields: Mapping[str, Any], key: str) -> str:
    value = fields.get(key)
    return value if isinstance(value, str) else ""


def classify_write(route: str, fields: Mapping[str, Any]) -> tuple[str, str, str]:
    """复用 api.u8co_api.write_class.classify 归类写请求，返回 (short_route, type, op)。"""
    short = short_route(route)
    info = _api_classify("co:" + short, dict(fields))
    if info is not None:
        return short, info.type, info.op
    return short, _str_field(fields, "type"), short.rsplit("/", 1)[-1]


def _kind_key(short: str, type_name: str, fields: Mapping[str, Any]) -> str:
    if short.startswith("archives/"):
        return _str_field(fields, "archive")
    return type_name


def _has_lines(fields: Mapping[str, Any]) -> bool:
    return fields.get("lines") is not None


def _matches_list(allowed: object, value: str) -> bool:
    if allowed is None:
        return True
    return isinstance(allowed, list) and value in allowed


class ComposeRegistry:
    """从桥 meta.features.compose 读取的组合写入准入表。"""

    def __init__(self, entries: list[dict[str, Any]], max_steps: int = 10, max_ms: int = 20000) -> None:
        self.admitted = [item for item in entries if isinstance(item, dict) and item.get("admitted") is True]
        self.excluded = [item for item in entries if isinstance(item, dict) and item.get("admitted") is False]
        self.max_steps = max_steps
        self.max_ms = max_ms

    @classmethod
    def from_meta(cls, payload: Mapping[str, Any]) -> ComposeRegistry:
        features = payload.get("features") if isinstance(payload, Mapping) else None
        compose = features.get("compose") if isinstance(features, Mapping) else None
        if not isinstance(compose, Mapping) or not isinstance(compose.get("routes"), list):
            raise RuntimeError("桥 meta 缺少 features.compose 登记表")
        max_steps = compose.get("max_steps")
        max_ms = compose.get("max_ms")
        return cls(
            list(compose["routes"]),
            max_steps if isinstance(max_steps, int) and not isinstance(max_steps, bool) else 10,
            max_ms if isinstance(max_ms, int) and not isinstance(max_ms, bool) else 20000,
        )

    def _match_excluded(self, entry: dict[str, Any], kind: str, fields: Mapping[str, Any]) -> str:
        when = str(entry.get("when") or "")
        if when == "sale_out_with_lines":
            return str(entry.get("reason") or "已排除") if (kind == "sale_out" and _has_lines(fields)) else ""
        if when == "eai_archive":
            return ""
        if _matches_list(entry.get("types"), kind):
            return str(entry.get("reason") or "已排除")
        return ""

    def _excluded_reason(self, short: str, kind: str, fields: Mapping[str, Any]) -> str:
        for entry in self.excluded:
            if entry.get("route") != short:
                continue
            reason = self._match_excluded(entry, kind, fields)
            if reason:
                return reason
        return ""

    def _admitted_match(self, short: str, kind: str, op: str, fields: Mapping[str, Any]) -> tuple[bool, str]:
        for entry in self.admitted:
            if entry.get("route") != short:
                continue
            if not _matches_list(entry.get("types"), kind) or not _matches_list(entry.get("ops"), op):
                continue
            return self._admitted_state(entry, kind, fields)
        return False, "未登记"

    @staticmethod
    def _admitted_state(entry: dict[str, Any], kind: str, fields: Mapping[str, Any]) -> tuple[bool, str]:
        if entry.get("active") is False:
            return False, str(entry.get("reason") or "当前配置未启用")
        if entry.get("when") == "sale_out_no_lines" and kind == "sale_out" and _has_lines(fields):
            return False, str(entry.get("reason") or "带 lines 不参与组合")
        return True, ""

    def check(self, route: str, fields: Mapping[str, Any]) -> tuple[bool, str, str, str]:
        """返回 (是否准入, type, op, 未准入原因)。非写路由和 transactions 自身不准入。"""
        if not is_write_route(route):
            return False, "", "", "非写路由"
        short, type_name, op = classify_write(route, fields)
        kind = _kind_key(short, type_name, fields)
        excluded = self._excluded_reason(short, kind, fields)
        if excluded:
            return False, type_name, op, excluded
        ok, reason = self._admitted_match(short, kind, op, fields)
        return ok, type_name, op, reason


def strip_step_body(fields: Mapping[str, Any]) -> dict[str, Any]:
    """去掉信封、预演、幂等与调用方字段，保留步骤正文。"""
    return {
        key: value
        for key, value in fields.items()
        if not (isinstance(key, str) and key.lower() in STEP_FORBIDDEN_KEYS)
    }


def _outer_envelope(fields: Mapping[str, Any], include_idem: bool, include_dry: bool) -> dict[str, Any]:
    outer: dict[str, Any] = {}
    for key in _ENVELOPE_KEYS:
        if key in fields:
            outer[key] = fields[key]
    if include_idem and "idempotency_key" in fields:
        outer["idempotency_key"] = fields["idempotency_key"]
    outer["dry_run"] = fields.get("dry_run", False) if include_dry else False
    return outer


def wrap_probe_request(route: str, fields: Mapping[str, Any]) -> dict[str, Any]:
    """把单写调用包装为 [compose/probe, W]，保留原 dry_run 与 idempotency_key。"""
    outer = _outer_envelope(fields, include_idem=True, include_dry=True)
    outer["steps"] = [
        {"path": PROBE_PATH, "body": {}},
        {"path": short_route(route), "body": strip_step_body(fields)},
    ]
    return outer


def wrap_fail_request(route: str, fields: Mapping[str, Any]) -> dict[str, Any]:
    """把单写调用包装为 [W, compose/fail]，用于回滚证明（不带 dry_run 和幂等键）。"""
    outer = _outer_envelope(fields, include_idem=False, include_dry=False)
    outer["steps"] = [
        {"path": short_route(route), "body": strip_step_body(fields)},
        {"path": FAIL_PATH, "body": {}},
    ]
    return outer


def unwrap_ok(payload: Mapping[str, Any], step_index: int = 1) -> dict[str, Any]:
    """拆出组合 200 响应中指定步骤的 result，与单路由响应一致。"""
    steps = payload.get("steps")
    if not isinstance(steps, list) or step_index >= len(steps):
        raise U8CoError(500, "bad_response", "组合响应缺少步骤结果")
    item = steps[step_index]
    result = item.get("result") if isinstance(item, Mapping) else None
    if not isinstance(result, dict):
        raise U8CoError(500, "bad_response", "组合步骤结果不是对象")
    return result


def unwrap_error(status: int, payload: Mapping[str, Any]) -> U8CoError:
    """拆出组合错误响应，去掉组合专用字段（step、path、rolled_back），还原单路由异常。"""
    clean = {key: value for key, value in payload.items() if key not in COMPOSE_ONLY_ERROR_KEYS}
    return error_from(status, clean)


def unwrap_step_error(status: int, payload: Mapping[str, Any], expected_step: int = 1) -> tuple[U8CoError, str]:
    """区分目标步骤 W 的错误与探针/外层包装错误，返回 (异常, stage)。

    - step == expected_step：按单路由异常还原（stage="step"）；
    - 无 step 且错误码属于与单路由等价的信封/队列闸门：按单路由异常还原（stage="envelope"）；
    - step == 0 或其他外层错误：视为测试框架/组合包装错误（500 compose_wrapper_error，stage="probe"/"wrapper"）。
    """
    step = payload.get("step")
    is_int_step = isinstance(step, int) and not isinstance(step, bool)
    code = str(payload.get("code") or "")
    if is_int_step and step == expected_step:
        return unwrap_error(status, payload), "step"
    if step is None and code in ENVELOPE_PASSTHROUGH_CODES:
        return unwrap_error(status, payload), "envelope"
    stage = "probe" if (is_int_step and step == 0) else "wrapper"
    prefix = "组合探针步骤失败" if stage == "probe" else "组合外层失败"
    msg = f"{prefix}（{status} {code}）：{payload.get('message', '')}"
    return U8CoError(500, "compose_wrapper_error", msg), stage


__all__ = [
    "COMPOSE_ERROR_CODES",
    "COMPOSE_ONLY_ERROR_KEYS",
    "COMPOSE_ROUTE",
    "ComposeRegistry",
    "ENVELOPE_PASSTHROUGH_CODES",
    "FAIL_CODE",
    "FAIL_PATH",
    "PROBE_PATH",
    "classify_write",
    "is_write_route",
    "short_route",
    "strip_step_body",
    "unwrap_error",
    "unwrap_ok",
    "unwrap_step_error",
    "wrap_fail_request",
    "wrap_probe_request",
]
