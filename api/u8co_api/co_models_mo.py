"""生产订单新增（vouchers/create，type=production_order）的响应明细，以及生产订单、物料清单请求共用的字段校验。请求校验在 co_models_mo_create。"""

from __future__ import annotations

import datetime as dt
import math
import re
import unicodedata
from decimal import Decimal, InvalidOperation

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.errors import FieldValueError

_OUT = ConfigDict(extra="ignore")
_QTY_MAX = Decimal(10**12)
# 与桥 TryParseExact("yyyy-MM-dd") 一致：四位年、两位月日，只收 ASCII 数字（fromisoformat 还收 2026-W39-1 这类写法）。
_DATE = re.compile(r"[0-9]{4}-[0-9]{2}-[0-9]{2}")
# datetime 列的最早日期（SQL Server datetime 范围下限），与桥 BomReq.MinDatetime 一致；更早的日期写库会转换溢出。
MIN_DATETIME = dt.datetime(1753, 1, 1)


def _only(row: dict, allowed: dict) -> None:
    for key in row:
        if key.lower() not in allowed:
            raise ValueError("不能设置字段 " + key)


def _get(row: dict, name: str) -> object:
    for key, value in row.items():
        if key.lower() == name:
            return value
    return None


def _text(row: dict, key: str, limit: int, *, required: bool) -> None:
    value = _get(row, key)
    if value is None:
        return
    if not isinstance(value, str):
        raise ValueError(key + " 必须是字符串")
    text = value.strip()
    if required and not text:
        raise ValueError("缺少字段 " + key)
    if len(text) > limit:
        raise ValueError(f"{key} 不能超过 {limit} 个字符")
    if any(_is_control(char) for char in text):
        raise ValueError(key + " 含控制字符")


def _is_control(char: str) -> bool:
    # 只拒控制、格式、代理、私用、未分配（Unicode 类别 C*）；全角空格等分隔符照收。
    return char != " " and unicodedata.category(char)[0] == "C"


def _number(value: object, key: str) -> Decimal:
    if isinstance(value, bool) or not isinstance(value, int | float):
        raise ValueError(key + " 必须是数")
    if isinstance(value, float) and not math.isfinite(value):
        raise ValueError(key + " 必须是有限数")
    try:
        return Decimal(str(value))
    except InvalidOperation as exc:
        raise ValueError(key + " 必须是数") from exc


def check_qty(value: object, key: str) -> None:
    """生产订单、物料清单的数量与用量：大于 0、不超过 1e12、最多 6 位小数。"""
    qty = _number(value, key)
    check_qty_bounds(qty, qty, key)


def check_qty_range(number: Decimal, key: str) -> None:
    if number <= 0 or number > _QTY_MAX:
        raise ValueError(key + " 必须大于 0 且不超过 1000000000000")


def check_qty_bounds(number: Decimal, written: object, key: str) -> None:
    """number 用于比较范围，written（请求里的写法）用于数小数位。"""
    check_qty_range(number, key)
    exact = Decimal(str(written))
    if exact != exact.quantize(Decimal("0.000001")):
        raise ValueError(key + " 最多 6 位小数")


def check_rate(value: object, key: str) -> None:
    """损耗率：0 到小于 100、最多 3 位小数。"""
    rate = _number(value, key)
    if rate < 0 or rate >= 100:
        raise ValueError(key + " 必须是 0 到小于 100 的数")
    if rate != rate.quantize(Decimal("0.001")):
        raise ValueError(key + " 最多 3 位小数")


def _date(value: object, key: str) -> dt.date:
    text = value.strip() if isinstance(value, str) else ""
    try:
        if _DATE.fullmatch(text) is None:
            raise ValueError(text)
        parsed = dt.datetime.strptime(text, "%Y-%m-%d")
    except ValueError as exc:
        raise ValueError(key + " 必须是 yyyy-MM-dd") from exc
    check_min_datetime(parsed, key)
    return parsed.date()


def check_min_datetime(value: dt.datetime, key: str) -> None:
    if value < MIN_DATETIME:
        raise FieldValueError(key, key + " 不能早于 1753-01-01")


class CoMoComponentChanged(BaseModel):
    """生产订单修改（components）里改动的一个子件。"""

    model_config = _OUT
    allocate_id: int = Field(description="子件主键 AllocateId（新增的是新主键，修改、删除的不变）")
    sort_seq: int = Field(description="子件行号")
    inv_code: str = Field(description="子件存货编码")
    qty: float = Field(description="子件数量（删除的是原数量）")
    op: str = Field(description="add、update 或 delete")


class CoMoCreatedLine(BaseModel):
    model_config = _OUT
    line_id: int = Field(description="明细主键 MoDId")
    sort_seq: int = Field(description="行号")
    inv_code: str = Field(description="存货编码")
    qty: float = Field(description="生产数量")
    status: int = Field(description="行状态：1、2 未审核，3 已审核，4 已关闭。U8API 新增的订单是 2")
    allocates: int = Field(description="子件行数（U8 展开的或请求给出的）；0 表示没有子件")
    source_line_id: int | None = Field(
        None, description="参照销售订单生单：来源销售订单行 iSOsID。其它场合省略"
    )
    cust_bom: bool | None = Field(None, description="参照销售订单生单：是否按销售订单的选配结果展开子件。其它场合省略")
    components: list[CoMoComponentChanged] | None = Field(
        None, description="生产订单修改带 components：这一行改动的子件。其它场合省略"
    )
