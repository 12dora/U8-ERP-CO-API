"""生产订单修改（vouchers/update，type=production_order）的请求校验。与桥 MoUpdateReq 一致，字段名不分大小写。"""

from __future__ import annotations

from typing import Any

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_line_ops import LINE_CONTROL_KEYS
from u8co_api.co_models_mo import CoMoCreatedLine, _date, _get, _only, _text, check_qty
from u8co_api.co_models_mo_comps import check_line, check_mix, has_components
from u8co_api.co_models_mo_create import check_line as check_new_line
from u8co_api.co_models_mo_subs import BODY_DEFINES, HEAD_DEFINES, check_allocations, check_defines

LINES_MAX = 50
_ID_MAX = 2147483647
_HEAD = {"remark": 255, **{f"define{n}": 0 for n in HEAD_DEFINES}}
# 行上可改的文本字段和最大长度；qty 和自定义项另查。
_LINE_TEXT = {
    "start_date": 10, "due_date": 10, "remark": 255, "mo_type": 20, "dept_code": 12, "wh_code": 10, "inv_code": 60
}
_LINE_KEYS = {
    "op": 0, "line_id": 0, "qty": 0, "allocations": 0, "components": 0, **_LINE_TEXT,
    **{f"define{n}": 0 for n in BODY_DEFINES},
}


def check_mo_update(kind: str, head: dict | None, lines: list[dict] | None) -> bool:
    """生产订单修改不合规抛 ValueError（API 层 422），合规返回 True；其它类型不查，返回 False。"""
    if kind != "production_order":
        return False
    head = head or {}
    _only(head, _HEAD)
    _text(head, "remark", 255, required=False)
    check_defines(head, HEAD_DEFINES, clear=True)
    rows = lines or []
    if not rows and all(value is None for value in head.values()):
        raise ValueError("没有要修改的内容")
    if len(rows) > LINES_MAX:
        raise ValueError("生产订单修改的明细不能超过 50 行")
    seen: set[int] = set()
    for row in rows:
        _check_line(row, seen)
    if has_components(rows):
        check_mix(head, rows)
    return True


def _check_line(row: dict, seen: set[int]) -> None:
    op = _get(row, "op")
    if op == "add":
        _added(row)
        return
    if op == "delete":
        _only(row, {"op": 0, "line_id": 0})
        _line_id(_get(row, "line_id"), seen)
        return
    if op != "update":
        raise ValueError("op 只能是 add、update 或 delete")
    if _get(row, "components") is not None:
        _line_id(_get(row, "line_id"), seen)
        check_line(row)
        return
    _only(row, _LINE_KEYS)
    _line_id(_get(row, "line_id"), seen)
    if not any(value is not None for key, value in row.items() if key.lower() not in LINE_CONTROL_KEYS):
        raise ValueError("修改行至少再改一个字段")
    for key, limit in _LINE_TEXT.items():
        _text(row, key, limit, required=False)
    check_defines(row, BODY_DEFINES, clear=True)
    # 其余文本字段送空串表示清空；存货只用于核对。
    _not_empty(row, "inv_code")
    if _get(row, "qty") is not None:
        check_qty(_get(row, "qty"), "qty")
    if _get(row, "allocations") is not None:
        check_allocations(_get(row, "allocations"))
    _dates(row)


def _added(row: dict) -> None:
    """新增行：字段同新增生产订单，不收 components（U8 按物料清单展开）。"""
    if _get(row, "components") is not None:
        raise ValueError("新增订单行不收 components，请保存后再修改子件")
    check_new_line({key: value for key, value in row.items() if key.lower() != "op"})


def _dates(row: dict) -> None:
    # 只给一个日期时，和库里另一个日期的先后由桥核对。
    start, due = _get(row, "start_date"), _get(row, "due_date")
    start = None if start is None else _date(start, "start_date")
    due = None if due is None else _date(due, "due_date")
    if start is not None and due is not None and due < start:
        raise ValueError("due_date 不能早于 start_date")


def _line_id(value: object, seen: set[int]) -> None:
    if type(value) is not int or not 1 <= value <= _ID_MAX:
        raise ValueError("line_id 无效")
    if value in seen:
        raise ValueError("line_id 重复")
    seen.add(value)


def _not_empty(row: dict, key: str) -> None:
    value = _get(row, key)
    if isinstance(value, str) and not value.strip():
        raise ValueError(key + " 不能为空")


class CoMoSubsChanged(BaseModel):
    """生产订单修改里替代料改了的一个子件。"""

    model_config = ConfigDict(extra="allow")
    line_id: int = Field(description="明细主键 MoDId")
    allocate_id: int = Field(description="子件主键 AllocateId（只改替代料时不变）")
    sort_seq: int = Field(description="子件行号")
    inv_code: str = Field(description="子件存货编码")
    substitutes: list[dict[str, Any]] = Field(
        description="替代料：sequence、inv_code、factor、replace_flag、eff_begin、eff_end，有值的自由项 free1–free10，自定义项有值时 defines"
    )


class CoMoUpdateOut(BaseModel):
    """生产订单修改响应里的专有字段；其它类型省略。"""

    model_config = ConfigDict(extra="ignore")
    allocates: int | None = Field(None, description="生产订单修改：保存后全部行的子件总行数。其它类型省略")
    details: list[CoMoCreatedLine] | None = Field(
        None, description="生产订单修改：每行的主键、行号、存货、数量、状态和子件行数。其它类型省略"
    )
    changed: int | None = Field(
        None,
        description="生产订单修改：本次变更的行数（含新增、删除及仅修改替代料的行，修改表头自定义项时为全部行；0 表示请求与现值相同、未写入）。其他类型省略",
    )
    allocations: list[CoMoSubsChanged] | None = Field(
        None, description="生产订单修改：替代料发生变更的子件及回读的替代料（形状同读取）。未修改替代料或其他类型时省略"
    )
