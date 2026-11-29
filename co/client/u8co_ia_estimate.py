"""存货核算暂估成本录入：/v1/ia/estimate_cost。混入 U8CoClient。

给未记账、未结算的普通采购入库单行录入暂估的不含税单价和金额（U8「存货核算 → 暂估成本录入」）：lines 是
[(inbound_line, unit_cost, amount)]，inbound_line 是采购入库单行 ID（RdRecords01.AutoID），unit_cost 是不含税单价（≥ 0），
amount 省略按单价 × 数量取整到分（给了就原样写入，最多 4 位小数）；expect 是改前的 (inbound_line, unit_cost, amount)，
与当前不符 409（unit_cost / amount 为 None 表示当前为空）。响应 lines[].previous 是改前的值：把它作为 unit_cost / amount
再调一次即恢复（previous 为 None 的行要清空只能在 U8 客户端做）。
第二级写入：桥 config.json 的 enableReplicatedWrites 缺省关闭（403 feature_disabled）；打开后只对 testAccounts 里的账套开放，
其余账套桥在登录前返回 403 test_account_only。预演用 client.dry()（rollback 模式），幂等键用 idempotency_key 或 client.keyed(key)。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from decimal import Decimal
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common, _int
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

IA_ESTIMATE_ROUTE = "/v1/ia/estimate_cost"
LINE_MAX = 200
_INT32_MAX = 2147483647
_NUMBER = re.compile(r"^[0-9]{1,12}(\.[0-9]+)?\Z")


@dataclass(frozen=True)
class IaEstimateLine:
    """一行：unit_cost、amount 是数字或数字文本；amount 为 None 表示按单价 × 数量取整。作 expect 用时 None 表示当前为空。"""

    inbound_line: int
    unit_cost: str | int | float | Decimal | None = None
    amount: str | int | float | Decimal | None = None


class U8CoIaEstimateMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def ia_estimate_cost(
        self,
        call: U8Call,
        lines: tuple[IaEstimateLine, ...] | list[IaEstimateLine],
        expect: tuple[IaEstimateLine, ...] | list[IaEstimateLine] = (),
        idempotency_key: str | None = None,
    ) -> dict[str, Any]:
        """录入暂估成本。已记账、已结算、不支持的单据 409 state_mismatch，月份已结账 409 period_closed；
        已提交但回读不一致 504（先核对再决定是否重发）。"""
        return self.call(IA_ESTIMATE_ROUTE, with_key(ia_estimate_fields(call, lines, expect), idempotency_key))


def _number(value: object, label: str, scale: int) -> str:
    if isinstance(value, bool) or not isinstance(value, (int, float, str, Decimal)):
        raise ValueError(f"{label} 必须是非负数")
    if isinstance(value, float):
        value = Decimal(repr(value))
    text = format(value, "f") if isinstance(value, Decimal) else str(value).strip()
    if _NUMBER.fullmatch(text) is None:
        raise ValueError(f"{label} 必须是非负数（最多 12 位整数，不带指数）")
    if len(text.partition(".")[2]) > scale:
        raise ValueError(f"{label} 最多 {scale} 位小数")
    return text


def _line(row: IaEstimateLine, at: str, expect: bool) -> dict[str, Any]:
    out: dict[str, Any] = {"inbound_line": _int(row.inbound_line, f"{at}.inbound_line", 1, _INT32_MAX)}
    if row.unit_cost is None:
        if not expect:
            raise ValueError(f"{at}.unit_cost 必须给")
    else:
        out["unit_cost"] = _number(row.unit_cost, f"{at}.unit_cost", 10)
    if row.amount is not None:
        out["amount"] = _number(row.amount, f"{at}.amount", 4)
    return out


def ia_estimate_fields(
    call: U8Call, lines: tuple[IaEstimateLine, ...] | list[IaEstimateLine], expect: tuple[IaEstimateLine, ...] | list[IaEstimateLine]
) -> dict[str, Any]:
    if not 1 <= len(lines) <= LINE_MAX:
        raise ValueError(f"lines 必须是 1 到 {LINE_MAX} 行")
    rows = [_line(row, f"lines.{i}", False) for i, row in enumerate(lines)]
    ids = [row["inbound_line"] for row in rows]
    if len(set(ids)) != len(ids):
        raise ValueError("lines 有重复的入库单行")
    fields = _common(call)
    fields["lines"] = rows
    if expect:
        olds = [_line(row, f"expect.{i}", True) for i, row in enumerate(expect)]
        seen = [row["inbound_line"] for row in olds]
        if len(set(seen)) != len(seen) or not set(seen) <= set(ids):
            raise ValueError("expect 的入库单行必须各不相同且都在 lines 里")
        fields["expect"] = olds
    return fields
