"""固定资产变动单新增：/v1/fa/changes/create。混入 U8CoClient（经 u8co_ia_voucher 的基类并入，u8co_client.py 有行数上限）。

为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」）：card（卡片编号）或 asset_no（资产编号）二选一，
change_type 1 到 13（U8 的变动类型），value 是变动金额（大于 0、最多 2 位小数），reason 必填。
目前只办理现场实测通过的 1 原值增加、2 原值减少、11 计提减值准备；其余类型（部门转移、使用状况、折旧方法等）桥一律回
409 state_mismatch「该变动类型暂不支持经接口办理，请在 U8 客户端操作」。变动日期和期间取固定资产当前期间，U8 在卡片上生成新版本。
没有撤销：变动单删除请在 U8 客户端处理。预演用 client.dry()（validate，停在 U8 组件之前），幂等键用 idempotency_key 或 client.keyed(key)。
"""

from __future__ import annotations

import re
from dataclasses import dataclass
from decimal import Decimal, InvalidOperation
from typing import TYPE_CHECKING, Any

from co.client.u8co_gl_arc import _common, _int, _text
from co.client.u8co_idem import with_key

if TYPE_CHECKING:
    from co.client.u8co_client import U8Call

FA_CHANGE_ROUTE = "/v1/fa/changes/create"
SUPPORTED_TYPES = (1, 2, 11)
_AMOUNT = re.compile(r"[0-9]{1,12}(\.[0-9]{1,2})?\Z")


@dataclass(frozen=True)
class FaChangeAsk:
    """card 与 asset_no 二选一；value 是变动金额。空串 / None 表示不传。"""

    change_type: int
    reason: str
    card: str = ""
    asset_no: str = ""
    value: str = ""
    site_after: str = ""
    handler: str = ""
    currency: str = ""
    exchange_rate: str | int | float | None = None


class U8CoFaChangeMixin:
    def call(self, route: str, fields: dict[str, Any]) -> dict[str, Any]:
        raise NotImplementedError

    def fa_change_create(self, call: U8Call, ask: FaChangeAsk, idempotency_key: str | None = None) -> dict[str, Any]:
        """新增固定资产变动单。期间已结账 409 period_closed，卡片已减少或本期新增 409 state_mismatch，U8 拒绝 409 u8_rejected；
        U8 已处理但回读不到新变动单时 504（先用 reports/fa_changes 核对，不要直接重发）。"""
        return self.call(FA_CHANGE_ROUTE, with_key(fa_change_fields(call, ask), idempotency_key))


def _number(value: object, label: str) -> Decimal:
    if isinstance(value, bool) or not isinstance(value, (int, float, str)):
        raise ValueError(f"{label} 必须是数字")
    try:
        number = Decimal(str(value).strip())
    except InvalidOperation:
        raise ValueError(f"{label} 必须是数字") from None
    if not number.is_finite():
        raise ValueError(f"{label} 必须是数字")
    return number


def _value(kind: int, value: str) -> str | None:
    """支持的类型必须是大于 0 的金额；其余类型桥回 409，给了就原样带上，没给不要求。"""
    if kind not in SUPPORTED_TYPES and not value:
        return None
    text = _text(value, "value", 50).strip()
    if kind in SUPPORTED_TYPES and (_AMOUNT.fullmatch(text) is None or Decimal(text) <= 0):
        raise ValueError("value 必须是大于 0 的金额，最多 2 位小数")
    return text


def fa_change_fields(call: U8Call, ask: FaChangeAsk) -> dict[str, Any]:
    if bool(ask.card) == bool(ask.asset_no):
        raise ValueError("card（卡片编号）与 asset_no（资产编号）必须给且只能给一个")
    kind = _int(ask.change_type, "change_type", 1, 13)
    fields = _common(call)
    if ask.card:
        fields["card"] = _text(ask.card, "card", 20)
    else:
        fields["asset_no"] = _text(ask.asset_no, "asset_no", 37)
    fields["change_type"] = kind
    value = _value(kind, ask.value)
    if value is not None:
        fields["value"] = value
    fields["reason"] = _text(ask.reason, "reason", 200)
    for name, limit in (("site_after", 50), ("handler", 20), ("currency", 8)):
        text = getattr(ask, name)
        if text:
            fields[name] = _text(text, name, limit)
    if ask.exchange_rate is not None:
        rate = _number(ask.exchange_rate, "exchange_rate")
        if rate <= 0 or rate > 1000000 or not ask.currency:
            raise ValueError("exchange_rate 必须大于 0，且要同时给 currency")
        fields["exchange_rate"] = ask.exchange_rate
    return fields
