"""总账现金流量录入：/v1/gl/vouchers/cash_flow。混入 U8CoClient。

整张替换一张已有凭证的现金流量。凭证用 period、sign、no 定位（登录年度）；lines 是要带现金流量的分录
[{"entry": 行号, "cash_flow": [{"item": 项目编码, "debit" 或 "credit": 金额}]}]，没列出的分录不再有现金流量，空列表清空。
已审核、已记账的凭证也可以改；作废凭证、总账已结账月份 409。U8 核对现金流量合计与凭证金额，不符时 409 u8_rejected。
预演用 client.dry()（桥 rollback 模式，保存后回滚），幂等键用 idempotency_key 或 client.keyed(key)。
"""

from __future__ import annotations

from dataclasses import dataclass, field
from typing import TYPE_CHECKING, Any

from co.client.u8co_idem import with_key
from co.client.u8co_gl_arc import GlKey, _cash_flow, _gl_keyed, _int

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

GL_CASH_FLOW_ROUTE = "/v1/gl/vouchers/cash_flow"
_MAX_LINES = 50


@dataclass(frozen=True)
class GlCashFlowAsk:
    """key 是凭证（期间、类别字、凭证号）；lines 是整张凭证的现金流量，空表示清空。"""

    key: GlKey
    lines: list[dict[str, Any]] = field(default_factory=list)


class U8CoGlCashFlowMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def gl_cash_flow(self, call: U8Call, ask: GlCashFlowAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        return self.call(GL_CASH_FLOW_ROUTE, with_key(gl_cash_flow_fields(call, ask), idempotency_key))


def gl_cash_flow_fields(call: U8Call, ask: GlCashFlowAsk) -> dict[str, Any]:
    fields = _gl_keyed(call, ask.key)
    if not isinstance(ask.lines, (list, tuple)) or len(ask.lines) > _MAX_LINES:
        raise ValueError(f"lines 必须是不超过 {_MAX_LINES} 条分录的数组")
    fields["lines"] = [_line(row) for row in ask.lines]
    entries = [row["entry"] for row in fields["lines"]]
    if len(entries) != len(set(entries)):
        raise ValueError("lines 里同一分录 entry 不能重复")
    return fields


def _line(row: object) -> dict[str, Any]:
    if not isinstance(row, dict) or set(row) != {"entry", "cash_flow"}:
        raise ValueError("lines 的每一项必须是只含 entry、cash_flow 的对象")
    flows = _cash_flow(row["cash_flow"])
    if not flows:
        raise ValueError("cash_flow 至少一项；分录不要现金流量时不列出该分录")
    return {"entry": _int(row["entry"], "分录行号 entry", 1, 32767), "cash_flow": flows}
