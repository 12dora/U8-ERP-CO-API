"""材料出库单参照限额领料单（vouchers/generate，type=material_out，source_type=limit_issue）：一次调用领料并分单。

不收表头；表体只收 source_line_id、quantity（负数是退料）、cbatch；split_by 是仓库之外的分单字段。
与桥 LimitIssueReq 一致。"""

from __future__ import annotations

from decimal import Decimal

from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_models_gen_row import RowValueError, check_at
from u8co_api.errors import FieldValueError

LIMIT_ISSUE = "limit_issue"
# 分单字段；仓库总是分开，写不写都一样。
SPLIT_NAMES = ("cwhcode", "cinvcode", "cdepcode", "cprocedurename", "cmanager")
_LINE = frozenset({"source_line_id", "quantity", "cbatch"})
SPLIT_BY_HELP = (
    "仅用于材料出库单参照限额领料单：除仓库外另按指定字段拆分为多张材料出库单，可选 "
    + "、".join(SPLIT_NAMES)
    + "，不重复；省略时只按仓库分"
)


def is_limit_gen(kind: str, source: str) -> bool:
    return kind == "material_out" and source == LIMIT_ISSUE


def check_split_by(kind: str, source: str, names: list[str] | None) -> None:
    if names is None:
        return
    if not is_limit_gen(kind, source):
        raise FieldValueError("split_by", "只有材料出库单参照限额领料单可以给 split_by")
    lows = [name.strip().lower() for name in names]
    if len(set(lows)) != len(lows) or not set(lows) <= set(SPLIT_NAMES):
        raise FieldValueError("split_by", "split_by 必须是不重复的分单字段数组：" + "、".join(SPLIT_NAMES))


def _row(row: dict) -> None:
    for key in row:
        if key.lower() not in _LINE:
            raise RowValueError(key, "不能设置字段 " + key)
        # 数量的范围在通用行校验里查过；位数同桥 MfgReq.SignedQty。
        if key.lower() == "quantity" and Decimal(str(row[key])).normalize().as_tuple().exponent < -6:
            raise RowValueError("quantity", "数量最多 6 位小数")


def check_limit_gen(head: dict | None, lines: list[dict]) -> None:
    for key in head or {}:
        raise FieldValueError("head." + key, "参照限额领料单生成材料出库单不收表头字段")
    if not 1 <= len(lines) <= VOUCHER_LINES_MAX:
        raise FieldValueError("lines", f"明细必须是 1 到 {VOUCHER_LINES_MAX} 行")
    for at, row in enumerate(lines):
        check_at(f"lines.{at}", _row, row)
