"""幂等键执行判定（idempotency/status）。混入 U8CoClient。

按「caller + 账套 + 键」判定写请求执行过没有：executed（附单据）、not_executed（桥同时封存这个键，之后带它的写请求
一律 409 key_fenced、不执行）、in_flight、indeterminate（reason：nonatomic / ledger_unavailable / store_unavailable /
outcome_unknown / orphaned / fence_broken）。不按操作员区分。
直接调用桥时 caller 缺省为 direct，与不带 caller 的写请求相同；route（原请求的写路由）必填：台账没有行时桥据它查当时的
幂等记录（成功 → executed，结果未知 / 中断 → indeterminate，都不封存），记录仍保留时一并带回当时的成功响应。
"""

from __future__ import annotations

from typing import TYPE_CHECKING, Any

from co.client.u8co_idem import check_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

STATUS_ROUTE = "/v1/idempotency/status"
_CALLER_MAX = 200


def status_fields(call: U8Call, key: str, route: str, caller: str | None = None) -> dict[str, Any]:
    fields: dict[str, Any] = {
        "acc": call.acc,
        "year": call.year,
        "operator": call.operator,
        "password": call.password,
        "date": call.date,
        "idempotency_key": check_key(key),
        "route": _bridge_route(route),
    }
    if caller is not None:
        if type(caller) is not str or not 1 <= len(caller) <= _CALLER_MAX:
            raise ValueError(f"caller 必须是 1 到 {_CALLER_MAX} 个字符")
        fields["caller"] = caller
    return fields


class U8CoIdemStatusMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def idempotency_status(self, call: U8Call, key: str, route: str, caller: str | None = None) -> dict[str, Any]:
        """键执行过没有：state 为 executed / not_executed（已封存）/ in_flight / indeterminate。route 是原请求的写路由。"""
        return self.call(STATUS_ROUTE, status_fields(call, key, route, caller))


def _bridge_route(route: str) -> str:
    # u8co_assist 继承本混入类，这里按需导入，避免循环导入。
    from co.client.u8co_assist import bridge_route

    return bridge_route(route)
