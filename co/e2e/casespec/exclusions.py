"""挑单排除登记：每个把一类真实业务数据挡在回归之外的挑单过滤，都在这里登记一次。

登记项 = 过滤所在的函数（helpers）、调用它的挑单模块（modules）、排除原因（reason）、
仍然覆盖这一类数据的用例（covering_cases）。类别 kind：
  covered  被排除的这一类有专门用例走到（covering_cases 非空）；
  u8_rule  U8 自己不允许这类数据走这条路径（reason 写明规则）；
  gap      目前没有用例走到这一类（含桥自己按设计拒绝的数据），gap 写明缺什么、等什么。
新增或去掉挑单过滤时同步改这里；单测核对用例名存在、挑单模块与登记一致（scan_users）。
"""

from __future__ import annotations

import ast
from dataclasses import dataclass
from pathlib import Path

COVERED = "covered"
U8_RULE = "u8_rule"
GAP = "gap"
KINDS = (COVERED, U8_RULE, GAP)


@dataclass(frozen=True)
class Exclusion:
    id: str
    helpers: tuple[str, ...]
    modules: tuple[str, ...]
    kind: str
    reason: str
    covering_cases: tuple[str, ...] = ()
    gap: str = ""


EXCLUSIONS: tuple[Exclusion, ...] = (
    Exclusion(
        "return-non-plain-agreement",
        ("plain_agreement_or_none",),
        (
            "arap_proc_more_sql",
            "return_apply_cycle_sql",
            "returns_misc_sql",
            "sale_red_invoice_sql",
            "sale_red_out_sql",
        ),
        GAP,
        "退货与红字回归只挑无协议或纯天数收付款协议的发货单；非纯天数或无效协议由桥的 SaleCredit 按设计返回 409（桥的拒绝，不是 U8 规则）",
        (),
        "没有用例挑非纯天数协议的发货单并断言 409：sale-return-credit 只挑纯天数协议；需要测试账套里有这类协议的已审发货单后再补",
    ),
    Exclusion(
        "customer-without-tax-no",
        ("tax_no_required",),
        ("flow_pick_sql", "sale_edit_sql"),
        U8_RULE,
        "U8 不给没有税号的客户开专用发票",
    ),
    Exclusion(
        "writeoff-home-currency-no-prepay",
        ("hx_ar_sql", "hx_ap_sql"),
        ("writeoff_prepay_fx_sql", "writeoff_sql"),
        COVERED,
        "普通核销只挑本币、非预收付的单据；预收付和外币另有挑单",
        ("ar-writeoff-prepay", "ap-writeoff-prepay", "ar-writeoff-fx", "ap-writeoff-fx"),
    ),
    Exclusion(
        "so-ship-plain-stock",
        ("so_ship_sql",),
        ("dispatch_credit_sql", "flow_pick_sql", "picks", "sale_edit_sql", "stock_gen_edit_sql"),
        GAP,
        "订单生发货单的来源只挑不批次管理的存货、不管货位的仓库",
        ("sale-out-batch-override", "binned-sale-out-delete"),
        "订单生发货单在批次存货、货位仓库上的路径没有用例（销售出库侧有）",
    ),
    Exclusion(
        "other-out-plain-warehouse",
        ("other_out_done_sql",),
        ("picks",),
        COVERED,
        "已审其他出库的挑单只挑不管货位的仓库；货位仓库另有用例",
        ("binned-other-out-delete",),
    ),
    Exclusion(
        "sale-order-ato-model",
        ("sale_master_sql",),
        ("picks", "samples"),
        COVERED,
        "销售订单样本首行不取 ATO 模型（没有库存）；ATO 另有生产订单生单用例",
        ("mo-generate-ato",),
    ),
    Exclusion(
        "other-out-binned-without-position",
        ("other_out_open_sql",),
        ("picks", "samples"),
        U8_RULE,
        "货位仓库的其他出库每行都要指定货位，U8 审核拒绝没指定货位的行",
        ("binned-other-out-delete",),
    ),
)


def scan_users(root: Path, helpers: tuple[str, ...]) -> dict[str, set[str]]:
    """root 目录下各模块里引用了哪些登记的过滤函数：{函数名: {模块名}}。定义本身不算引用。"""
    users: dict[str, set[str]] = {name: set() for name in helpers}
    for path in sorted(root.glob("*.py")):
        tree = ast.parse(path.read_text(encoding="utf-8"))
        for node in ast.walk(tree):
            if isinstance(node, ast.Name) and node.id in users:
                users[node.id].add(path.stem)
            elif isinstance(node, ast.Attribute) and node.attr in users:
                users[node.attr].add(path.stem)
            elif isinstance(node, ast.ImportFrom):
                for alias in node.names:
                    if alias.name in users:
                        users[alias.name].add(path.stem)
    return users


def problems(known_cases: set[str], root: Path) -> list[str]:
    """登记与现状不一致的地方；空表示一致。"""
    found: list[str] = []
    ids = [item.id for item in EXCLUSIONS]
    if len(set(ids)) != len(ids):
        found.append("登记编号重复")
    users = scan_users(root, tuple(name for item in EXCLUSIONS for name in item.helpers))
    for item in EXCLUSIONS:
        found.extend(_check_entry(item, known_cases, users))
    return found


def _check_entry(item: Exclusion, known_cases: set[str], users: dict[str, set[str]]) -> list[str]:
    found: list[str] = []
    if item.kind not in KINDS or not item.reason:
        found.append(f"{item.id}：类别或原因缺失")
    if item.kind == COVERED and not item.covering_cases:
        found.append(f"{item.id}：covered 类必须有覆盖用例")
    if item.kind == GAP and not item.gap:
        found.append(f"{item.id}：gap 类必须写明缺什么")
    for case in item.covering_cases:
        if case not in known_cases:
            found.append(f"{item.id}：覆盖用例 {case} 不存在")
    actual: set[str] = set()
    for name in item.helpers:
        actual |= users[name]
    for module in sorted(actual - set(item.modules)):
        found.append(f"{item.id}：挑单模块 {module} 调用了 {'/'.join(item.helpers)}，登记里没有")
    for module in sorted(set(item.modules) - actual):
        found.append(f"{item.id}：登记的模块 {module} 已不再调用 {'/'.join(item.helpers)}")
    return found
