"""写入策略按账套整理成显示用的结构（u8co-api policy show），字段与桥 --write-policy show 相同。

当天已用的限额次数只有桥记录，这里为 null。
"""

from __future__ import annotations

from dataclasses import dataclass
from datetime import datetime

from u8co_api.write_class import classify
from u8co_api.write_operations import op_label, op_labels, shapes, type_label, type_labels
from u8co_api.write_policy import OFF
from u8co_api.write_policy_diff import QUOTA_FIELDS, clock_text, days_text, effective
from u8co_api.write_policy_manage import PREVIOUS, Present, snapshot_of
from u8co_api.write_policy_parse import OPEN_DOCUMENT, Limits, Snapshot

# 现有策略无效时按什么都不放行显示。
_CLOSED_DOCUMENT = '{"version": 1}'


@dataclass(frozen=True)
class Site:
    """服务设置里的账套名单。"""

    accounts: tuple[str, ...] = ()
    read_only: tuple[str, ...] = ()
    # 有只读例外的账套。
    excepted: frozenset[str] = frozenset()


def show(present: Present, site: Site, now: datetime, has_previous) -> dict:
    """has_previous 是判断文件是否存在的函数。"""
    snap = present.snapshot
    if snap is None:
        snap = snapshot_of(OPEN_DOCUMENT if present.state == OFF else _CLOSED_DOCUMENT)
    codes = sorted(set(snap.accounts) | set(site.accounts) | set(site.read_only))
    return {
        "state": present.state,
        "error": present.error,
        "file": present.path or None,
        "document": present.document,
        "revision": present.revision,
        "has_previous": bool(present.path) and has_previous(present.path + PREVIOUS),
        "reload_seconds": snap.reload_seconds,
        "freeze": {"global": snap.freeze_global, "accounts": list(snap.freeze_accounts), "reason": snap.freeze_reason},
        "windows": _windows(snap),
        "window_open": snap.window_open(now),
        "deny_dates": sorted(snap.deny_dates),
        "license": {"max_concurrent_logins": snap.max_logins, "hold_writes_when": list(snap.hold_states)},
        "quotas": _quotas(snap.defaults),
        "unlisted": "allow" if snap.unlisted_allow else "deny",
        "same_month": _same_month(snap),
        "accounts": [_account(snap, acc, site) for acc in codes],
        "catalog": {
            "types": _types(),
            "ops": [{"op": key, "label": label} for key, label in op_labels().items()],
        },
    }


def _types() -> list[dict]:
    """ops 是这种类型实际有的操作：操作目录里的编号逐个按写入分类归类。"""
    found: dict[str, set[str]] = {}
    for route, action, kind in shapes():
        info = classify(route, {"type": kind, "archive": kind, "action": action})
        found.setdefault(info.type, set()).add(info.op)
    return [
        {"type": key, "label": label, "ops": [op for op in op_labels() if op in found.get(key, ())]}
        for key, label in type_labels().items()
    ]


def _windows(snap: Snapshot) -> list[dict] | None:
    if snap.windows is None:
        return None
    return [{"days": days_text(w.days), "start": clock_text(w.start), "end": clock_text(w.end)} for w in snap.windows]


def _quotas(limits: Limits) -> dict:
    found = {}
    for key, name, _label in QUOTA_FIELDS:
        value = getattr(limits, name)
        # 非整数保持 Decimal，写出时与文件里的数一样。
        found[key] = int(value) if value == int(value) else value
    return found


def _same_month(snap: Snapshot) -> list[dict]:
    if snap.same_month is None:
        return []
    return [
        {**rule.body(), "type_label": type_label(rule.type), "op_label": op_label(rule.op)}
        for rule in snap.same_month.rules
    ]


def _account(snap: Snapshot, acc: str, site: Site) -> dict:
    atoms, operators, limits = effective(snap, acc)
    return {
        "acc": acc,
        "listed": snap.account(acc) is not None,
        "read_only": acc in site.read_only,
        "read_only_exceptions": acc in site.excepted,
        "frozen": snap.is_frozen(acc),
        "allow": _allow(atoms),
        "operators": {"allow": sorted(operators.allow), "deny": sorted(operators.deny)},
        "quotas": _quotas(limits),
        "used_today": None,
    }


def _allow(atoms: set[tuple[str, str]]) -> list[dict]:
    found = []
    for type_ in sorted({type_ for type_, _op in atoms}):
        ops = {op for one, op in atoms if one == type_}
        ordered = [op for op in ("*", *op_labels()) if op in ops]
        found.append(
            {"type": type_, "label": type_label(type_), "ops": [{"op": op, "label": op_label(op)} for op in ordered]}
        )
    return found
