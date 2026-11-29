"""固定资产变动单新增：/v1/fa/changes/create。混入 U8CoClient（经 u8co_ia_voucher 的基类并入，u8co_client.py 有行数上限）。

为一张在用的固定资产卡片新增变动单（U8「固定资产 → 变动单」）：card（卡片编号）或 asset_no（资产编号）二选一，
change_type 1 到 13（U8 的变动类型），value 是变动内容，reason 必填。办理现场实测通过的类型，value 按类型取值：
1 原值增加、2 原值减少、11 计提减值准备：变动金额（大于 0、最多 2 位小数）；5 累计折旧调整：变动后的累计折旧（不小于 0）；
6 使用年限调整：变动后的使用年限（月，1 到 999）；8 工作总量调整：变动后的工作总量（大于 0）；
9 净残值调整：变动后的净残值金额（不是净残值率，不小于 0）；4 使用状况调整、7 折旧方法调整、10 类别调整：变动后的编码。
7 改为按工作量计提的折旧方法时要给 work_total（工作总量）、work_unit（工作量单位），work_done（累计工作量）缺省 0；
其余情况不给这三项。3 部门转移、12 转回减值准备、13 减值准备期初桥一律回 409 state_mismatch，请在 U8 客户端操作。
变动日期和期间取固定资产当前期间，U8 在卡片上生成新版本。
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
SUPPORTED_TYPES = (1, 2, 4, 5, 6, 7, 8, 9, 10, 11)
_CODE_TYPES = (4, 7, 10)
_LIFE_TYPE = 6
_ZERO_OK_TYPES = (5, 9)
_METHOD_TYPE = 7
_AMOUNT = re.compile(r"[0-9]{1,12}(\.[0-9]{1,2})?")
_CODE = re.compile(r"[0-9A-Za-z_.-]{1,20}")
_MONTHS = re.compile(r"[1-9][0-9]{0,2}")


@dataclass(frozen=True)
class FaChangeAsk:
    """card 与 asset_no 二选一；value 是变动内容（金额、月数、工作总量或编码，随 change_type）。空串 / None 表示不传。
    work_total、work_unit、work_done 只在 7 改为按工作量计提的折旧方法时给。"""

    change_type: int
    reason: str
    card: str = ""
    asset_no: str = ""
    value: str = ""
    site_after: str = ""
    handler: str = ""
    currency: str = ""
    exchange_rate: str | int | float | None = None
    work_total: str | int | float | None = None
    work_unit: str = ""
    work_done: str | int | float | None = None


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
    """支持的类型按类型校验 value；其余类型桥回 409，给了就原样带上，没给不要求。"""
    if kind not in SUPPORTED_TYPES and not value:
        return None
    text = _text(value, "value", 50).strip()
    if kind in SUPPORTED_TYPES:
        _check_value(kind, text)
    return text


def _check_value(kind: int, text: str) -> None:
    if kind in _CODE_TYPES:
        if _CODE.fullmatch(text) is None:
            raise ValueError("value 必须是编码：1 到 20 个数字、字母、下划线、点或连字符")
    elif kind == _LIFE_TYPE:
        if _MONTHS.fullmatch(text) is None:
            raise ValueError("value 必须是 1 到 999 的整数（变动后的使用年限，月）")
    elif _AMOUNT.fullmatch(text) is None or (kind not in _ZERO_OK_TYPES and Decimal(text) <= 0):
        floor = "不小于 0" if kind in _ZERO_OK_TYPES else "大于 0"
        raise ValueError(f"value 必须是{floor} 的金额（8 为工作总量），最多 2 位小数")


def _work(kind: int, ask: FaChangeAsk, fields: dict[str, Any]) -> None:
    """work_*：只有 7 收（目标方法要不要由桥查）；工作总量大于 0、累计工作量不小于 0，整数最多 12 位、最多 2 位小数。"""
    given = [name for name in ("work_total", "work_unit", "work_done") if getattr(ask, name) not in (None, "")]
    if given and kind != _METHOD_TYPE:
        raise ValueError(f"{given[0]} 只用于折旧方法调整（7）改为按工作量计提的方法")
    if ask.work_total is not None:
        fields["work_total"] = _quantity(ask.work_total, "work_total", positive=True)
    if ask.work_unit:
        fields["work_unit"] = _text(ask.work_unit, "work_unit", 10)
    if ask.work_done is not None:
        fields["work_done"] = _quantity(ask.work_done, "work_done", positive=False)


def _quantity(value: str | int | float, name: str, *, positive: bool) -> str | int | float:
    number = _number(value, name)
    text = value.strip() if isinstance(value, str) else format(number, "f")
    if _AMOUNT.fullmatch(text) is None or (positive and number <= 0):
        raise ValueError(f"{name} 必须是{'大于 0' if positive else '不小于 0'} 的数，整数最多 12 位、最多 2 位小数")
    return value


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
    _work(kind, ask, fields)
    return fields
