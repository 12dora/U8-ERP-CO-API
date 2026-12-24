"""复合写入（POST /v1/co/transactions）的校验、逐步骤闸门（AND）、桥转发与出参整形。

复用各单路由的既有模型与闸门函数（co_routes.POST_ROUTES、co_access.may_call、
readonly_exceptions.match_of、co_service.classify_or_other、co_service.check_write_policy），
不维护第二份路由表。
"""

from __future__ import annotations

import functools
import logging
from dataclasses import dataclass
from typing import Any

from pydantic import ValidationError

from u8co_api import write_implied
from u8co_api.auth import Caller, caller_key
from u8co_api.co_access import ACCESS, WRITE, may_call
from u8co_api.co_bridge import COMPOSE_ROUTE, clean_step_path, clip_message
from u8co_api.co_dryrun import take as take_dry_run
from u8co_api.co_idem import caller_trust, idempotency_fields
from u8co_api.co_models import CoAuth
from u8co_api.co_models_arap_voucher import CoArapVoucherDeleteIn, CoArapVoucherIn, with_top_type
from u8co_api.co_models_compose import CoComposeIn, CoComposeOut, CoComposeStepIn
from u8co_api.co_models_dry import DryRunOut
from u8co_api.co_service import (
    allow_acc,
    attach_caller,
    bridge_payload,
    call_bridge,
    check_write_policy,
    classify_or_other,
    denied_error,
    ensure_co,
    remember_co,
)
from u8co_api.co_table import CoRoute
from u8co_api.errors import ApiError, bad_gateway, bad_request, forbidden, timeout_error
from u8co_api.http import UnicodeJSONResponse, field_error, validation_field
from u8co_api.limit import charge_all
from u8co_api.readonly_exceptions import match_of
from u8co_api.write_class import WriteInfo
from u8co_api.write_gate_fields import contains_any_ref, find_forbidden_ref

_LOG = logging.getLogger("u8co.api")
COMPOSE_TAG = "compose"

# 步骤 body 里禁止携带的信封、预演、幂等与调用方身份字段（全部由外层统一提供）。
FORBIDDEN_STEP_KEYS = frozenset(
    {
        "acc",
        "year",
        "operator",
        "date",
        "password",
        "password_enc",
        "dry_run",
        "idempotency_key",
        "caller",
        "caller_trust",
    }
)
_ENVELOPE_KEYS = tuple(CoAuth.model_fields)
# 带 ids 时顶层 type 可省略的路由模型。
_MERGE_MODELS = (CoArapVoucherIn, CoArapVoucherDeleteIn)


@dataclass(frozen=True)
class _PreparedStep:
    index: int
    step: CoComposeStepIn
    route: CoRoute
    gate_payload: dict[str, Any]
    bridge_body: dict[str, Any]
    info: WriteInfo


@functools.cache
def step_routes() -> dict[str, CoRoute]:
    """可作为复合步骤的写路由表：直接从 co_routes.POST_ROUTES 派生（WRITE、无自定义 runner、直连桥同名路径）。"""
    from u8co_api.co_routes import POST_ROUTES

    found: dict[str, CoRoute] = {}
    for route in POST_ROUTES:
        if ACCESS.get(route.action) != WRITE or route.runner is not None:
            continue
        short = route.action.removeprefix("co:")
        if short != COMPOSE_ROUTE and route.bridge_path == f"/v1/{short}":
            found[short] = route
    return found


def run_compose(
    request, caller: Caller, action: str, bridge_path: str, body: CoComposeIn
) -> dict[str, Any] | UnicodeJSONResponse:
    """复合写入执行入口：认证/账套/操作员 → 步骤校验与规范化 → 逐步骤闸门 AND → 预演/幂等 → 限流补扣 → 转发并整形。"""
    remember_co(request, action, body)
    ensure_co(request, caller, action)
    allow_acc(request.app.state.settings, caller, body.acc)
    request.state.write_type = COMPOSE_TAG
    request.state.write_op = COMPOSE_TAG
    payload = bridge_payload(body)
    prepared = _prepare_steps(payload, body.steps)
    _gate_steps(request, caller, payload, prepared)
    is_dry_req = take_dry_run(payload, bridge_path, request.headers)
    payload.update(idempotency_fields(request.headers, caller, bridge_path))
    attach_caller(payload, caller)
    payload["steps"] = [_bridge_step(item) for item in prepared]
    _charge_steps(request, caller, len(body.steps))
    result = call_bridge(request, body.acc, bridge_path, payload)
    return _shape_response(result, is_dry_req)


def _charge_steps(request, caller: Caller, count: int) -> None:
    """N 步复合写入按 N 次计入每分钟限流（co_slot 已扣 1 次，这里原子补扣 N-1 次），放在全部校验和闸门通过之后。"""
    state = request.app.state
    charge_all([(state.co_global_limit, "co"), (state.co_limit, caller_key(caller))], count)


def _prepare_steps(envelope: dict[str, Any], steps: list[CoComposeStepIn]) -> list[_PreparedStep]:
    """校验每步 path/as/禁带字段/闸门 $ref；无 $ref 的步骤按对应单路由模型校验并规范化，然后全部分类。"""
    routes = step_routes()
    seen_as: set[str] = set()
    prepared: list[_PreparedStep] = []
    for index, step in enumerate(steps):
        route = _check_step_path(index, step.path, routes)
        _check_step_as(index, step, seen_as)
        _check_step_body(index, step.path, step.body)
        gate_payload, bridge_body = _build_step_payloads(index, step, route, envelope)
        info = classify_or_other(route.action, gate_payload)
        prepared.append(_PreparedStep(index, step, route, gate_payload, bridge_body, info))
    return prepared


def _step_label(index: int, path: str) -> str:
    return f"第 {index + 1} 步（{path}）"


def _check_step_path(index: int, path: str, routes: dict[str, CoRoute]) -> CoRoute:
    if path == COMPOSE_ROUTE:
        raise _bad_step(index, path, f"第 {index + 1} 步不能嵌套调用 {COMPOSE_ROUTE}", f"steps.{index}.path")
    route = routes.get(path)
    if route is None:
        safe = clean_step_path(path) or clip_message(path, fold=False)
        raise _bad_step(index, path, f"{_step_label(index, safe)}不是可复合调用的写路由", f"steps.{index}.path")
    return route


def _check_step_as(index: int, step: CoComposeStepIn, seen_as: set[str]) -> None:
    if step.alias_name is None:
        return
    if step.alias_name in seen_as:
        raise _bad_step(index, step.path, f"{_step_label(index, step.path)}的步骤名 {step.alias_name} 重复", f"steps.{index}.as")
    seen_as.add(step.alias_name)


def _check_step_body(index: int, path: str, body: dict[str, Any]) -> None:
    label = _step_label(index, path)
    for key in body:
        if key.lower() in FORBIDDEN_STEP_KEYS:
            raise _bad_step(
                index,
                path,
                f"{label}的 body 不能包含信封或预演字段 {key}",
                f"steps.{index}.body.{key}",
            )
    bad_ref = find_forbidden_ref(body)
    if bad_ref is not None:
        raise _bad_step(
            index,
            path,
            f"{label}的闸门字段 {bad_ref} 不能使用 $ref",
            f"steps.{index}.body.{bad_ref}",
        )


def _build_step_payloads(
    index: int, step: CoComposeStepIn, route: CoRoute, envelope: dict[str, Any]
) -> tuple[dict[str, Any], dict[str, Any]]:
    if not contains_any_ref(step.body):
        return _validate_ref_free(index, step, route, envelope)
    body = with_top_type(step.body) if route.body_model in _MERGE_MODELS else step.body
    return _raw_gate_payload(envelope, body), body


def _validate_ref_free(
    index: int, step: CoComposeStepIn, route: CoRoute, envelope: dict[str, Any]
) -> tuple[dict[str, Any], dict[str, Any]]:
    """无 $ref 步骤：用单路由自身的 body_model 校验 {信封 + body}，闸门与桥转发都使用规范化后的结果。"""
    merged = {key: envelope[key] for key in _ENVELOPE_KEYS if key in envelope}
    if "dry_run" in getattr(route.body_model, "model_fields", {}):
        merged["dry_run"] = envelope.get("dry_run", False)
    merged.update(step.body)
    try:
        model = route.body_model.model_validate(merged)
    except ValidationError as exc:
        raise _step_validation_error(index, step.path, exc) from exc
    normalised = bridge_payload(model)
    bridge_body = {key: value for key, value in normalised.items() if key.lower() not in FORBIDDEN_STEP_KEYS}
    return normalised, bridge_body


def _step_validation_error(index: int, path: str, exc: ValidationError) -> ApiError:
    label = _step_label(index, path)
    errors = list(exc.errors())
    named = field_error(errors)
    if named is not None:
        return _bad_step(index, path, f"{label}请求参数无效：{named}", f"steps.{index}.body.{named.field}")
    rel = validation_field(errors)
    if rel:
        return _bad_step(index, path, f"{label}请求参数无效：{rel}", f"steps.{index}.body.{rel}")
    return _bad_step(index, path, f"{label}请求参数无效", f"steps.{index}.body")


def _raw_gate_payload(envelope: dict[str, Any], body: dict[str, Any]) -> dict[str, Any]:
    """含 $ref 步骤的闸门请求体：外层信封（含 date、year 和布尔 dry_run）+ 原始步骤 body。"""
    merged = {key: envelope[key] for key in write_implied.ENVELOPE_COPY if key in envelope}
    merged["dry_run"] = envelope.get("dry_run") is True
    merged.update(body)
    return merged


def _gate_steps(request, caller: Caller, payload: dict[str, Any], prepared: list[_PreparedStep]) -> None:
    """先记下全部步骤的分类（审计完整记录尝试的复合写入），再逐步骤跑 AND 闸门。"""
    audit_steps: list[dict[str, Any]] = [
        {"action": item.route.action, "type": item.info.type or None, "op": item.info.op} for item in prepared
    ]
    request.state.compose_steps = audit_steps
    settings = request.app.state.settings
    is_ro = payload.get("acc") in settings.read_only_accounts
    trust = caller_trust(getattr(request.state, "trust_name", None))
    ro_match: str | None = None
    for item, audit_entry in zip(prepared, audit_steps):
        step_action = item.route.action
        if not may_call(caller.write, caller.read, step_action, caller.mgmt, caller.perm_evaluate):
            raise _tag_step(denied_error(caller, step_action), item.index, item.step.path)
        if is_ro:
            ro_match = _gate_read_only(request, item, audit_entry, trust, ro_match)
        try:
            check_write_policy(request, step_action, item.gate_payload, item.info)
        except ApiError as exc:
            raise _tag_step(exc, item.index, item.step.path, prefix_field=True) from exc


def _gate_read_only(
    request, item: _PreparedStep, audit_entry: dict[str, Any], trust: str | None, ro_match: str | None
) -> str:
    """单步只读例外判定：通过时立即置审计标记（与单路由顺序一致），顶层 read_only_match 取首个非空命中。"""
    kind = match_of(request.app.state.settings.read_only_exceptions, item.route.action, item.gate_payload, trust)
    if kind is None:
        request.state.read_only_exception = False
        request.state.read_only_match = None
        request.state.outcome = "account_read_only"
        raise _tag_step(forbidden("该账套只开放读取", "account_read_only"), item.index, item.step.path)
    audit_entry["read_only_match"] = kind
    chosen = kind if ro_match is None else ro_match
    request.state.read_only_exception = True
    request.state.read_only_match = chosen
    request.state.outcome = "read_only_exception"
    return chosen


def _check_dry_marker(result: object, is_dry_req: bool) -> None:
    is_dict = isinstance(result, dict)
    if is_dry_req and (not is_dict or result.get("dry_run") != "rollback"):
        raise timeout_error("CO 桥没有按预演执行，写入可能已生效，请核对", "outcome_unknown")
    if not is_dry_req and is_dict and result.get("dry_run") is not None:
        raise timeout_error("CO 桥返回了预演标识，写入结果未知，请核对", "outcome_unknown")


def _shape_response(result: dict[str, Any], is_dry_req: bool) -> dict[str, Any] | UnicodeJSONResponse:
    """校验复合写入响应（预演须回 dry_run="rollback"，非预演须无 dry_run），按各步 out_model 整形；
    桥返回 200 后绝不因模型不匹配把已提交写入变成 502/500，非预演顶层校验失败时直接返回 UnicodeJSONResponse 跳过 FastAPI 二次校验。"""
    _check_dry_marker(result, is_dry_req)
    try:
        out = CoComposeOut.model_validate(result)
    except ValidationError as exc:
        if is_dry_req:
            raise bad_gateway("CO 桥的复合写入响应格式不对", "bad_response") from exc
        if isinstance(result, dict):
            _LOG.warning("compose response failed CoComposeOut validation after 200; returning raw result")
            return UnicodeJSONResponse(result)
        raise timeout_error("CO 桥的复合写入响应格式不对，写入可能已生效，请核对", "outcome_unknown") from exc
    routes = step_routes()
    for step_out in out.steps:
        step_out.result = _shape_step_result(step_out.path, step_out.result, routes)
    return out.model_dump(mode="json", by_alias=True, exclude_none=True)


def _shape_step_result(path: str, raw: dict[str, Any], routes: dict[str, CoRoute]) -> dict[str, Any]:
    route = routes.get(path)
    if route is None:
        return raw
    # 预演组合里的制单步骤回的是预演结果（计划凭证在 detail），不是正式出参。
    out_model = DryRunOut if raw.get("dry_run") is True else route.out_model
    try:
        model = out_model.model_validate(raw)
    except ValidationError:
        _LOG.warning("compose step %s result failed out_model validation; returning raw result", path)
        return raw
    return model.model_dump(
        mode="json",
        by_alias=True,
        exclude_none=not route.keep_null,
        exclude_unset=route.keep_null,
    )


def _bridge_step(item: _PreparedStep) -> dict[str, Any]:
    """桥侧步骤对象：path 为去掉 /u8co/v1/ 前缀的写路由名（与 co_access 去掉 co: 相同）。"""
    out: dict[str, Any] = {"path": item.step.path, "body": item.bridge_body}
    if item.step.alias_name is not None:
        out["as"] = item.step.alias_name
    return out


def _bad_step(index: int, path: str, message: str, field: str) -> ApiError:
    return _tag_step(bad_request(message, field=field), index, path)


def _tag_step(error: ApiError, index: int, path: str, *, prefix_field: bool = False) -> ApiError:
    error.step = index
    error.path = clean_step_path(path)
    if prefix_field and error.field and not error.field.startswith(f"steps.{index}."):
        error.field = f"steps.{index}.body.{error.field}"
    return error
