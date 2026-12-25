"""检验单合并检验（qm_incoming_check / qm_product_check 参照多条同类报检单行）的请求校验，与桥 QmMergeReq 一致。

source_ids 是 2 到 20 条对应报检单表体 AUTOID（可来自不同报检单，不重复），代替 id；表头规则同单行检验单生单。
lines 可省略（每条来源检验整行剩余数量、全部合格）；给出时与 source_ids 一一对应。
"""

from __future__ import annotations

from u8co_api.co_gen_qm import QM_SOURCES, check_head_only, check_parts, check_split

MERGE_MIN, MERGE_MAX = 2, 20
MERGE_LINE_KEYS = ("source_line_id", "quantity", "fregquantity", "fconquantiy", "fdisquantity")

SOURCE_IDS_HELP = (
    "合并检验（type=qm_incoming_check 或 qm_product_check）：2 到 20 个对应报检单表体行 id（QMINSPECTVOUCHERS.AUTOID，"
    "不是报检单 ID），可来自不同报检单，不重复；代替 id。lines 可省略，给出时与 source_ids 一一对应"
)
# 检验单类型 → 支持的合并规则编码（来料 U8 枚举 QM.MergeCheckRule，产品 QM.ProMergeCheckRule；3 需求跟踪不支持），
# 与桥 QmMergeRules 一致。来源报检单类型见 QM_SOURCES。
MERGE_RULES = {
    "qm_incoming_check": frozenset({"0", "1", "2", "4", "5", "6"}),
    "qm_product_check": frozenset({"0", "1", "2", "4", "5", "6", "7", "8"}),
}
MERGE_RULES_HELP = (
    "合并检验的合并规则（一个 U8 合并规则编码，只与 source_ids 一起给）：各来源这一项必须相同。缺省 [\"0\"]。"
    "产品检验单：0 自由项、1 生产部门、2 仓库、4 合同号、5 生产订单号、6 客户、7 生产批号、8 项目大类+项目；"
    "来料检验单：0 自由项、1 采购部门、2 仓库、4 合同编号、5 采购/委外订单号、6 项目大类+项目；3 需求跟踪不支持"
)


def _merge_line(raw: dict, source_id: int) -> None:
    row: dict = {}
    for key, value in raw.items():
        low = key.lower()
        if low in row:
            raise ValueError("字段重复 " + key)
        if low not in MERGE_LINE_KEYS:
            raise ValueError("不能设置字段 " + key)
        row[low] = value
    if "source_line_id" in row and row["source_line_id"] != source_id:
        raise ValueError("source_line_id 必须等于对应的 source_ids")
    if "quantity" in row:
        check_split(row)
    else:
        check_parts(row)


def _check_ids(source_ids: list[int]) -> None:
    if not MERGE_MIN <= len(source_ids) <= MERGE_MAX:
        raise ValueError(f"合并检验须选择 {MERGE_MIN} 到 {MERGE_MAX} 条报检单表体行")
    if len(set(source_ids)) != len(source_ids):
        raise ValueError("来源报检单行重复")


def _check_rules(kind: str, rules: list | None) -> None:
    if rules is None:
        return
    codes = [str(one) if type(one) is int else one for one in rules]
    for code in codes:
        if code not in MERGE_RULES[kind]:
            raise ValueError(f"不支持的合并规则 {code}")
    if len(set(codes)) != len(codes):
        raise ValueError("合并规则重复")


def check_qm_merge(
    kind: str,
    source: str,
    plain: tuple[int | None, object],
    source_ids: list[int] | None,
    body: tuple[dict | None, list | None, list | None],
) -> bool:
    """合并检验：只给来料、产品检验单参照对应的报检单；不与 id、sources 同时给；source_ids 不重复；lines 与之对齐。

    校验完返回 True（CoGenerateIn._shape_done 直接返回）。
    """
    head, lines, rules = body
    if source_ids is None:
        raise ValueError("merge_rules 只能与 source_ids 一起给出（检验单合并检验）")
    if kind not in MERGE_RULES or source not in QM_SOURCES[kind]:
        raise ValueError(
            "source_ids 只用于来料、产品检验单合并检验（type=qm_incoming_check / qm_product_check，source_type 省略或对应报检单）"
        )
    if plain[0] is not None or plain[1] is not None:
        raise ValueError("source_ids 不能与 id、sources 同时给出")
    _check_ids(source_ids)
    _check_rules(kind, rules)
    check_head_only(head)
    if lines is None:
        return True
    if len(lines) != len(source_ids):
        raise ValueError("合并检验的 lines 可省略；给出时必须与 source_ids 一一对应")
    for index, raw in enumerate(lines):
        try:
            _merge_line(raw, source_ids[index])
        except ValueError as exc:
            raise ValueError(f"lines.{index}：{exc}") from exc
    return True
