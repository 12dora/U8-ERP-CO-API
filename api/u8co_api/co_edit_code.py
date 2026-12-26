"""单据修改（vouchers/update）改单号：未审核的销售出库单表头 ccode、发货单表头 cdlcode、
未复核的蓝字销售发票表头 csbvcode（与桥 CodeKeep 一致）。

删掉旧单据、重新生成之后，调用方把新单据的单号改回旧单号（保持原号）。修改时收，参照发货单生成销售出库单时表头也收 ccode
（co_gen_sale_out）；新增、其他生单、变更照旧按禁用名单拒绝。
API 层只查形状：字符串，去首尾空白后 1 到 30 个字符，不含空白、控制字符和「|」；键名不分大小写，重复 400。
编号规则是否允许手工改动（409 code_auto_only）、单号是否已被占用（409 code_taken）、流水号是否已取过（409 code_unissued）、未审核、来源为发货单、
发票不是红字、现结或先开票且不在应收往来明细里，以及保存后回读单号与系统条码，由桥判断。
"""

from __future__ import annotations

from u8co_api.co_doctext import section
from u8co_api.errors import FieldValueError

KEEP_CODE = {"sale_out": "ccode", "dispatch": "cdlcode", "sale_invoice": "csbvcode"}
CODE_MAX = 30

KEEP_CODE_HELP = section(
    "修改时改单号",
    (
        "未审核的销售出库单（来源为发货单）表头另收 ccode，未审核的发货单表头另收 cdlcode，"
        "未复核、应收未审核的蓝字销售发票表头另收 csbvcode：将单号修改为指定值，"
        "用于删除旧单据并重新生成后沿用原单号",
        "1 到 30 个字符，不含空白和「|」；等于当前单号时不修改，无其他修改时不调用 U8 并直接返回（已审核亦返回 200）",
        "该单据的编号规则为完全自动编号 409 code_auto_only；单号已被同类别的其他单据使用 409 code_taken；"
        "流水号大于编号历史里已取到的 409 code_unissued；已审核 409",
        "销售发票的单号按发票类型（26 / 27）查占用；红字发票 400；先开票已生成发货单、已被红冲、现结、在应收往来明细里已有记录的 409",
        "保存后回读单号、系统条码、编号历史和只改条码的行，与预期不一致回滚 409；新增、变更不收；生单只有参照发货单生成销售出库单收 ccode",
    ),
)


def _bad_text(code: str) -> bool:
    return any(ch.isspace() or not ch.isprintable() or ch == "|" for ch in code)


def check_code_value(path: str, value: object) -> None:
    if type(value) is not str:
        raise FieldValueError(path, path + " 必须是字符串")
    code = value.strip()
    if not code or len(code) > CODE_MAX:
        raise FieldValueError(path, path + " 必须是 1 到 30 个字符")
    if _bad_text(code):
        raise FieldValueError(path, path + " 不能含空白、控制字符或「|」")


def keep_code_rest(kind: str, head: dict | None) -> list[str]:
    """表头里除改单号字段之外的键（交给禁用名单）；改单号字段只查形状。不收改单号的类型原样返回全部键。"""
    keys = list(head or {})
    field = KEEP_CODE.get(kind)
    if field is None:
        return keys
    found = [key for key in keys if key.strip().lower() == field]
    if len(found) > 1:
        raise FieldValueError("head." + field, "字段重复 " + found[1])
    for key in found:
        check_code_value("head." + field, (head or {})[key])
    return [key for key in keys if key not in found]


def refuse_change_code(data: object) -> object:
    """vouchers/change：单号字段一律不收（已审核单据不能改单号），与桥一致 400「不能修改字段 x」。"""
    if not isinstance(data, dict) or not isinstance(data.get("head"), dict):
        return data
    field = KEEP_CODE.get(str(data.get("type")))
    for key in data["head"]:
        if field is not None and str(key).strip().lower() == field:
            raise FieldValueError("head." + field, "不能修改字段 " + str(key))
    return data
