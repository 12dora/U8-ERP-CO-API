"""单据表头、表体行的校验（只收字符串键、标量值，表体行数上限以桥 maxLines 为准，采购手工结算固定 400 行）。从 u8co_client 拆出，供 U8CoClient 用。

例外：物料清单（bom）行的 substitutes、locators 是对象数组，每项只收标量；生产订单修改行的 allocations 是对象数组，
每项里的 substitutes 再是对象数组、defines 是对象（嵌套最多三层，叶子只收标量）。
"""

from __future__ import annotations

from typing import Any

from co.client.u8co_kinds import SETTLE_LINES_MAX, whole_generate


# 值可以是对象数组的字段，按单据类型登记（与桥 NestedFields、API co_models_nested 一致）：
# 检验单表头的 items（u8co_qm.qm_head 细查），物料清单明细行的 substitutes、locators（每项只收标量），
# 生产订单修改行的 allocations（每项可再嵌对象数组、对象）。
NESTED_HEAD = {kind: ("items",) for kind in ("qm_incoming_check", "qm_product_check", "qm_other_check")}
# 霰弹豁免：能带 positions（一行多个货位）的入出库单，API、客户端、桥分包发布，各存一份类型表。
POSITION_KINDS = ("purchase_in", "other_in", "other_out", "product_in", "material_out", "sale_out")
NESTED_LINES = {
    "bom": ("substitutes", "locators"),
    "production_order": ("allocations", "components"),
    **{kind: ("positions", "serials") for kind in POSITION_KINDS},
    "transfer": ("serials",),
}
# 数组项里还能再嵌的层数（allocations → substitutes → defines）；其余登记字段的项只收标量。
_DEEP = {"allocations": 2}


def _row(row: object, nested: tuple[str, ...] = (), depth: int = 0) -> dict[str, Any]:
    if not isinstance(row, dict):
        raise ValueError("head 和 lines 的每一行必须是对象")
    clean: dict[str, Any] = {}
    for key, value in row.items():
        if type(key) is not str or key == "":
            raise ValueError("字段名必须是非空字符串")
        if key.lower() == "serials" and "serials" in nested and value in ([], ()) and "op" in row:
            clean[key] = []  # 修改的行：空数组为清空该行的序列号
            continue
        clean[key] = _cell(key, value, nested, depth)
    return clean


def _serial_list(value: object) -> list[str]:
    if not isinstance(value, (list, tuple)) or not value or not all(isinstance(v, str) for v in value):
        raise ValueError("serials 必须是非空的字符串数组")
    return list(value)


def _cell(key: str, value: object, nested: tuple[str, ...], depth: int) -> Any:
    if type(value) in (list, tuple) and key.lower() in nested and key.lower() == "serials":
        return _serial_list(value)
    if type(value) in (list, tuple) and (key.lower() in nested or depth > 0):
        deep = _DEEP.get(key.lower(), 0) if depth == 0 else depth - 1
        return [_row(item, (), deep) for item in value]
    if type(value) is dict and depth > 0:
        return _row(value, (), depth - 1)
    if type(value) not in (str, int, float, bool):
        raise ValueError("字段值只能是字符串、数字或布尔")
    return value


def _rows(lines: object, most: int | None = None, kind: str = "") -> list[dict[str, Any]]:
    if not isinstance(lines, (list, tuple)) or len(lines) < 1:
        raise ValueError(f"lines 必须是 1 到 {most} 行" if most is not None else "lines 必须是非空数组")
    if most is not None and len(lines) > most:
        raise ValueError(f"lines 必须是 1 到 {most} 行")
    nested = NESTED_LINES.get(kind, ())
    return [_row(item, nested) for item in lines]


# 新增时明细行可带 serials（序列号字符串数组）的库存单据（与 API co_models_serials、桥 StockSnReq 一致；个数等细查在服务端）。
# 霰弹豁免：新增可带序列号的库存单据类型，API 与客户端分包发布各存一份。
SERIAL_CREATE_TYPES = ("purchase_in", "other_in", "other_out", "sale_out", "transfer", "material_out")


def _serials(kind: str, row: object) -> tuple[object, list[str] | None]:
    """取出行上的 serials：返回（其余字段的行，序列号列表）；没有 serials 时原样返回、列表为 None。"""
    if not isinstance(row, dict) or kind not in SERIAL_CREATE_TYPES:
        return row, None
    keys = [k for k in row if isinstance(k, str) and k.lower() == "serials"]
    if len(keys) > 1:
        raise ValueError("serials 只能写一次（不分大小写）")
    if not keys:
        return row, None
    key = keys[0]
    return {k: v for k, v in row.items() if k != key}, _serial_list(row[key])


def _create_rows(kind: str, lines: object) -> list[dict[str, Any]]:
    """新建的表体：采购手工结算（purchase_settle）最多 SETTLE_LINES_MAX 行（账套选项由桥检查），其余由桥按 maxLines 校验。库存单据行的 serials 原样带上。"""
    cap: int | None = SETTLE_LINES_MAX if kind == "purchase_settle" else None
    if not isinstance(lines, (list, tuple)):
        return _rows(lines, cap, kind)
    split = [_serials(kind, row) for row in lines]
    rows = _rows([row for row, _ in split], cap, kind)
    for row, (_, serials) in zip(rows, split, strict=True):
        if serials is not None:
            row["serials"] = serials
    return rows


def _present_row(row: object) -> dict[str, Any] | None:
    if row is None:
        return None
    clean = _row(row)
    if not clean:
        return None
    return clean


def _present_lines(lines: object, kind: str = "") -> list[dict[str, Any]] | None:
    if lines is None or (isinstance(lines, (list, tuple)) and len(lines) == 0):
        return None
    return _rows(lines, kind=kind)


def _gen_lines(kind: str, lines: object, source: str = "") -> list[dict[str, Any]] | None:
    if lines is None and whole_generate(kind, source):
        return None  # 销售出库、红字销售发票（参照退货单）、采购结算、采购入库（参照到货单）省略 lines 时整单生成
    if kind == "sale_out" and isinstance(lines, (list, tuple)):
        lines = [_drop_null_wh(row) for row in lines]
    return _rows(lines, kind=kind)


def _drop_null_wh(row: object) -> object:
    """销售出库生单的行：出库仓库 cwhcode 给 None 算没给（与 API、桥一致）；重复给出时不处理。"""
    if not isinstance(row, dict):
        return row
    keys = [k for k in row if isinstance(k, str) and k.lower() == "cwhcode"]
    return {k: v for k, v in row.items() if k != keys[0]} if len(keys) == 1 and row[keys[0]] is None else row
