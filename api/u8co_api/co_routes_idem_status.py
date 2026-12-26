"""幂等键执行判定（idempotency/status）：键 K 在这个账套上执行过没有。注册见 co_routes.register_co_routes。

与 idempotency/get 不同：按调用方（已验签令牌的 caller）区分，不按操作员；答 not_executed 时桥同时封存这个键，
之后带这个键的写请求一律 409 key_fenced，不会再执行。caller 只由本服务按令牌填写，请求体不能带。
route（原请求的路径）必填：台账没有行时桥据它找文件记录，有成功记录答 executed，结果未知或中断遗留答 indeterminate，都不封存。
"""

from __future__ import annotations

from typing import Any, Literal

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_idem import BRIDGE_PREFIX, idempotency_fields, lookup_fields
from u8co_api.co_models import CoAuth
from u8co_api.co_models_ai import IdemPath
from u8co_api.co_service import bridge_of, prepare_call
from u8co_api.co_table import TAG_CO, CoRoute

STATUS_ACTION = "co:idempotency/status"
STATUS_PATH = "/v1/co/idempotency/status"
STATUS_BRIDGE_PATH = "/v1/idempotency/status"

STATUS_SUMMARY = "判定幂等键是否已执行"
STATUS_HELP = (
    "按 Idempotency-Key 和原请求路径 route 判定原写请求是否已在 U8 执行：executed 附单据，in_flight 仍在执行，"
    "indeterminate 无法判定（见 reason），not_executed 时同时封存这个键，之后带它的写请求一律 409 key_fenced、不执行。"
    "调用方和账套与原请求相同才查得到，不按操作员区分；当时的成功响应仍保留时一并返回。"
)

_KEY_PATTERN = r"^[\x21-\x7e]+$"
IdemReason = Literal[
    "nonatomic", "ledger_unavailable", "store_unavailable", "outcome_unknown", "orphaned", "fence_broken"
]
REASON_HELP = (
    "indeterminate 的原因：nonatomic 开始执行过、结果不明；ledger_unavailable 台账不可用；store_unavailable 无法读取幂等记录；"
    "outcome_unknown 当时结果未知；orphaned 当时执行中服务中断；fence_broken 已封存却又有执行记录，需要人工核对"
)
_IN_EXAMPLE = {"acc": "801", "operator": "op001", "key": "order-2026-0001", "route": "/v1/co/vouchers/create"}
_OUT_EXAMPLE = {
    "ok": True,
    "state": "executed",
    "source": "ledger",
    "atomic": True,
    "doc_kind": "sale_order",
    "doc_id": "1000123",
    "doc_code": "0000000123",
    "doc_exists": True,
    "created_at": "2026-12-08T08:00:00Z",
}


class IdemStatusIn(CoAuth):
    model_config = ConfigDict(extra="forbid", json_schema_extra={"examples": [_IN_EXAMPLE]})
    key: str = Field(
        ...,
        min_length=1,
        max_length=128,
        pattern=_KEY_PATTERN,
        description="原请求的 Idempotency-Key，1 到 128 个可见 ASCII 字符",
    )
    route: IdemPath = Field(
        ..., description="原请求的路径（必填，如 /v1/co/vouchers/create）：台账没有记录时据此查当时的幂等记录"
    )


class IdemStatusOut(BaseModel):
    model_config = ConfigDict(extra="allow", json_schema_extra={"examples": [_OUT_EXAMPLE]})
    ok: bool = Field(description="总是 true")
    state: Literal["executed", "not_executed", "in_flight", "indeterminate"] = Field(description="判定结果")
    reason: IdemReason | None = Field(None, description=REASON_HELP)
    source: Literal["ledger", "file"] | None = Field(
        None, description="executed 的依据：ledger 台账行；file 仅有当时的幂等记录（台账上线前或台账未写入）"
    )
    fenced: bool | None = Field(None, description="not_executed 时为 true：键已封存")
    atomic: bool | None = Field(None, description="executed 时：true 表示台账行与单据在同一事务里提交")
    doc_kind: str | None = Field(None, description="executed 时的单据种类（知道时）")
    doc_id: str | None = Field(None, description="executed 时的单据主键（知道时）")
    doc_code: str | None = Field(None, description="executed 时的单据编号（知道时）")
    doc_exists: bool | None = Field(None, description="单据当前是否存在；类型未知或无法查询时省略")
    body_sha: str | None = Field(None, description="原请求业务内容的摘要")
    route: str | None = Field(None, description="执行时的路径（如 /v1/co/vouchers/create）")
    created_at: str | None = Field(None, description="台账行的写入时间（UTC）")
    status: int | None = Field(None, description="当时的成功记录仍保留时：原请求的 HTTP 状态")
    response: dict[str, Any] | None = Field(None, description="当时的成功记录仍保留时：当时的成功响应")


def status_fields(caller, api_route: str, key: str) -> dict[str, str]:
    """转给桥的字段：原请求的桥路由、键、与原请求相同算法的 caller（按令牌，不取自请求体）。"""
    return lookup_fields(caller, api_route, key)


def run_idem_status(request, caller, action: str, bridge_path: str, body: IdemStatusIn) -> dict[str, Any]:
    payload = prepare_call(request, caller, action, body)
    # 这条路由本身不收 Idempotency-Key 头（带了照常 400）。
    idempotency_fields(request.headers, caller, bridge_path)
    payload.pop("key", None)
    payload.pop("route", None)
    payload.update(status_fields(caller, body.route, body.key))
    result = bridge_of(request, body.acc).call(bridge_path, payload)
    route = result.get("route") if isinstance(result, dict) else None
    if isinstance(route, str) and route.startswith(BRIDGE_PREFIX + "/v1/"):
        # 桥给的是桥路由（/u8co/v1/...），对外换成本服务的路径。
        result = {**result, "route": route.replace(BRIDGE_PREFIX + "/v1/", "/v1/co/", 1)}
    return result


IDEM_STATUS_ROUTES = (
    CoRoute(
        STATUS_PATH,
        STATUS_BRIDGE_PATH,
        IdemStatusIn,
        IdemStatusOut,
        STATUS_SUMMARY,
        STATUS_HELP,
        "coIdempotencyStatus",
        STATUS_ACTION,
        TAG_CO,
        runner=run_idem_status,
    ),
)
