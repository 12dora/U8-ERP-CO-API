"""物料清单（type=bom）新增、修改的请求校验和新增响应的子件明细。与桥 BomReq 一致，字段名不分大小写。"""

from __future__ import annotations

from pydantic import BaseModel, ConfigDict, Field

from u8co_api.co_line_cap import VOUCHER_LINES_MAX
from u8co_api.co_models_bom_subs import FREE_KEYS, check_free, check_nested
from u8co_api.co_models_bom_subs import check_int as _int
from u8co_api.co_models_mo import _date, _get, _only, _text
from u8co_api.co_models_mo import check_qty as _qty
from u8co_api.co_models_mo import check_rate as _rate

_OUT = ConfigDict(extra="ignore")
_SEQ_MAX = 99999
_INT_MAX = 2147483647
LINES_MAX = VOUCHER_LINES_MAX
# 表头：新增必须有母件 inv_code。bom_type 缺省 1（标准 BOM）：version 省略时取最大版本加版本增量，
# eff_date 缺省为登录日期；2（替代 BOM）用 ident_code 区分，没有版本字段。修改时清单类型由桥按库里的清单核对。
_ALTERNATE = 2
_STANDARD_ONLY = ("version", "version_desc", "eff_date")
_ALTERNATE_ONLY = ("ident_code", "ident_desc")
_CREATE_HEAD = ("inv_code", "bom_type", *_STANDARD_ONLY, *_ALTERNATE_ONLY, "parent_scrap", *FREE_KEYS)
_EDIT_HEAD = ("version_desc", "eff_date", "ident_desc", "parent_scrap")
_IDENT_MAX = 20
# 明细字符串字段和最大长度；数值字段另查。
_TEXT = {"inv_code": 60, "op_seq": 4, "wh_code": 10, "remark": 255}
_ADD_KEYS = (
    "sort_seq",
    "op_seq",
    "inv_code",
    "base_qty_n",
    "base_qty_d",
    "comp_scrap",
    "wip_type",
    "wh_code",
    "remark",
    "optional",
    "mutex_rule",
    "substitutes",
    "locators",
    *FREE_KEYS,
)
_EDIT_KEYS = (
    "op_seq",
    "base_qty_n",
    "base_qty_d",
    "comp_scrap",
    "wip_type",
    "wh_code",
    "remark",
    "optional",
    "mutex_rule",
    "substitutes",
    "locators",
)


def check_bom_create(head: dict, lines: list[dict]) -> None:
    """不合规抛 ValueError（API 层 422）。"""
    _only(head, dict.fromkeys(_CREATE_HEAD))
    _text(head, "inv_code", 60, required=True)
    if _get(head, "inv_code") is None:
        raise ValueError("缺少字段 inv_code")
    _check_type(head)
    check_free(head)
    if _get(head, "version") is not None:
        _int(_get(head, "version"), "version", _INT_MAX)
    _check_head(head)
    if not 1 <= len(lines) <= LINES_MAX:
        raise ValueError(f"物料清单明细必须是 1 到 {LINES_MAX} 行")
    seqs: set[int] = set()
    for row in lines:
        _add_row(row, seqs)


def check_bom_update(head: dict | None, lines: list[dict] | None) -> None:
    head = head or {}
    _only(head, dict.fromkeys(_EDIT_HEAD))
    _check_head(head)
    keyed: set[int] = set()
    added: set[int] = set()
    for row in lines or []:
        _edit_row(row, keyed, added)


def _check_type(head: dict) -> None:
    kind = _get(head, "bom_type")
    alternate = kind is not None and _int(kind, "bom_type", _ALTERNATE) == _ALTERNATE
    for key in _STANDARD_ONLY if alternate else _ALTERNATE_ONLY:
        if _get(head, key) is not None:
            raise ValueError(("替代 BOM" if alternate else "标准 BOM") + "没有 " + key)
    if alternate:
        _text(head, "ident_code", _IDENT_MAX, required=True)
        if _get(head, "ident_code") is None:
            raise ValueError("缺少字段 ident_code")


def _check_head(head: dict) -> None:
    _text(head, "version_desc", 255, required=False)
    _text(head, "ident_desc", 60, required=False)
    if _get(head, "eff_date") is not None:
        _date(_get(head, "eff_date"), "eff_date")
    if _get(head, "parent_scrap") is not None:
        _rate(_get(head, "parent_scrap"), "parent_scrap")


def _add_row(row: dict, seqs: set[int]) -> None:
    _only(row, dict.fromkeys(_ADD_KEYS))
    if _get(row, "inv_code") is None:
        raise ValueError("缺少字段 inv_code")
    if _get(row, "base_qty_n") is None:
        raise ValueError("缺少字段 base_qty_n")
    check_free(row)
    if _get(row, "sort_seq") is not None:
        seq = _int(_get(row, "sort_seq"), "sort_seq", _SEQ_MAX)
        if seq in seqs:
            raise ValueError(f"sort_seq 重复：{seq}")
        seqs.add(seq)
    _fields(row, False)


def _edit_row(row: dict, keyed: set[int], added: set[int]) -> None:
    op = row.get("op")
    rest = {key: val for key, val in row.items() if key.lower() != "op"}
    if op == "add":
        _add_row(rest, added)
        return
    if op not in ("update", "delete"):
        raise ValueError("op 只能是 add、update 或 delete")
    if _get(rest, "sort_seq") is None:
        raise ValueError("修改和删除行必须带 sort_seq")
    seq = _int(_get(rest, "sort_seq"), "sort_seq", _SEQ_MAX)
    if seq in keyed:
        raise ValueError(f"明细行重复：sort_seq {seq}")
    keyed.add(seq)
    fields = {key: val for key, val in rest.items() if key.lower() != "sort_seq"}
    if op == "delete" and fields:
        raise ValueError("删除行只能带 op 和 sort_seq")
    if op == "update":
        _edit_fields(fields)


def _edit_fields(fields: dict) -> None:
    if _get(fields, "inv_code") is not None:
        raise ValueError("不能修改存货编码，请删除该行后新增")
    _only(fields, dict.fromkeys(_EDIT_KEYS))
    if not fields:
        raise ValueError("修改行至少要改一个字段")
    _fields(fields, True)
    for key in ("wh_code", "remark"):
        value = _get(fields, key)
        if isinstance(value, str) and not value.strip():
            raise ValueError("修改行不能把 wh_code、remark 改成空")


def _fields(row: dict, update: bool) -> None:
    for key, limit in _TEXT.items():
        _text(row, key, limit, required=key in ("inv_code", "op_seq") and _get(row, key) is not None)
    for key in ("base_qty_n", "base_qty_d"):
        if _get(row, key) is not None:
            _qty(_get(row, key), key)
    if _get(row, "comp_scrap") is not None:
        _rate(_get(row, "comp_scrap"), "comp_scrap")
    if _get(row, "wip_type") is not None:
        _int(_get(row, "wip_type"), "wip_type", 5)
    _optional(row, update)
    check_nested(row)


def _has(row: dict, name: str) -> bool:
    return any(key.lower() == name for key in row)


def _optional(row: dict, update: bool) -> None:
    opt = _get(row, "optional")
    if _has(row, "optional") and not isinstance(opt, bool):
        raise ValueError("optional 必须是布尔值")
    if not _has(row, "mutex_rule"):
        return
    _int(_get(row, "mutex_rule"), "mutex_rule", 4)
    if opt is False or (not update and opt is not True):
        raise ValueError("mutex_rule 只用于选配子件")


class CoBomComponent(BaseModel):
    model_config = _OUT
    line_id: int = Field(description="子件行主键 OpComponentId")
    sort_seq: int = Field(description="子件行号")
    inv_code: str = Field(description="子件存货编码")
    base_qty_n: float = Field(description="基本用量分子")
    base_qty_d: float = Field(description="基本用量分母")
