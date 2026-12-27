"""把 CO 桥的失败映射成 ApiError。消息里不带任何密钥。"""

from __future__ import annotations

import json
import re

from u8co_api.errors import (
    BRIDGE_NOT_FOUND_HINT,
    ApiError,
    bad_gateway,
    carries_detail,
    conflict,
    timeout_error,
    unavailable,
    unprocessable,
)
from u8co_api.write_class import COMPOSE_ROUTE

_STATUS_BY_CODE = {
    "bad_request": 400,
    "account_not_allowed": 403,
    "test_account_only": 403,
    "feature_disabled": 403,  # 桥的第二级写入总开关 enableReplicatedWrites 未打开
    "not_found": 404,
    "state_mismatch": 409,
    "too_many_downstream": 409,
    "cascade_incomplete": 409,
    "cascade_mismatch": 409,
    "cascade_changed": 409,
    "u8_rejected": 409,
    "workflow_enabled": 409,
    "workflow_unknown": 409,
    "workflow_disabled": 409,
    "already_submitted": 409,
    "not_submitted": 409,
    "not_current_approver": 409,
    "stock_shortage": 409,
    "period_closed": 409,  # 库存已结账（取消货位、出库改日期）、销售管理已结账（销售改日期、tax_fix）、总账已结账（现金流量）
    "login_failed": 422,
    "busy": 429,
    "internal": 502,
    "bad_response": 502,
    "u8_fields_ignored": 502,  # 档案已保存，但 U8 没有写入调用方给的某些列（detail.fields）
    "u8_service_error": 502,  # 汇兑损益、期间损益结转：本机 U8 应用服务（U8FAGHttpPool）连不上或出错，未保存
    "busy_timeout": 503,
    "stopping": 503,
    "com_unavailable": 503,
    "u8_unavailable": 503,
    "u8_license_full": 503,
    "ia_timeout": 503,  # 存货核算脚本超时，已回滚
    "outcome_unknown": 504,
    # 写入策略：都在登录和执行之前拒绝
    "write_policy_unavailable": 503,
    "write_frozen": 503,
    "write_window": 503,
    "write_not_allowed": 403,
    "operator_not_allowed": 403,
    "write_limit": 400,
    "cross_month": 409,  # sameMonth：登录日期与单据日期不在同一个月
    "write_quota": 429,
    "u8_license_hold": 503,
    # 通用报表（reports/uap/*）。report_not_runnable 沿用桥给的 409 或 422。
    "missing_filter": 400,
    "bad_filter": 400,
    "cursor_mismatch": 400,
    "report_not_verified": 403,
    "report_not_found": 404,
    "rate_limited": 429,
    "report_failed": 502,
    "report_timeout": 504,
    # 测试账套维护（accounts/*）。
    "account_protected": 403,
    "account_not_marked": 403,
    "account_exists": 409,
    "lane_busy": 409,
    "job_busy": 409,
    "rowcount_mismatch": 409,
    "name_prefix_mismatch": 409,
    "adopt_unverified": 409,
    "insufficient_disk": 409,
    "lock_timeout": 503,
    "deadlock": 503,
    "sql_timeout": 503,
    "unavailable": 503,
    "backup_restore_failed": 502,
    "sql_error": 502,
    # 复合写入（/v1/co/transactions）
    "not_composable": 400,
    "compose_ref": 400,
    "compose_lock": 409,
    "compose_time_cap": 503,
    "compose_self_block": 409,
    # 销售发票参照发货单混入退货行校验
    "return_not_billable": 400,
    "quantity_sign_mismatch": 400,
    "red_only_not_allowed": 400,
    "net_not_positive": 400,
}

# 可以稍后重试的码，值写进 Retry-After（秒）。许可点数已满时桥自己已重试过，等久一点。
_RETRY_AFTER = {
    "u8_license_full": 60,
    "ia_timeout": 60,
    "u8_license_hold": 30,
    "write_quota": 60,
    # 冻结、时段之外要等运维改策略或到点，等久一点；策略不可用多半是文件正在替换。
    "write_frozen": 300,
    "write_window": 300,
    "write_policy_unavailable": 30,
    "busy": 5,
    "busy_timeout": 5,
    "stopping": 5,
    "rate_limited": 10,
    "lock_timeout": 5,
    "deadlock": 5,
    "compose_time_cap": 5,
}
# 桥把建议等待秒数放在 detail.retry_after_seconds 的码。
_DETAIL_WAIT = ("write_quota", "rate_limited", "u8_license_full")

_BY_STATUS = {
    400: "bad_request",
    403: "account_not_allowed",
    404: "not_found",
    409: "u8_rejected",
    422: "login_failed",
    429: "busy",
    500: "internal",
    502: "bad_response",
    503: "com_unavailable",
    504: "outcome_unknown",
}


# 桥体里的 field / hint 只在合法时透传，否则静默丢掉。
_FIELD = re.compile(r"[A-Za-z0-9_.\-]{1,200}")
_STEP_PATH = re.compile(r"[A-Za-z0-9/_.\-]{1,120}")
_WARNING = re.compile(r"[a-z_]{1,64}")
_HINT_MAX = 300
_CONTROL = re.compile(r"[\x00-\x1f\x7f]")
# 桥体里的 detail（对象）透传给 errors.carries_detail 的错误，序列化成 UTF-8 后超过这个字节数（32 KiB）就丢掉。
# outcome_unknown（504，写入已提交、结果要人工核对）只透传 detail 的标量（如 reason=type_mismatch、id）。
_DETAIL_MAX = 32768
# cascade_incomplete 的 detail.blocked 最多含 Cap=200 张下游单据（cDLCode / cCode / cSBVCode 均为 nvarchar(30)），
# 200 张 30 个三字节字符的单号序列化约 35 KiB、四字节字符约 41 KiB，单列 64 KiB 上限以免整块 detail 被丢弃。
_DETAIL_MAX_BY_CODE = {"cascade_incomplete": 65536}
_OUTCOME_UNKNOWN = "outcome_unknown"
_UNAVAILABLE = "unavailable"
_UNAVAILABLE_REASONS = frozenset({"no_connection"})
# 桥的 message 透传前去掉控制字符、截到 300 字符；拒绝类（403）和冲突类（409）还把一串编码
# （5 个及以上用逗号、顿号、分号隔开的编码）折成「首项 等 N 项」：不把操作员看不到的客户、科目、单号清单原样回给调用方。
_MESSAGE_MAX = 300
_CODE_LIST = re.compile(r"[A-Za-z0-9_.\-]{1,40}(?:\s*[,，、;；]\s*[A-Za-z0-9_.\-]{1,40}){4,}")
_LIST_SEP = re.compile(r"\s*[,，、;；]\s*")
# 消息里折叠编码清单（5 项以上）的状态：拒绝（403）和冲突（409，如「被以下单据引用」的单号清单）。
_FOLD_STATUSES = frozenset((403, 409))


class _AfterSend(Exception):
    """The request bytes already left this process."""


# 复合写入路径常量（唯一属主，co_compose / co_routes_compose / http 共用）：只有它透传 step、path、rolled_back、warnings。
# 复合写入路由常量（唯一属主：COMPOSE_ROUTE 定义在纯标准库的 write_class.py，供 API 与 e2e 共用）。
COMPOSE_BRIDGE_PATH = f"/v1/{COMPOSE_ROUTE}"
COMPOSE_API_PATH = f"/v1/co/{COMPOSE_ROUTE}"


def clean_step_path(value: object) -> str | None:
    """校验复合写入步骤路径是否合乎白名单写法，非法或含控制字符时返回 None。"""
    return value if isinstance(value, str) and _STEP_PATH.fullmatch(value) else None


# 桥回 401（签名、时间或来源地址不对）时的说明；setup --check 按它给出排查项。
AUTH_FAILED = "CO 桥认证失败"


def is_auth_failed(exc: ApiError) -> bool:
    return exc.message == AUTH_FAILED


def to_api_error(
    status: int, body: dict | None, retry_header: str | None = None, *, bridge_path: str | None = None
) -> ApiError:
    """retry_header 是桥响应的 Retry-After 头：429、503 时原样沿用（秒），没有时按错误码取值。"""
    if status == 401:
        return unavailable(AUTH_FAILED)
    if not isinstance(body, dict):
        return _unparsed(status)
    code = _code(body, status)
    mapped = _status_for(code, status)
    error = _make(mapped, code, _message(body, mapped))
    error.retry_after = _retry_after(code, body, retry_header if error.status in (429, 503) else None)
    if error.status in (400, 409):
        # 409 也透传桥给的字段路径（如 abbrname_taken 的 fields.abbrname）；桥没给就是 None。
        error.field = _field(body)
    if status not in (401, 500) and error.status not in (401, 500):
        error.hint = _hint(body)
    if error.hint is None and code == "not_found":
        error.hint = BRIDGE_NOT_FOUND_HINT
    raw_detail = body.get("detail")
    error.has_reason = isinstance(raw_detail, dict) and "reason" in raw_detail
    if carries_detail(error.status, code):
        if error.status == 503 and code == _UNAVAILABLE:
            error.detail = _unavailable_detail(body)
        else:
            limit = _DETAIL_MAX_BY_CODE.get(code, _DETAIL_MAX)
            error.detail = _detail(body, error.status, limit=limit, scalars=code == _OUTCOME_UNKNOWN)
    if bridge_path == COMPOSE_BRIDGE_PATH:
        _attach_compose(error, body)
    return error


def transport_error(exc: BaseException) -> ApiError:
    if isinstance(exc, _AfterSend):
        return timeout_error("已送出请求但没有收到结果", "outcome_unknown")
    return unavailable("无法连接 CO 桥")


def _unparsed(status: int) -> ApiError:
    # 2xx 解析不了，写操作可能已经落地。其它状态的乱响应则还没承诺成功。
    if 200 <= status < 300:
        return timeout_error("CO 桥响应无法解析", "outcome_unknown")
    return bad_gateway("CO 桥响应无法解析", "bad_response")


def _code(body: dict, status: int) -> str:
    code = body.get("code")
    if isinstance(code, str) and code:
        return code
    return _BY_STATUS.get(status, "internal")


def _message(body: dict, status: int = 400) -> str:
    message = body.get("message")
    if isinstance(message, str) and message:
        return clip_message(message, fold=status in _FOLD_STATUSES)
    return "CO 桥返回错误"


def clip_message(message: str, fold: bool = True) -> str:
    """桥错误消息的外传形式：无控制字符、（fold 时）编码清单折叠、最多 300 字符（超出以「…」结尾）。"""
    text = _CONTROL.sub(" ", message).strip()
    if fold:
        text = _CODE_LIST.sub(_fold_codes, text)
    if len(text) > _MESSAGE_MAX:
        text = text[: _MESSAGE_MAX - 1] + "…"
    return text or "CO 桥返回错误"


def _fold_codes(found: re.Match) -> str:
    items = _LIST_SEP.split(found.group(0))
    return f"{items[0]} 等 {len(items)} 项"


def _field(body: dict) -> str | None:
    field = body.get("field")
    if isinstance(field, str) and _FIELD.fullmatch(field):
        return field
    return None


def _attach_compose(error: ApiError, body: dict) -> None:
    """透传复合写入桥错误里的 step、path、rolled_back、warnings；普通错误没有这些键时不动。"""
    step = body.get("step")
    if isinstance(step, int) and not isinstance(step, bool) and step >= 0:
        error.step = step
    path = clean_step_path(body.get("path"))
    if path:
        error.path = path
    rolled_back = body.get("rolled_back")
    if isinstance(rolled_back, bool):
        error.rolled_back = rolled_back
        if rolled_back and error.code == _OUTCOME_UNKNOWN and error.hint is None:
            error.hint = "该步骤返回结果未知，但外层组合事务已确认回滚、未写入且幂等键已释放"
    warnings = body.get("warnings")
    if isinstance(warnings, list):
        error.warnings = [code for code in warnings if isinstance(code, str) and _WARNING.fullmatch(code)] or None


def _hint(body: dict) -> str | None:
    hint = body.get("hint")
    if not isinstance(hint, str):
        return None
    hint = hint.strip()
    if not hint or len(hint) > _HINT_MAX or _CONTROL.search(hint):
        return None
    return hint


def _unavailable_detail(body: dict) -> dict | None:
    """503 unavailable 仅透传已知的 detail.reason（当前为 no_connection），其余键一律丢弃。"""
    detail = body.get("detail")
    reason = detail.get("reason") if isinstance(detail, dict) else None
    if isinstance(reason, str) and reason in _UNAVAILABLE_REASONS:
        return {"reason": reason}
    return None


def _detail(body: dict, status: int = 400, scalars: bool = False, limit: int = _DETAIL_MAX) -> dict | None:
    detail = body.get("detail")
    if not isinstance(detail, dict) or not detail:
        return None
    if status == 403 or scalars:
        # 拒绝类（403）、结果未知（outcome_unknown）只透传标量（如写入策略的 type、op，类型不符的 reason、id），
        # 不透传列表、对象，免得带出编码清单。
        detail = {key: _safe(value) for key, value in detail.items() if _scalar(value)}
        if not detail:
            return None
    try:
        text = json.dumps(detail, ensure_ascii=False, allow_nan=False)
    except (TypeError, ValueError):
        return None
    if len(text.encode("utf-8")) > limit:
        return None
    return detail


def _scalar(value: object) -> bool:
    return value is None or isinstance(value, (str, bool, int, float))


def _safe(value: object) -> object:
    return clip_message(value) if isinstance(value, str) else value


def _retry_after(code: str, body: dict, header: str | None = None) -> int | None:
    # 先看桥的 Retry-After 头；写入限额、报表限频、许可已满时桥把等待秒数放在 detail.retry_after_seconds；
    # 都读不到时用表里的缺省。
    sent = _header_seconds(header)
    if sent is not None:
        return sent
    fallback = _RETRY_AFTER.get(code)
    if code not in _DETAIL_WAIT:
        return fallback
    detail = body.get("detail")
    wait = detail.get("retry_after_seconds") if isinstance(detail, dict) else None
    if isinstance(wait, int) and not isinstance(wait, bool) and _wait_ok(wait):
        return wait
    return fallback


def _header_seconds(header: str | None) -> int | None:
    text = header.strip() if isinstance(header, str) else ""
    if not (text.isascii() and text.isdecimal() and len(text) <= 5):
        return None
    return int(text) if _wait_ok(int(text)) else None


def _wait_ok(seconds: int) -> bool:
    return 1 <= seconds <= 86400


def default_retry_after(code: str) -> int | None:
    """错误码的缺省 Retry-After 秒数（本服务自己拒绝时也用，如写入策略的 write_frozen）；不可重试的码为 None。"""
    return _RETRY_AFTER.get(code)


def _status_for(code: str, status: int) -> int:
    mapped = _STATUS_BY_CODE.get(code)
    if mapped is not None:
        return mapped
    if code.startswith("workflow_"):
        return 409
    if 400 <= status <= 599:
        return status
    return 502


def _make(status: int, code: str, message: str) -> ApiError:
    if status == 409:
        return conflict(message, code)
    if status == 422:
        return unprocessable(message, code)
    if status == 502:
        return bad_gateway(message, code)
    if status == 503:
        return unavailable(message, code)
    if status == 504:
        return timeout_error(message, code)
    return ApiError(status, code, message)
