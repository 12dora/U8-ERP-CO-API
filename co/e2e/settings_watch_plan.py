"""每日设置监视的同步计划：读变化部分的明细，分成能复制的和需人工同步的（外部读取经 ops，单元测试替换）。"""

from __future__ import annotations

from dataclasses import dataclass, field

from co.e2e.settings_watch_conf import AccountWatch
from co.e2e.settings_watch_sync import Table, by_design, parse_detail


@dataclass(frozen=True)
class Change:
    part: str
    label: str
    kind: str  # changed | new | removed


@dataclass
class Plan:
    """变化的部分里：能复制的（部分 → 表）和需人工同步的。"""

    synced: list[tuple[Change, list[Table]]] = field(default_factory=list)
    manual: list[Change] = field(default_factory=list)
    # 这次没变化、但同样要同步的可复制部分（通道每次还原，要让通道的设置与生产当前一致）。
    context: list[tuple[str, list[Table]]] = field(default_factory=list)

    def tables(self) -> list[Table]:
        changed = [table for _change, tables in self.synced for table in tables]
        return changed + [table for _label, tables in self.context for table in tables]


def read_detail(ops, account: AccountWatch, part: str, label: str) -> list[dict]:
    """读一个部分的全部明细页，各页必须是同一份数据（哈希相同）；读取期间生产有改动时重读一次，仍不一致就抛出（这一轮不验证，次日重试）。"""
    for _attempt in range(2):
        pages = ops.detail(account, part)
        if len({page.get("hash") if isinstance(page, dict) else None for page in pages}) <= 1:
            return pages
    raise RuntimeError(f"「{label}」读取期间生产设置有改动")


def build_plan(ops, account: AccountWatch, changes: list[Change], parts: list[dict]) -> Plan:
    """读变化部分的明细，分成能复制的和需人工同步的；有能复制的变化时，再带上其余可复制部分的当前全量行。生产读取出错直接抛出。"""
    plan = Plan()
    for change in changes:
        if change.kind == "removed":
            plan.manual.append(change)
            continue
        tables, problem = parse_detail(read_detail(ops, account, change.part, change.label))
        if problem:
            plan.manual.append(change)
        else:
            plan.synced.append((change, tables))
    if plan.synced:
        plan.context = context_tables(ops, account, parts, {change.part for change in changes})
    return plan


def context_tables(ops, account: AccountWatch, parts: list[dict], changed: set[str]) -> list[tuple[str, list[Table]]]:
    """没变化的可复制部分的当前全量行。按设计不能复制的部分（结构、开户银行）跳过；
    应该能复制却解析不了的部分抛出：通道上留着快照里的旧值，验证结论就不代表生产当前的设置。"""
    found = []
    for item in parts:
        if item["part"] in changed:
            continue
        pages = read_detail(ops, account, item["part"], item["label"])
        tables, problem = parse_detail(pages)
        if tables and not problem:
            found.append((item["label"], tables))
        elif not by_design(pages):
            raise RuntimeError(f"「{item['label']}」不能复制到测试通道：{problem}")
    return found
